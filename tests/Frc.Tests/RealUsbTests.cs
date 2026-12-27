using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using HackNyang.Frc.App;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;
using Xunit.Abstractions;

namespace HackNyang.Frc.Tests;
/// <summary>
/// 진짜 USB로 하는 시험. 환경 변수를 주지 않으면 모두 건너뛴다.
/// FRC_USB에 "글자,디스크 번호,바이트 크기,지문 앞 16자"를 적은 USB 하나만 쓰고, 쓰기 전마다 네 가지와 이동식인지를 다시 확인한다.
/// 지우고 포맷하므로 비워도 되는 USB에만 쓴다.
/// </summary>
sealed class UsbFactAttribute : FactAttribute
{
    public UsbFactAttribute(string what)
    {
        if (Usb.Env("FRC_USB") is null || !(Usb.Env("FRC_USB_DO") ?? "").Split(',').Contains(what))
            Skip = "진짜 USB 시험은 FRC_USB와 FRC_USB_DO를 적었을 때만 합니다.";
    }
}

static class Usb
{
    public static string? Env(string n) => Environment.GetEnvironmentVariable(n) is { Length: > 0 } v ? v : null;
    public static string Work => Env("FRC_USB_WORK") ?? throw new InvalidOperationException("FRC_USB_WORK가 없습니다.");

    /// <summary>적어 둔 그 USB가 맞을 때만 돌려준다. 하나라도 다르면 멈춘다.</summary>
    public static (DiskInfo D, VolumeInfo V) Require()
    {
        string[] w = Env("FRC_USB")!.Split(',');
        int n = int.Parse(w[1]);
        var d = new DeviceCatalog().List().SingleOrDefault(d => d.Number == n) ?? throw new InvalidOperationException("그 번호의 디스크가 없습니다.");
        void Must(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("시험할 USB가 아닙니다: " + what);
        }

        Must(d.Size == long.Parse(w[2]) && d.Size < 9_000_000_000, "크기");
        Must(w[3].Length == 16 && d.BlockKey.StartsWith(w[3], StringComparison.Ordinal), "지문(이름, 일련번호, 크기)");
        Must(d is { Bus: BusType.Usb, Removable: true, IsSystem: false }, "이동식 USB");
        Must(d.Volumes.Count == 1, "드라이브가 하나");
        var v = d.Volumes[0];
        Must(v.Letter == w[0] + ":\\" && v.Disks.SequenceEqual([n]), "드라이브 글자");
        Must(new DiskLocator().Locate(w[0] + ":\\").Disks.SequenceEqual([n]), "글자가 가리키는 디스크");
        return (d, v);
    }

    public sealed record Made(string Round, string Name, long Size, string Sha);

    static string MadeFile => Path.Combine(Work, "made.json");

    /// <summary>지금까지 USB에 넣은 모든 시험 파일. 차례마다 내용이 달라 앞 차례의 찌꺼기를 되찾은 것과 헷갈리지 않는다.</summary>
    public static List<Made> All() => File.Exists(MadeFile) ? JsonSerializer.Deserialize<List<Made>>(File.ReadAllText(MadeFile))! : [];

    /// <summary>파일은 멀쩡하게 열리는 채로 두고, 그 형식이 허락하는 자리에 차례 이름을 적어 내용을 다르게 만든다.</summary>
    static byte[] Stamp(byte[] b, string ext, string text)
    {
        byte[] t = Encoding.UTF8.GetBytes(text), len = new byte[4];
        switch (ext)
        {
            case ".jpg":
                return [.. b[..2], 0xFF, 0xFE, (byte)((t.Length + 2) >> 8), (byte)(t.Length + 2), .. t, .. b[2..]];
            case ".png":
                byte[] body = [.. "tEXtComment\0"u8, .. t];
                BinaryPrimitives.WriteInt32BigEndian(len, body.Length - 4);
                byte[] crc = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(crc, Crc(body));
                return [.. b[..^12], .. len, .. body, .. crc, .. b[^12..]];
            case ".mp4" or ".mov":
                BinaryPrimitives.WriteInt32BigEndian(len, t.Length + 8);
                return [.. b, .. len, .. "free"u8, .. t];
            default:
                return [.. b, .. t];
        }
    }

