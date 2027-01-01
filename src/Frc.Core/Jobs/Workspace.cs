using HackNyang.Frc.Engines;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;
/// <summary>
/// 작업 폴더. 결과 목록, 꺼낸 파일, 엔진의 세션과 로그, 임시 파일이 모두 이 아래에만 놓인다.
/// NTFS에서는 engine 폴더만 "낮은 무결성"이라 엔진이 쓸 수 있고, 나머지는 복구냥만 쓴다. FAT32와 exFAT에서는 이 구분이 듣지 않는다.
/// </summary>
public sealed class Workspace : IDisposable
{
    public WriteGuard Guard { get; }
    public SafeRoot Root { get; }
    public JobStore Store { get; }
    public string Path => Root.Path;

    int _n;
    public Workspace(WriteGuard guard, string path)
    {
        Guard = guard;
        Root = new SafeRoot(guard, path);
        try
        {
            Root.Folder("engine");
            Root.Folder("stage");
            Root.Folder("cache");
            Root.Folder("logs");
            EngineProcess.AllowLowIntegrity(System.IO.Path.Combine(Path, "engine"));
            Root.Recheck();
            foreach (string file in new[] { "job.db", "job.db-shm", "job.db-wal", "job.db-journal", "using.lock" })
                Root.RequirePrivateFile(file);
            Store = new JobStore(System.IO.Path.Combine(Path, "job.db"));
        }
        catch
        {
            Root.Dispose();
            throw;
        }
    }

    /// <summary>엔진 한 번 실행에 쓸 빈 폴더. 앞선 실행의 찌꺼기와 섞이지 않게 매번 새로 만든다.</summary>
    public string EngineDir(string name)
    {
        for (; ; )
        {
            string rel = $@"engine\{name}-{Interlocked.Increment(ref _n)}";
            string full = System.IO.Path.Combine(Path, rel);
            if (Directory.Exists(full) || File.Exists(full))
                continue;
            Root.Recheck();
            return Root.Folder(rel);
        }
    }

    /// <summary>엔진이 쓰던 폴더를 지운다. 못 지워도 작업은 이어 간다(작업 정리 때 다시 지운다).</summary>
    public void Clean(string dir)
    {
        try
        {
            Root.DeleteTree(System.IO.Path.GetRelativePath(Path, dir));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Store.Log("clean", "임시 폴더를 지우지 못했습니다: " + e.GetType().Name);
        }
    }

    /// <summary>저장할 곳의 판정. 작업 폴더 안이면 막는다. 작업을 지울 때 저장한 파일까지 함께 지워지기 때문이다.</summary>
    public Verdict CheckSave(string path, long need = 0, bool large = false)
    {
        var v = Guard.Check(path, need, large);
        if (!v.Ok)
            return v;
        // 링크나 짧은 이름으로 돌아 들어와도 알아보도록, 있는 데까지 실제로 열어 본 위치로 견준다.
        return Root.Contains(path) || (Real(path) + "\\").StartsWith(Real(Path) + "\\", StringComparison.OrdinalIgnoreCase) ? v with
        {
            Deny = Deny.WorkFolder,
            Message = "여기는 작업 폴더 안입니다. 작업을 지울 때 저장한 파일도 함께 지워질 수 있으니 다른 폴더를 골라 주세요."
        } : v;
    }

    /// <summary>작업 폴더가 이 폴더 안에 있는지.</summary>
    public bool IsBelow(string folder) => (Real(Path) + "\\").StartsWith(Real(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    static string Real(string path)
    {
        string full = System.IO.Path.GetFullPath(path), rest = "";
        for (string? p = full; p is not null; p = System.IO.Path.GetDirectoryName(p))
        {
            if (Directory.Exists(p))
            {
                using var h = Win32.CreateFileW(p, Win32.FILE_READ_ATTRIBUTES, Win32.SHARE_READ | Win32.SHARE_WRITE | Win32.SHARE_DELETE, IntPtr.Zero, Win32.OPEN_EXISTING, Win32.FLAG_BACKUP, IntPtr.Zero);
                if (h.IsInvalid || Win32.FinalPath(h, guid: true) is not { Length: > 0 } f)
                    throw new IOException("저장 경로를 확인할 수 없습니다.");
                return System.IO.Path.Combine(f, rest);
            }
            rest = System.IO.Path.Combine(System.IO.Path.GetFileName(p), rest);
        }

        return full;
    }

    public string Full(string relative)
    {
        string f = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
        return Root.Contains(f) ? f : throw new IOException("작업 폴더를 벗어나는 경로입니다.");
    }

    public void Dispose()
    {
        Store.Dispose();
        Root.Dispose();
    }
}
