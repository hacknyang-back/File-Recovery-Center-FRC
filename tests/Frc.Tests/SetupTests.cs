using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using HackNyang.Frc.Setup;

namespace HackNyang.Frc.Tests;
/// <summary>설치와 제거. 진짜 Program Files와 레지스트리는 건드리지 않고 시험 폴더에서만 한다.</summary>
public class SetupTests
{
    sealed class Desk : IRegistration
    {
        public string? Version;
        public bool Fail;
        public void Add(string d, string v, long b)
        {
            if (Fail)
                throw new UnauthorizedAccessException("막힘");
            Version = v;
        }

        public void Remove() => Version = null;
    }

    static MemoryStream Pack(IEnumerable<(string Path, string Text)> files, Func<string, string>? spoil = null, (string, string)? extra = null)
    {
        var all = files.ToList();
        string list = string.Concat(all.Select(f =>
        {
            byte[] b = Encoding.UTF8.GetBytes(f.Text);
            return $"{Convert.ToHexStringLower(SHA256.HashData(b))} {b.Length} {f.Path}\n";
        }));
        if (spoil is not null)
            list = spoil(list);
        if (extra is { } x)
            all.Add(x);
        var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
            foreach (var (p, t) in all.Append((FileList.Name, list)))
            {
                using var w = new StreamWriter(z.CreateEntry(p.Replace('\\', '/')).Open(), new UTF8Encoding(false));
                w.Write(t);
            }

        m.Position = 0;
        return m;
    }