    static uint Crc(byte[] b)
    {
        uint c = ~0u;
        foreach (byte x in b)
        {
            c ^= x;
            for (int i = 0; i < 8; i++)
                c = (c & 1) != 0 ? c >> 1 ^ 0xEDB88320 : c >> 1;
        }

        return ~c;
    }

    /// <summary>시험 파일 44개를 USB에 넣고 해시를 적어 둔다. 폴더 이름은 한글이다.</summary>
    public static (string Folder, List<Made> Files) Fill(string round)
    {
        var (_, v) = Require();
        string top = v.Letter + "시험 " + round;
        var made = new List<Made>();
        foreach (string f in Directory.GetFiles(Env("FRC_USB_FILES")!, "*", SearchOption.AllDirectories).Order())
        {
            string ext = Path.GetExtension(f).ToLowerInvariant(), dir = Path.Combine(top, ext switch { ".jpg" => "여행 사진", ".png" => "화면 그림", ".mp4" or ".mov" => "영상", _ => "기타" });
            byte[] b = Stamp(File.ReadAllBytes(f), ext, $"HackNyang FRC {round} {Path.GetFileName(f)}");
            Directory.CreateDirectory(dir);
            using (var o = new FileStream(Path.Combine(dir, Path.GetFileName(f)), FileMode.CreateNew, FileAccess.Write))
            {
                o.Write(b);
                o.Flush(true);
            }

            made.Add(new(round, Path.GetFileName(f), b.Length, Lab.Sha(b)));
        }

        File.WriteAllText(MadeFile, JsonSerializer.Serialize(All().Concat(made).ToList()));
        return (top, made);
    }

