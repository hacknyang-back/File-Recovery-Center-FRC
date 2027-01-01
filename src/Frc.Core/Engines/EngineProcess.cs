using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using HackNyang.Frc.Native;

namespace HackNyang.Frc.Engines;

public enum EngineEnd
{
    Completed,
    Failed,
    Crashed,
    TimedOut,
    Stalled,
    Cancelled,
    OutOfMemory
}

public sealed record EngineSpec(string Exe, IReadOnlyList<string> Args, string WorkDir)
{
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromHours(1);
    /// <summary>이 시간 동안 읽은 양도 쓴 양도 CPU 시간도 그대로면 멈춘 것으로 보고 끝낸다.</summary>
    public TimeSpan StallLimit { get; init; } = TimeSpan.FromMinutes(3);
    public long MemoryLimit { get; init; } = 2L << 30;
    public bool LowIntegrity { get; init; } = true;
    public IReadOnlyDictionary<string, string>? Env { get; init; }
    public string? RawArgs { get; init; }
    /// <summary>도는 동안 지금까지 읽은 바이트 수를 알려 준다. 스스로 진행을 말해 주지 않는 엔진에 쓴다.</summary>
    public Action<long>? OnRead { get; init; }
}

public sealed record EngineResult(EngineEnd End, uint ExitCode, TimeSpan Took, string StdErr, long ReadBytes, long WroteBytes)
{
    public bool Ok => End == EngineEnd.Completed;
    /// <summary>엔진이 가장 많이 쓴 메모리. 채점 때 잰다.</summary>
    public long PeakMemory { get; init; }

    public string Describe() => End switch
    {
        EngineEnd.Completed => "끝남",
        EngineEnd.Failed => $"검색 프로그램이 오류로 끝났습니다(코드 {ExitCode}).",
        EngineEnd.Crashed => $"검색 프로그램이 갑자기 꺼졌습니다(코드 0x{ExitCode:X8}).",
        EngineEnd.TimedOut => "정한 시간 안에 끝나지 않아 멈췄습니다.",
        EngineEnd.Stalled => "검색 프로그램이 응답하지 않아 멈췄습니다.",
        EngineEnd.Cancelled => "사용자가 멈췄습니다.",
        _ => "메모리를 너무 많이 써서 멈췄습니다.",
    };
}

/// <summary>
/// 외부 엔진을 부르는 단 하나의 길.
/// - 낮은 무결성 수준과 권한을 뺀 토큰으로 띄운다. 권한 표가 있는 디스크(NTFS)에서는 작업 폴더 말고는 쓰지 못한다.
///   FAT32와 exFAT에는 권한 표가 없어 이 막이가 듣지 않는다. Windows가 일부러 낮은 권한에 열어 둔 폴더(LocalLow 등)에도 쓸 수 있다.
/// - 작업 개체(Job Object)에 넣어 메모리와 프로세스 수를 묶고, 끝낼 때 한꺼번에 끝낸다.
/// - 표준 입력, 출력, 오류에 늘 살아 있는 핸들을 준다. 없으면 엔진이 연 이미지 파일이 1번 핸들이 되어
///   화면 글자가 이미지 안에 적힐 수 있다. (2026-12-13 시험 이미지 하나가 실제로 이렇게 망가졌다.)
/// - 물려주는 핸들은 그 셋뿐이다.
/// </summary>
public static class EngineProcess
{
    // Process totals only. No file names, arguments, device IDs or per-job history.
    internal static long CpuTicks, BytesIn, BytesOut, PeakBytes;
    static readonly Lock ErrorModeGate = new();
    static bool _errorModeSet;
    /// <summary>시험에서 엔진의 답을 일부러 늦출 때만 쓴다. 시작하기 전과 끝난 뒤에 한 번씩 부른다.</summary>
    internal static readonly AsyncLocal<Func<Task>?> Late = new();
    public static async Task<EngineResult> RunAsync(EngineSpec spec, Func<Stream, CancellationToken, Task>? onStdout, CancellationToken cancel)
    {
        if (Late.Value is not { } late)
            return await RunNow(spec, onStdout, cancel).ConfigureAwait(false);
        await late().ConfigureAwait(false);
        var r = await RunNow(spec, onStdout, cancel).ConfigureAwait(false);
        await late().ConfigureAwait(false);
        return r;
    }