    static (string, string)[] V(string v) => [(Installer.App, "app " + v), (Installer.Uninstaller, "un " + v), (@"engines\tsk\한글 icat.exe", "icat " + v), ("only-" + v + ".dll", v)];
    static string[] Tree(string d) => [.. Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d, f)).Order(StringComparer.Ordinal)];
    [Fact]
    public void 설치하고_새_판으로_바꾸고_제거하면_남는_것이_없다()
    {
        using var t = new Temp();
        string dir = Path.Combine(t["pf"], "HackNyang", "Bokgunyang");
        var desk = new Desk();
        var i = new Installer(dir, desk);
        i.Install(Pack(V("1")), "0.1.0");
        Assert.Equal("0.1.0", desk.Version);
        Assert.Equal(5, Tree(dir).Length);
        i.Install(Pack(V("2")), "0.2.0");
        Assert.Equal("app 2", File.ReadAllText(Path.Combine(dir, Installer.App)));
        Assert.False(File.Exists(Path.Combine(dir, "only-1.dll")));
        Assert.Equal([dir], Directory.GetDirectories(Path.GetDirectoryName(dir)!));
        i.Uninstall();
        Assert.Null(desk.Version);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void 설치하지_않은_파일은_지우지_않고_다음_설치도_막지_않는다()
    {
        using var t = new Temp();
        string dir = Path.Combine(t["pf"], "HackNyang", "Bokgunyang");
        var i = new Installer(dir, new Desk());
        i.Install(Pack(V("1")), "0.1.0");
        File.WriteAllText(Path.Combine(dir, "engines", "내 파일.txt"), "내 것");
        i.Uninstall();
        Assert.Equal([@"engines\내 파일.txt"], Tree(dir));
        for (int n = 0; n < 3; n++)
        {
            i.Install(Pack(V("2")), "0.2.0");
            File.WriteAllText(Path.Combine(dir, $"또 {n}.txt"), "내 것");
        }

        Assert.Equal(4, Directory.GetFiles(t["pf"], "*.txt", SearchOption.AllDirectories).Count(f => File.ReadAllText(f) == "내 것"));
    }

    [Fact]
    public void 실패하면_예전_판이_그대로_남는다()
    {
        using var t = new Temp();
        string dir = Path.Combine(t["pf"], "HackNyang", "Bokgunyang");
        var desk = new Desk();
        var i = new Installer(dir, desk);
        i.Install(Pack(V("1")), "0.1.0");
        var before = Tree(dir);
        void Same(Action a, string part)
        {
            var e = Assert.ThrowsAny<Exception>(a);
            Assert.Contains(part, e.Message);
            Assert.Equal(before, Tree(dir));
            Assert.Equal("app 1", File.ReadAllText(Path.Combine(dir, Installer.App)));
            Assert.Equal([dir], Directory.GetDirectories(Path.GetDirectoryName(dir)!));
        }

        Same(() => i.Install(Pack(V("2"), l => l.Replace(l[..8], "00000000")), "2"), "내용이 다릅니다");
        Same(() => i.Install(Pack(V("2"), extra: ("evil.dll", "x")), "2"), "온전하지");
        Same(() => i.Install(Pack(V("2"), l => l + new string('0', 64) + " 1 none.dll\n"), "2"), "온전하지");
        foreach (string bad in new[]
        {
            @"..\evil.dll",
            @"C:\evil.dll",
            @"\evil.dll",
            @"a\..\..\evil.dll",
            "a:b",
            "a/b",
            @"a\\b",
            "점.",
            ""
        }

        )
            Same(() => i.Install(Pack(V("2"), l => l + new string('0', 64) + " 1 " + bad + "\n"), "2"), "목록이 올바르지");
        desk.Fail = true;
        Same(() => i.Install(Pack(V("2")), "2"), "막힘");
        desk.Fail = false;
        using (File.Open(Path.Combine(dir, Installer.App), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Same(() => i.Install(Pack(V("2")), "2"), "열려 있습니다");
            Same(() => i.Uninstall(), "열려 있습니다");
        }

        i.Install(Pack(V("2")), "0.2.0");
        Assert.Equal("app 2", File.ReadAllText(Path.Combine(dir, Installer.App)));
    }

    [Fact]
    public void 처음_설치가_실패하면_아무것도_남기지_않고_링크_폴더에는_설치하지_않는다()
    {
        using var t = new Temp();
        string dir = Path.Combine(t["pf"], "HackNyang", "Bokgunyang");
        var desk = new Desk
        {
            Fail = true
        };
        Assert.ThrowsAny<Exception>(() => new Installer(dir, desk).Install(Pack(V("1")), "1"));
        Assert.Null(desk.Version);
        Assert.Empty(Directory.GetFileSystemEntries(Path.GetDirectoryName(dir)!));
        Directory.CreateDirectory(t["real"]);
        File.WriteAllText(Path.Combine(t["real"], "x.txt"), "x");
        var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c mklink /j \"{dir}\" \"{t["real"]}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(dir));
        Assert.Contains("링크", Assert.Throws<SetupException>(() => new Installer(dir, new Desk()).Install(Pack(V("1")), "1")).Message);
        Assert.Single(Directory.GetFiles(t["real"]));
        Directory.Delete(dir);
    }

    // ── 2026-12-25 독립 검토에서 나온 문제 ──
    [Fact]
    public void 되돌리다가_파일이_잠겨_있어도_예전_판을_잃지_않는다()
    {
        using var t = new Temp();
        string dir = Path.Combine(t["pf"], "HackNyang", "Bokgunyang");
        var i = new Installer(dir, new Desk());
        i.Install(Pack(V("1")), "0.1.0");
        double held = 0;
        i.BeforeRegister = () =>
        {
            var hold = new FileStream(Path.Combine(dir, "only-2.dll"), FileMode.Open, FileAccess.Read, FileShare.Read); // 백신이 방금 쓴 파일을 잠깐 붙잡은 상황
            var t = System.Diagnostics.Stopwatch.StartNew();
            // 푸는 일을 스레드 풀에 맡기면, 기계가 바쁠 때 몇 초씩 늦어져 "잠깐 붙잡은" 상황이 아니게 된다
            new Thread(() =>
            {
                Thread.Sleep(700);
                hold.Dispose();
                held = t.Elapsed.TotalMilliseconds;
            }) { IsBackground = true }.Start();
            throw new IOException("막힘");
        };
        string said = Assert.ThrowsAny<Exception>(() => i.Install(Pack(V("2")), "0.2.0")).Message;
        Assert.True(said.Contains("막힘"), $"{said} (붙잡은 시간 {held:0}ms)");
        Assert.Equal("app 1", File.ReadAllText(Path.Combine(dir, Installer.App)));
        Assert.True(File.Exists(Path.Combine(dir, "only-1.dll")));
        i.BeforeRegister = null;
        i.Install(Pack(V("2")), "0.2.0");
        Assert.Equal([dir], Directory.GetDirectories(Path.GetDirectoryName(dir)!)); // 남은 것도 다음 설치가 치운다
    }

    [Fact]
    public void 새_판을_설치한_뒤_예전_판을_못_치워도_설치는_성공이다()
    {
        using var t = new Temp();
        string dir = Path.Combine(t["pf"], "HackNyang", "Bokgunyang");
        var desk = new Desk();
        var i = new Installer(dir, desk);
        i.Install(Pack(V("1")), "0.1.0");
        FileStream? hold = null;
        i.BeforeRegister = () => hold = new FileStream(Path.Combine(dir + ".old", "only-1.dll"), FileMode.Open, FileAccess.Read, FileShare.Read);
        i.Install(Pack(V("2")), "0.2.0");
        Assert.Equal("0.2.0", desk.Version);
        Assert.Equal("app 2", File.ReadAllText(Path.Combine(dir, Installer.App)));
        hold!.Dispose();
        i.BeforeRegister = null;
        i.Install(Pack(V("3")), "0.3.0");
        Assert.Equal([dir], Directory.GetDirectories(Path.GetDirectoryName(dir)!));
    }

    [Fact]
    public void 제거가_도중에_막히면_앱_목록에_남아_다시_제거할_수_있다()
    {
        using var t = new Temp();
        string dir = Path.Combine(t["pf"], "HackNyang", "Bokgunyang");
        var desk = new Desk();
        var i = new Installer(dir, desk);
        i.Install(Pack(V("1")), "0.1.0");
        var before = Tree(dir);
        using (File.Open(Path.Combine(dir, @"engines\tsk\한글 icat.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<Exception>(() => i.Uninstall());
        Assert.Equal("0.1.0", desk.Version);
        Assert.Equal(before, Tree(dir));
        i.Uninstall();
        Assert.Null(desk.Version);
        Assert.False(Directory.Exists(dir));
    }
}