    /// <summary>Windows의 빠른 포맷. 바로 앞에서 그 USB가 맞는지 다시 확인한다.</summary>
    public static string Format(string fs, string label = "FRCTEST")
    {
        var (_, v) = Require();
        string drive = v.Letter!.TrimEnd('\\');
        if (drive.Length != 2 || drive == Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\'))
            throw new InvalidOperationException("포맷하면 안 되는 드라이브");
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "format.com"), $"{drive} /FS:{fs} /Q /X /V:{label} /Y") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new IOException($"포맷 실패 {p.ExitCode}: {o}");
        var now = Require().V;
        if (now.FileSystem != fs)
            throw new IOException($"포맷 뒤 파일시스템이 {now.FileSystem}입니다.");
        return $"{now.FileSystem} {now.Label}";
    }

    /// <summary>
    /// 오래 읽은 뒤 쉬는 시간. 2026-12-25에 8GB USB가 11분쯤 쉬지 않고 읽는 동안 사라졌다. FRC_USB_REST에 초를 적는다.
    /// </summary>
    public static void Rest(double part = 1) => Thread.Sleep(TimeSpan.FromSeconds(part * int.Parse(Env("FRC_USB_REST") ?? "0")));

    /// <summary>4GB가 넘는 영상 하나. 멀쩡한 영상 뒤에 "건너뛰어도 되는" 큰 상자를 붙이므로 열리는 파일이고, 안은 압축되지 않는 자료다.</summary>
    public static (string Folder, List<Made> Files) FillBig(string round, long size)
    {
        var (_, v) = Require();
        string top = v.Letter + "시험 " + round, name = "긴 영상.mp4";
        byte[] head = File.ReadAllBytes(Directory.GetFiles(Env("FRC_USB_FILES")!, "*.mp4", SearchOption.AllDirectories).Order().First()), box = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(box, 1); // 1이면 진짜 크기는 뒤의 8바이트에 있다
        "free"u8.CopyTo(box.AsSpan(4));
        BinaryPrimitives.WriteInt64BigEndian(box.AsSpan(8), size - head.Length);
        Directory.CreateDirectory(top);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var o = new FileStream(Path.Combine(top, name), FileMode.CreateNew, FileAccess.Write))
        {
            void Put(ReadOnlySpan<byte> b)
            {
                h.AppendData(b);
                o.Write(b);
            }

            Put(head);
            Put(box);
            byte[] b = new byte[4 << 20];
            while (o.Position < size)
            {
                RandomNumberGenerator.Fill(b);
                Put(b.AsSpan(0, (int)Math.Min(b.Length, size - o.Position)));
            }

            o.Flush(true);
        }

        var made = new List<Made> { new(round, name, size, Convert.ToHexStringLower(h.GetHashAndReset())) };
        File.WriteAllText(MadeFile, JsonSerializer.Serialize(All().Concat(made).ToList()));
        return (top, made);
    }

    const int Piece = 1 << 20;
    static readonly Dictionary<long, string> Map = [];
    static readonly Dictionary<long, byte[]> Kept = [];
    static bool Near(long at) => at < 160L << 20 || at >= (3L << 30) - (32L << 20) && at < (3L << 30) + (64L << 20);

    /// <summary>1MB 조각을 앞서 본 것과 견주고, 바뀐 자리를 16바이트 줄로 적는다.</summary>
    static void Look(long at, ReadOnlySpan<byte> b, List<string> say)
    {
        string sha = Convert.ToHexStringLower(SHA256.HashData(b));
        if (Map.TryGetValue(at, out string? old) && old != sha)
        {
            say.Add($"바뀐 조각 {at} (1MB)");
            int lines = 0;
            if (Kept.TryGetValue(at, out byte[]? was) && was.Length == b.Length)
                for (int i = 0; i < b.Length && lines < 40; i += 16)
                    if (!b.Slice(i, 16).SequenceEqual(was.AsSpan(i, 16)))
                    {
                        lines++;
                        say.Add($"  {at + i}: {Convert.ToHexString(was, i, 16)} -> {Convert.ToHexString(b.Slice(i, 16))}");
                    }
            string dump = Path.Combine(Work, $"changed-{DateTime.Now:HHmmss}-{at}");
            File.WriteAllBytes(dump + "-after.bin", b.ToArray());
            if (was is not null)
                File.WriteAllBytes(dump + "-before.bin", was);
        }

        Map[at] = sha;
        if (Near(at))
            Kept[at] = b.ToArray();
    }

    /// <summary>관리 정보가 있는 곳만 빨리 본다. 처음 부르면 외워 두고, 다음부터 바뀐 것을 돌려준다.</summary>
    public static List<string> Peek()
    {
        var (d, v) = Require();
        using var r = SourceReader.OpenVolume(v.Letter![0], v.Size, d.SectorSize);
        var say = new List<string>();
        byte[] b = new byte[Piece];
        for (long at = 0; at < v.Size; at += Piece)
            if (Near(at) && r.Read(at, b) is > 0 and var n)
                Look(at, b.AsSpan(0, n), say);
        return say;
    }

    public static void Forget()
    {
        Map.Clear();
        Kept.Clear();
    }

    public static List<string> Changed { get; } = [];

    public static string HashVolume()
    {
        Changed.Clear();
        var (d, v) = Require();
        using var r = SourceReader.OpenVolume(v.Letter![0], v.Size, d.SectorSize);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] b = new byte[4 << 20];
        long at = 0;
        for (int n; (n = r.Read(at, b)) > 0; at += n)
        {
            h.AppendData(b, 0, n);
            for (int i = 0; i < n; i += Piece)
                Look(at + i, b.AsSpan(i, Math.Min(Piece, n - i)), Changed);
            if (at / (1L << 30) != (at + n) / (1L << 30))
                Rest(0.2);
        }

        Rest();
        return $"{Convert.ToHexStringLower(h.GetHashAndReset())} ({at}바이트 읽음, 볼륨 {v.Size})";
    }
}