    static async Task<EngineResult> RunNow(EngineSpec spec, Func<Stream, CancellationToken, Task>? onStdout, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(spec.Exe) || !Path.IsPathFullyQualified(spec.WorkDir))
            throw new ArgumentException("엔진과 작업 폴더는 절대 경로여야 합니다.");
        lock (ErrorModeGate)
            if (!_errorModeSet)
            {
                Win32.SetErrorMode(0x0001 | 0x0002 | 0x8000);
                _errorModeSet = true;
            } // 오류 창과 덤프를 막는다. 자식이 물려받는다.

        using var job = CreateJob(spec);
        var (process, stdout, stderr) = Launch(spec, job);
        using (process)
        using (stdout)
        using (stderr)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var stopReading = new CancellationTokenSource();
            var errTask = ReadTail(stderr);
            Task outTask = Task.Run(() => onStdout is null ? Drain(stdout) : onStdout(stdout, stopReading.Token), CancellationToken.None);
            EngineEnd? forced = null;
            bool stuck = false;
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var wait = new ProcessWait(process);
            var reg = ThreadPool.RegisterWaitForSingleObject(wait, (_, _) => exited.TrySetResult(), null, Timeout.Infinite, true);
            (ulong Io, long Cpu) last = default;
            var lastMove = clock.Elapsed;
            Win32.Accounting acc = default;
            try
            {
                while (!exited.Task.IsCompleted)
                {
                    await Task.WhenAny(exited.Task, Task.Delay(100, CancellationToken.None)).ConfigureAwait(false);
                    if (exited.Task.IsCompleted)
                        break;
                    if (cancel.IsCancellationRequested)
                        forced = EngineEnd.Cancelled;
                    else if (outTask.IsFaulted)
                        forced = EngineEnd.Failed;
                    else if (clock.Elapsed > spec.TimeLimit)
                        forced = EngineEnd.TimedOut;
                    else if (Win32.QueryInformationJobObject(job, 8, out acc, Marshal.SizeOf<Win32.Accounting>(), IntPtr.Zero))
                    {
                        spec.OnRead?.Invoke((long)acc.Io.ReadBytes);
                        var now = (acc.Io.ReadBytes + acc.Io.WriteBytes, acc.User + acc.Kernel);
                        if (now != last)
                        {
                            last = now;
                            lastMove = clock.Elapsed;
                        }
                        else if (clock.Elapsed - lastMove > spec.StallLimit)
                            forced = EngineEnd.Stalled;
                    }

                    if (forced is not null)
                    {
                        Win32.TerminateJobObject(job, 0xDEAD);
                        // 장치가 대답하지 않으면 읽던 명령이 끝날 때까지 죽지 않는 프로세스가 있다. 그때는 기다리지 않고 두고 간다. 작업 개체에 묶여 있어 장치가 대답하는 대로 끝난다.
                        stuck = await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(15), CancellationToken.None)).ConfigureAwait(false) != exited.Task;
                        if (stuck)
                            break;
                    }
                }
            }
            finally
            {
                reg.Unregister(null);
                Win32.TerminateJobObject(job, 0xDEAD);
            }

            if (forced is not null)
                stopReading.CancelAfter(TimeSpan.FromSeconds(5));
            if (stuck)
            {
                stopReading.Cancel();
                return new EngineResult(forced!.Value, 0xDEAD, clock.Elapsed, "", (long)acc.Io.ReadBytes, (long)acc.Io.WriteBytes);
            }

            Exception? readError = null;
            try
            {
                await outTask.ConfigureAwait(false);
            }
            catch (Exception e) when (forced is not null || e is OperationCanceledException)
            {
                readError = e;
            }

            string err = await errTask.ConfigureAwait(false);
            Win32.GetExitCodeProcess(process, out uint code);
            Win32.QueryInformationJobObject(job, 8, out acc, Marshal.SizeOf<Win32.Accounting>(), IntPtr.Zero);
            bool full = Win32.QueryInformationJobObject(job, 9, out Win32.ExtendedLimit lim, Marshal.SizeOf<Win32.ExtendedLimit>(), IntPtr.Zero) && (long)lim.PeakJob >= spec.MemoryLimit * 95 / 100;
            Interlocked.Add(ref CpuTicks, acc.User + acc.Kernel);
            Interlocked.Add(ref BytesIn, (long)acc.Io.ReadBytes);
            Interlocked.Add(ref BytesOut, (long)acc.Io.WriteBytes);
            long peak;
            while ((peak = Interlocked.Read(ref PeakBytes)) < (long)lim.PeakJob &&
                   Interlocked.CompareExchange(ref PeakBytes, (long)lim.PeakJob, peak) != peak) { }
            if (forced == EngineEnd.Failed && readError is not null and not OperationCanceledException)
                throw readError;
            EngineEnd end = forced ?? (code == 0 ? EngineEnd.Completed : full ? EngineEnd.OutOfMemory : code >= 0xC0000000 ? EngineEnd.Crashed : EngineEnd.Failed);
            return new EngineResult(end, code, clock.Elapsed, err, (long)acc.Io.ReadBytes, (long)acc.Io.WriteBytes) { PeakMemory = (long)lim.PeakJob };
        }
    }

    /// <summary>출력이 작은 명령을 돌리고 UTF-8 글자로 받는다.</summary>
    public static async Task<(EngineResult Result, string Text)> CaptureAsync(EngineSpec spec, CancellationToken cancel, int maxBytes = 16 << 20)
    {
        using var ms = new MemoryStream();
        var r = await RunAsync(spec, async (s, ct) =>
        {
            var b = new byte[1 << 16];
            int n;
            while ((n = await s.ReadAsync(b, ct).ConfigureAwait(false)) > 0)
                if (ms.Length + n <= maxBytes)
                    ms.Write(b, 0, n);
        }, cancel).ConfigureAwait(false);
        return (r, Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
    }

    static async Task Drain(Stream s)
    {
        var b = new byte[1 << 16];
        while (await s.ReadAsync(b).ConfigureAwait(false) > 0)
        {
        }
    }

    static Task<string> ReadTail(Stream s) => Task.Run(() =>
    {
        const int keep = 16384;
        var tail = new List<byte>();
        var b = new byte[8192];
        int n;
        try
        {
            while ((n = s.Read(b, 0, b.Length)) > 0)
            {
                tail.AddRange(b.AsSpan(0, n));
                if (tail.Count > keep * 2)
                    tail.RemoveRange(0, tail.Count - keep);
            }
        }
        catch (IOException)
        {
        }

        return Encoding.UTF8.GetString([.. tail]).Trim();
    });
    sealed class ProcessWait : WaitHandle
    {
        public ProcessWait(SafeProcessHandle p) => SafeWaitHandle = new SafeWaitHandle(p.DangerousGetHandle(), false);
    }

    static SafeFileHandle CreateJob(EngineSpec spec)
    {
        var job = Win32.CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid)
            throw Win32.Last("작업 개체를 만들 수 없습니다");
        var lim = new Win32.ExtendedLimit();
        // 끝낼 때 모두 종료 | 처리 안 된 예외면 바로 끝 | 프로세스 하나 | 메모리 상한
        lim.Basic.Flags = 0x2000 | 0x400 | 0x8 | 0x200;
        lim.Basic.ActiveProcesses = 1;
        lim.JobMemory = (UIntPtr)(ulong)spec.MemoryLimit;
        if (!Win32.SetInformationJobObject(job, 9, ref lim, Marshal.SizeOf<Win32.ExtendedLimit>()))
            throw Win32.Last("작업 한도를 정할 수 없습니다");
        uint ui = 0xFF; // 클립보드, 화면 설정, 종료, 다른 창 핸들을 모두 막는다
        Win32.SetInformationJobObject(job, 4, ref ui, 4);
        return job;
    }

    static unsafe (SafeProcessHandle, FileStream, FileStream) Launch(EngineSpec spec, SafeFileHandle job)
    {
        var sa = new Win32.SecurityAttributes
        {
            Length = Marshal.SizeOf<Win32.SecurityAttributes>(),
            Inherit = 1
        };
        if (!Win32.CreatePipe(out var outR, out var outW, ref sa, 1 << 20))
            throw Win32.Last("파이프를 만들 수 없습니다");
        if (!Win32.CreatePipe(out var errR, out var errW, ref sa, 1 << 16))
            throw Win32.Last("파이프를 만들 수 없습니다");
        if (!Win32.CreatePipe(out var inR, out var inW, ref sa, 4096))
            throw Win32.Last("파이프를 만들 수 없습니다");
        IntPtr list = IntPtr.Zero, env = IntPtr.Zero;
        bool ready = false;
        SafeAccessTokenHandle? token = null;
        try
        {
            Win32.SetHandleInformation(outR, 1, 0);
            Win32.SetHandleInformation(errR, 1, 0);
            Win32.SetHandleInformation(inW, 1, 0);
            IntPtr size = IntPtr.Zero;
            Win32.InitializeProcThreadAttributeList(IntPtr.Zero, 4, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!Win32.InitializeProcThreadAttributeList(list, 4, 0, ref size))
                throw Win32.Last("실행 속성을 만들 수 없습니다");
            ready = true;
            IntPtr* handles = stackalloc IntPtr[3]
            {
                inR.DangerousGetHandle(),
                outW.DangerousGetHandle(),
                errW.DangerousGetHandle()
            };
            IntPtr* jobs = stackalloc IntPtr[1]
            {
                job.DangerousGetHandle()
            };
            uint* child = stackalloc uint[1]
            {
                1
            }; // 다른 프로그램을 새로 띄우지 못한다
            ulong* mitigation = stackalloc ulong[1]
            {
                (1UL << 52) | (1UL << 56)
            }; // 네트워크 위치와 낮은 무결성 위치의 DLL을 읽지 않는다
            Set(list, 0x00020002, handles, 3 * IntPtr.Size);
            Set(list, 0x0002000D, jobs, IntPtr.Size);
            Set(list, 0x0002000E, child, 4);
            Set(list, 0x00020007, mitigation, 8);
            var si = new Win32.StartupInfoEx
            {
                cb = Marshal.SizeOf<Win32.StartupInfoEx>(),
                flags = 0x100,
                hIn = handles[0],
                hOut = handles[1],
                hErr = handles[2],
                attributes = list
            };
            token = MakeToken(spec.LowIntegrity);
            env = Marshal.StringToHGlobalUni(EnvBlock(spec));
            var cmd = new StringBuilder(Quote(spec.Exe));
            foreach (string a in spec.Args)
                cmd.Append(' ').Append(Quote(a));
            if (spec.RawArgs is not null)
                cmd.Append(' ').Append(spec.RawArgs);
            // 유니코드 환경 | 콘솔 없음(콘솔을 만들면 conhost가 딸려 나와 프로세스 하나 제한에 걸린다) | 확장 시작 정보 | 낮은 우선순위
            if (!Win32.CreateProcessAsUserW(token, spec.Exe, cmd, IntPtr.Zero, IntPtr.Zero, true, 0x400 | 0x8 | 0x00080000 | 0x4000, env, spec.WorkDir, ref si, out var pi))
                throw Win32.Last($"{Path.GetFileName(spec.Exe)}을(를) 실행할 수 없습니다");
            Win32.CloseHandle(pi.hThread);
            var o = new FileStream(outR, FileAccess.Read, 1);
            var e = new FileStream(errR, FileAccess.Read, 1);
            return (new SafeProcessHandle(pi.hProcess, true), o, e);
        }
        catch
        {
            outR.Dispose();
            errR.Dispose();
            throw;
        }
        finally
        {
            outW.Dispose();
            errW.Dispose();
            inR.Dispose();
            inW.Dispose();
            token?.Dispose();
            if (ready)
                Win32.DeleteProcThreadAttributeList(list);
            if (list != IntPtr.Zero)
                Marshal.FreeHGlobal(list);
            if (env != IntPtr.Zero)
                Marshal.FreeHGlobal(env);
        }
    }

    static unsafe void Set(IntPtr list, int attribute, void* value, int size)
    {
        if (!Win32.UpdateProcThreadAttribute(list, 0, attribute, (IntPtr)value, size, IntPtr.Zero, IntPtr.Zero))
            throw Win32.Last("실행 속성을 정할 수 없습니다");
    }

    static SafeAccessTokenHandle MakeToken(bool low)
    {
        // 0x0001 할당 | 0x0002 복제 | 0x0008 조회 | 0x0080 기본값 바꾸기
        if (!Win32.OpenProcessToken(Win32.GetCurrentProcess(), 0x8B, out var own))
            throw Win32.Last("토큰을 열 수 없습니다");
        using (own)
        {
            if (!Win32.CreateRestrictedToken(own, 1 /*특권 모두 빼기*/, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, out var t))
                throw Win32.Last("제한 토큰을 만들 수 없습니다");
            if (!low)
                return t;
            if (!Win32.ConvertStringSidToSidW("S-1-16-4096", out IntPtr sid))
                throw Win32.Last("무결성 수준을 만들 수 없습니다");
            try
            {
                var label = new Win32.SidAndAttributes
                {
                    Sid = sid,
                    Attributes = 0x20
                };
                if (!Win32.SetTokenInformation(t, 25, ref label, Marshal.SizeOf<Win32.SidAndAttributes>() + 12))
                    throw Win32.Last("무결성 수준을 낮출 수 없습니다");
                return t;
            }
            catch
            {
                t.Dispose();
                throw;
            }
            finally
            {
                Win32.LocalFree(sid);
            }
        }
    }

    /// <summary>엔진에는 꼭 필요한 환경 변수만 준다. 사용자 이름이나 토큰이 담긴 변수는 넘기지 않는다.</summary>
    static string EnvBlock(EngineSpec spec)
    {
        string sys = Environment.SystemDirectory, win = Path.GetDirectoryName(sys)!;
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = win,
            ["windir"] = win,
            ["PATH"] = sys,
            ["TEMP"] = spec.WorkDir,
            ["TMP"] = spec.WorkDir,
            ["HOME"] = spec.WorkDir,
            ["__COMPAT_LAYER"] = "RunAsInvoker",
            // Cygwin 프로그램은 명령줄에서 * ? [ ] 같은 글자를 스스로 풀어 버리고, 빈칸과 한글이 함께 든 경로는 따옴표까지 경로로 읽는다.
            ["CYGWIN"] = "noglob",
        };
        foreach (var (k, v) in spec.Env ?? new Dictionary<string, string>())
            env[k] = v;
        return string.Concat(env.Select(p => $"{p.Key}={p.Value}\0")) + "\0";
    }

    /// <summary>Windows 명령줄 규칙에 맞춘 따옴표. 이름에 따옴표나 역빗금이 있어도 인자가 갈라지지 않는다.</summary>
    internal static string Quote(string a)
    {
        if (a.Contains('\0'))
            throw new ArgumentException("인자에 널 글자가 있습니다.");
        if (a.Length > 0 && a.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
            return a;
        var sb = new StringBuilder("\"");
        for (int i = 0; i < a.Length; i++)
        {
            int slashes = 0;
            while (i < a.Length && a[i] == '\\')
            {
                slashes++;
                i++;
            }

            if (i == a.Length)
            {
                sb.Append('\\', slashes * 2);
                break;
            }

            if (a[i] == '"')
                sb.Append('\\', slashes * 2 + 1).Append('"');
            else
                sb.Append('\\', slashes).Append(a[i]);
        }

        return sb.Append('"').ToString();
    }

    /// <summary>폴더에 "낮은 무결성" 표를 붙여 낮은 권한 엔진이 이 안에 쓸 수 있게 한다. NTFS에서만 뜻이 있다.</summary>
    public static void AllowLowIntegrity(string folder)
    {
        if (!Win32.ConvertStringSecurityDescriptorToSecurityDescriptorW("S:(ML;OICI;NW;;;LW)", 1, out IntPtr sd, IntPtr.Zero))
            throw Win32.Last("폴더 권한을 만들 수 없습니다");
        try
        {
            if (!Win32.GetSecurityDescriptorSacl(sd, out _, out IntPtr acl, out _))
                throw Win32.Last("폴더 권한을 만들 수 없습니다");
            int e = Win32.SetNamedSecurityInfoW(folder, 1, 0x10, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, acl);
            if (e != 0)
                throw new System.ComponentModel.Win32Exception(e);
        }
        finally
        {
            Win32.LocalFree(sd);
        }
    }
}