[Collection("ui")]
public class RealUsbTests(ITestOutputHelper output)
{
    readonly Stopwatch _clock = Stopwatch.StartNew();
    void Say(string s)
    {
        output.WriteLine(s);
        Directory.CreateDirectory(Usb.Work);
        File.AppendAllText(Path.Combine(Usb.Work, "log.txt"), $"[{_clock.Elapsed.TotalSeconds,7:0.0}] {s}\n");
    }

    /// <summary>장치 목록과 디스크 판정은 진짜를 쓰고, 작업 폴더는 정해 준 곳만 쓴다.</summary>
    static Shell Open(string dir)
    {
        Directory.CreateDirectory(dir);
        var s = new Settings
        {
            FilePath = Path.Combine(dir, "settings.json"),
            WorkRoot = Path.Combine(dir, "works")
        };
        var shell = new Shell(new AppHost(Lab.Engines, new DiskLocator(), new DeviceCatalog(), s, Path.Combine(dir, "none.exe")))
        {
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1280,
            Height = 800
        };
        shell.Show();
        return shell;
    }

    [UsbFact("list")]
    public void 장치_목록()
    {
        foreach (var d in new DeviceCatalog().List())
            Say($"{d.Number} {d.KindName} | {d.Model} | {d.Bus} 이동식 {d.Removable} | {d.Size} | 섹터 {d.SectorSize} | 탐색 지연 {d.SeekPenalty} TRIM {d.Trim} | {d.Health} | 시스템 {d.IsSystem} | 드라이브 {string.Join(' ', d.Volumes.Select(v => $"{v.Letter}[{v.FileSystem} {v.Size}]"))} | {d.BlockKey[..16]}");
    }

    [UsbFact("time")]
    public void 장치_목록에_걸리는_시간()
    {
        var c = new DeviceCatalog();
        for (int i = 0; i < 6; i++)
        {
            var t = Stopwatch.StartNew();
            c.List();
            Say($"목록 {t.ElapsedMilliseconds}ms");
        }

        var (usb, vol) = Usb.Require();
        var g = new WriteGuard(new DiskLocator(), c, SourceRef.Device(usb, vol.Letter));
        for (int i = 0; i < 4; i++)
        {
            var t = Stopwatch.StartNew();
            var v = g.Check(Usb.Work);
            Say($"저장 위치 확인 {t.ElapsedMilliseconds}ms {v.Ok}");
        }

        Say("USB 자신: " + g.Check(vol.Letter + "x").Deny);
    }

    /// <summary>상황을 고르는 것부터 결과가 나올 때까지 화면으로 간다. 드라이브 글자가 맞는 줄만 고른다.</summary>
    async Task<RecoveryJob> Search(Shell s, string shots, string situation, bool deep)
    {
        var (_, v) = Usb.Require();
        await Ui0.Click(s, "Situation" + situation);
        await Ui0.Listed(s);
        await Ui0.Shot(s, Path.Combine(shots, "1-device.png"));
        var pick = Ui0.All<RadioButton>(s).Single(r => UIElementAutomationPeer.CreatePeerForElement(r).GetName().Contains($"({v.Letter!.TrimEnd('\\')})"));
        Say("장치 줄: " + UIElementAutomationPeer.CreatePeerForElement(pick).GetName());
        Assert.True(pick.IsEnabled);
        pick.IsChecked = true;
        await Ui0.Click(s, "Next");
        if (s.DialogOpen)
        {
            Say("다음을 누르자 묻는 창: " + Ui0.Words(s));
            await Ui0.Shot(s, Path.Combine(shots, "2-ask.png"));
            await Ui0.Click(s, "Dialog0");
        }

        var page = Assert.IsType<MethodPage>(s.Current);
        Say("권한 방식: " + s.Host.Method);
        await Ui0.Shot(s, Path.Combine(shots, "2-method.png"));
        if (s.Host.Method != Method.Direct)
        {
            Ui0.All<RadioButton>(page).Single(r => UIElementAutomationPeer.CreatePeerForElement(r).GetName() == "일반 복구").IsChecked = true;
            await Ui0.Idle();
        }

        Assert.Equal(Method.Direct, s.Host.Method);
        await Ui0.Until(() => Ui0.Words(s).Contains(s.Host.Settings.WorkRoot!), "작업 폴더 확인", 60); // 쉬던 외장하드가 있으면 몇 초 걸린다. 다른 드라이브를 작업 폴더로 고르지 않았다
        await Ui0.Click(s, "Start");
        await Ui0.Until(() => s.Current is SearchPage || s.DialogOpen, "검색 시작");
        if (s.Current is not SearchPage)
            throw new InvalidOperationException("시작하지 못함: " + Ui0.Words(s));
        var job = s.Host.Job!;
        int shot = 0;
        for (var c = Stopwatch.StartNew(); !(job.Phase == JobPhase.Idle && job.View.Get("quick") is not null || s.DialogOpen) && c.Elapsed.TotalMinutes < 30; await Task.Delay(500))
            if (c.Elapsed.TotalSeconds > 30 * (shot + 1))
            {
                Say("  " + string.Join(" / ", Ui0.Words(s).Split('\n').Where(l => l.Contains("지남"))));
                if (++shot == 2)
                    await Ui0.Shot(s, Path.Combine(shots, "3-quick.png"));
            }

        Say($"빠른 검색이 읽은 양 {job.QuickRead} / {job.Plan.SourceLength}");
        Say($"빠른 검색: {job.View.Get("quick")} ({job.QuickTook.TotalSeconds:0.0}초)");
        await Ui0.Until(() => s.DialogOpen || s.Current is ResultPage, "빠른 검색 다음", 30);
        await Ui0.Shot(s, Path.Combine(shots, "3-after-quick.png"));
        while (s.DialogOpen)
        {
            Say("묻는 창: " + string.Join(" / ", Ui0.Words(s).Split('\n').TakeLast(8)));
            if (job.SourceLost)
                throw new IOException("찾는 도중에 USB가 사라졌습니다. 화면: " + Ui0.Words(s));
            bool ask = Ui0.Find(s, "Dialog1") is not null;
            await Ui0.Click(s, ask && !deep ? "Dialog1" : "Dialog0");
            await Task.Delay(300);
            await Ui0.Idle();
        }

        if (deep)
        {
            if (job.Phase == JobPhase.Idle)
                await Task.Run(() => Usb.Rest());
            await Peek("빠른 검색 뒤, 정밀 검색 앞");
            if (job.Phase == JobPhase.Idle && job.View.Get("deep") is null)
                s.RunDeep();
            await Ui0.Until(() => job.Phase == JobPhase.Deep, "정밀 검색 시작", 30);
            var t = Stopwatch.StartNew();
            await Ui0.Until(() => job.Phase == JobPhase.Idle, "정밀 검색", 3 * 3600);
            Say($"정밀 검색: {job.View.Get("deep")} ({t.Elapsed.TotalSeconds:0}초, {job.View.Get("deep_end")})");
        }

        await Ui0.Until(() => job.CheckingLeft == 0, "내용 검사", 1800);
        await Task.Delay(2500); // 뒤에서 도는 검사가 마지막으로 한 번 더 둘러볼 시간
        await Ui0.Until(() => job.CheckingLeft == 0, "내용 검사", 1800);
        return job;
    }

    void Tally(RecoveryJob job)
    {
        var c = job.View.Counts(true);
        Say($"지워진 후보: 검사 통과 {c.Passed}, 손상 의심 {c.Suspect}, 확인 못 함 {c.Unknown}");
        Say("종류: " + string.Join(", ", job.View.KindCounts(new Filter { DeletedOnly = true }).OrderBy(x => x.Key).Select(x => $"{Kinds.Label(x.Key)} {x.Value}")));
    }

    /// <summary>아무것도 쓰지 않고 있는 그대로 읽어 본다. 이름과 내용은 적지 않고 개수와 종류만 적는다.</summary>
    [UsbFact("look")]
    public Task 있는_그대로_읽기만_한다() => Ui0.Run(async () =>
    {
        string dir = Path.Combine(Usb.Work, "look");
        string before = await Task.Run(Usb.HashVolume);
        Say("읽기 전 해시: " + before);
        var s = Open(dir);
        var job = await Search(s, Path.Combine(dir, "shots"), "Deleted", true);
        Tally(job);
        await s.ReleaseJob();
        string after = await Task.Run(Usb.HashVolume);
        Say("읽은 뒤 해시: " + after);
        Assert.Equal(before, after);
    });

    /// <summary>결과 화면에서 손상 의심까지 모두 골라 저장하고, 저장된 파일을 넣어 둔 파일과 해시로 견준다.</summary>
    async Task<(int Same, int False)> Compare(Shell s, RecoveryJob job, List<Usb.Made> want, string dir, string what)
    {
        Tally(job);
        await Ui0.Until(() => s.Current is ResultPage, "결과 화면", 30);
        await Ui0.Shot(s, Path.Combine(dir, "shots", "4-result.png"));
        await Ui0.Click(s, "SelectAll");
        await Ui0.Until(() => Ui0.Find(s, "Suspects") is { IsEnabled: true }, "손상 의심 포함 단추");
        await Ui0.Click(s, "Suspects");
        await Task.Delay(1000);
        await Ui0.Click(s, "Recover");
        await Ui0.Until(() => s.Current is SavePage && Ui0.Find(s, "StartSave") is not null || s.DialogOpen, "저장 화면");
        if (s.DialogOpen)
            throw new InvalidOperationException("저장 전에 묻는 창: " + Ui0.Words(s));
        string to = Path.Combine(dir, "out");
        ((SavePage)s.Current).Pick(to);
        await Ui0.Shot(s, Path.Combine(dir, "shots", "5-save.png"));
        await Ui0.Click(s, "StartSave");
        await Ui0.Until(() => Ui0.Words(s).Contains("저장을 마쳤습니다") || s.DialogOpen, "저장 끝", 3600);
        await Ui0.Shot(s, Path.Combine(dir, "shots", "6-done.png"));
        Say("저장 화면: " + string.Join(" / ", Ui0.Words(s).Split('\n').Take(8)));
        // 보고서의 표(csv)에서 상태와 해시를 읽는다. 저장된 파일의 해시는 따로 다시 잰다.
        var files = Directory.GetFiles(to, "*", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith("복구 ")).ToList();
        var shas = files.ToDictionary(f => f, Lab.ShaFile);
        var got = shas.Values.ToHashSet();
        var all = Usb.All().Select(m => m.Sha).ToHashSet();
        var csv = File.ReadAllLines(Directory.GetFiles(to, "복구 목록*.csv").Single());
        int same = want.Count(m => got.Contains(m.Sha));
        var names = files.GroupBy(Path.GetFileName).ToDictionary(g => g.Key!, g => g.ToList());
        int named = want.Count(m => files.Any(f => shas[f] == m.Sha && Path.GetFileName(f) == m.Name));
        // 이번이나 앞에서 넣은 어떤 파일과도 같지 않은데 "검사 통과"가 붙은 것
        var liars = csv.Skip(1).Where(l => l.StartsWith("\"검사 통과\"") && !all.Any(l.Contains)).ToList();
        foreach (string l in liars)
            Say("  넣은 적 없는 내용인데 통과: " + l);
        foreach (var m in want.Where(m => !got.Contains(m.Sha)))
            Say($"  못 되찾음: {m.Name} {m.Size} / 이름이 같은 것: {string.Join(", ", csv.Where(l => l.Contains(m.Name)).Select(l => l[..Math.Min(l.Length, 160)]))}");
        Say($"{what}: 해시가 같은 것 {same}/{want.Count}, 그중 이름까지 같은 것 {named}, 저장한 파일 {files.Count}, 표의 줄 {csv.Length - 1}, 출처를 모르는 통과 {liars.Count}");
        return (same, liars.Count);
    }

    /// <summary>한 파일시스템으로 지우기와 빠른 포맷을 차례로 해 본다. FRC_USB_FS에 exFAT, FAT32, NTFS 가운데 하나를 적는다.</summary>
    async Task Round(string scenario)
    {
        string fs = Usb.Env("FRC_USB_FS")!, round = $"{fs}-{scenario}-{DateTime.Now:HHmmss}", dir = Path.Combine(Usb.Work, round);
        Say($"==== {round}");
        Say("포맷: " + await Task.Run(() => Usb.Format(fs)));
        var t = Stopwatch.StartNew();
        var (folder, want) = await Task.Run(() => scenario == "big" ? Usb.FillBig(round, (4L << 30) + (200 << 20)) : Usb.Fill(round));
        Say($"파일 {want.Count}개를 넣음 ({t.Elapsed.TotalSeconds:0}초)");
        if (scenario != "format")
        {
            Usb.Require();
            Directory.Delete(folder, true);
            Say("모두 지움");
        }
        else
            Say("다시 빠른 포맷: " + await Task.Run(() => Usb.Format(fs)));
        // 포맷하면 Windows가 1~3초 뒤에 System Volume Information을 스스로 쓴다(2026-12-27 확인). 그 전에 재면 복구냥이 바꾼 것처럼 보이므로 1분 동안 조용할 때까지 기다린다.
        Usb.Forget();
        await Task.Delay(20_000);
        await Task.Run(Usb.Peek);
        for (int quiet = 0, n = 0; quiet < 2; n++)
        {
            await Task.Delay(30_000);
            quiet = (await Task.Run(Usb.Peek)).Count == 0 ? quiet + 1 : 0;
            if (n > 20)
                throw new InvalidOperationException("Windows가 10분 넘게 USB에 쓰고 있어 잴 수 없습니다.");
        }

        Usb.Forget();
        string before = await Task.Run(Usb.HashVolume);
        Say("찾기 전 해시: " + before);
        await Peek("해시를 잰 바로 뒤");
        var s = Open(dir);
        var job = await Search(s, Path.Combine(dir, "shots"), scenario == "format" ? "Formatted" : "Deleted", scenario == "format");
        await Peek("검색 뒤");
        var (same, _) = await Compare(s, job, want, dir, round);
        await s.ReleaseJob();
        await Peek("저장 뒤");
        await Task.Run(() => Usb.Rest());
        string after = await Task.Run(Usb.HashVolume);
        foreach (string l in Usb.Changed)
            Say("  " + l);
        Say("찾은 뒤 해시: " + after + (before == after ? " 그대로" : " 바뀜!"));
        Assert.Equal(before, after);
        Assert.Equal(want.Count, same);
    }

    async Task Peek(string when)
    {
        var l = await Task.Run(Usb.Peek);
        Say($"관리 정보 [{when}] {DateTime.Now:HH:mm:ss}: {(l.Count == 0 ? "그대로" : "바뀜!")}");
        foreach (string x in l)
            Say("  " + x);
    }

    [UsbFact("delete")]
    public Task 지운_파일을_되찾는다() => Ui0.Run(() => Round("delete"));
    /// <summary>FAT32에는 4GB가 넘는 파일을 넣을 수 없으므로 exFAT이나 NTFS로 한다. C:에 9GB쯤 여유가 있어야 한다.</summary>
    [UsbFact("big")]
    public Task 넷_기가가_넘는_영상을_되찾는다() => Ui0.Run(() => Round("big"));
    [UsbFact("format")]
    public Task 빠른_포맷한_뒤_되찾는다() => Ui0.Run(() => Round("format"));
}
