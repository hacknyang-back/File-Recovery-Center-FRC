using HackNyang.Frc.Safety;
using Xunit;

namespace HackNyang.Frc.Tests;

public class SafeNameTests
{
    [Theory]
    [InlineData("사진.jpg", "사진.jpg")]
    [InlineData("a:b.txt", "a_b.txt")]
    [InlineData("file.txt::$DATA", "file.txt__$DATA")]
    [InlineData("CON", "_CON")]
    [InlineData("nul.jpg", "_nul.jpg")]
    [InlineData("Com1 .txt", "_Com1 .txt")]
    [InlineData("LPT²", "_LPT²")]
    [InlineData("끝점...", "끝점")]
    [InlineData("  ", "_")]
    [InlineData("", "_")]
    [InlineData("..", "_")]
    [InlineData("a\u0001b", "a_b")]
    [InlineData("사진\u202Egpj.exe", "사진_gpj.exe")]
    [InlineData("🐱.png", "🐱.png")]
    public void 위험한_이름을_바꾼다(string raw, string expected) => Assert.Equal(expected, SafeNames.Component(raw));
    [Fact]
    public void 짝이_깨진_글자를_바꾼다() => Assert.Equal("_깨진짝.png", SafeNames.Component("\uD83D깨진짝.png"));
    [Theory]
    [InlineData(@"..\..\Windows\System32", "evil.dll")]
    [InlineData("/../../a", "../../b.txt")]
    [InlineData(@"C:\Windows", @"C:\x.txt")]
    [InlineData(@"\\server\share", "x")]
    [InlineData("a/./b/..", "...")]
    public void 폴더를_벗어나지_못한다(string folder, string name)
    {
        string root = @"C:\out\결과";
        string rel = SafeNames.Relative(root, folder, name);
        Assert.False(Path.IsPathRooted(rel));
        string full = Path.GetFullPath(Path.Combine(root, rel));
        Assert.StartsWith(root + "\\", full);
        Assert.Equal(Path.Combine(root, rel), full);
    }

    [Fact]
    public void 긴_경로를_줄이고_확장자는_지킨다()
    {
        string folder = string.Join('/', Enumerable.Repeat(new string('가', 200), 12)), name = new string('나', 300) + ".docx";
        string rel = SafeNames.Relative(@"C:\out", folder, name);
        Assert.True(Path.Combine(@"C:\out", rel).Length <= SafeNames.MaxPath, rel.Length.ToString());
        Assert.EndsWith(".docx", rel);
        Assert.NotEqual(rel, SafeNames.Relative(@"C:\out", folder, new string('나', 299) + "다.docx"));
    }

    [Theory]
    [InlineData("a.exe", true), InlineData("a.JPG", false), InlineData("a.jpg.lnk", true), InlineData("보고서.docm", true), InlineData("보고서.docx", false)]
    public void 실행될_수_있는_종류를_알아본다(string n, bool risky) => Assert.Equal(risky, SafeNames.IsRisky(n));
}

public class PlaceTests
{
    [Fact]
    public void 시스템_폴더의_디스크를_알아낸다()
    {
        var p = new DiskLocator().Locate(Environment.SystemDirectory);
        Assert.NotEqual(PlaceKind.Network, p.Kind);
        Assert.False(string.IsNullOrEmpty(p.FinalPath));
    }

    [Fact]
    public void 아직_없는_폴더는_윗폴더로_판정한다()
    {
        using var t = new Temp();
        var l = new DiskLocator();
        Assert.Equal(l.Locate(t.Path).Disks, l.Locate(t[@"없는\폴더\파일.bin"]).Disks);
    }

    [Fact]
    public void 정션은_가리키는_곳의_디스크로_판정한다()
    {
        // 다른 디스크가 있으면 그쪽 뿌리를 가리키게 한다. 읽기만 하고 아무것도 쓰지 않는다.
        var l = new DiskLocator();
        using var t = new Temp();
        int[] home = [.. l.Locate(t.Path).Disks];
        string target = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).FirstOrDefault(r => l.Locate(r) is { Known: true } p && !p.Disks.Intersect(home).Any()) ?? Environment.SystemDirectory;
        Temp.Junction(t["링크"], target);
        Assert.Equal(l.Locate(target).Disks, l.Locate(t[@"링크"]).Disks);
        Assert.Equal(l.Locate(target).Disks, l.Locate(t[@"링크\아직 없는 폴더"]).Disks);
        Directory.Delete(t["링크"]);
    }

    [Fact]
    public void 대상이_사라진_정션은_모름이다()
    {
        using var t = new Temp();
        Directory.CreateDirectory(t["진짜"]);
        Temp.Junction(t["링크"], t["진짜"]);
        Directory.Delete(t["진짜"]);
        Assert.False(new DiskLocator().Locate(t["링크"]).Known);
        Assert.False(new DiskLocator().Locate(t[@"링크\안"]).Known);
    }

    [Theory]
    [InlineData(@"\\.\PhysicalDrive0"), InlineData(@"\\?\C:\Windows"), InlineData("con\0"), InlineData(@"\\.\C:")]
    public void 장치_경로와_이상한_경로는_모름이다(string path) => Assert.False(new DiskLocator().Locate(path).Known);
    [Fact]
    public void 장치_목록을_권한_없이_얻는다()
    {
        var disks = new DeviceCatalog().List();
        Assert.All(disks, d =>
        {
            Assert.NotEmpty(d.Model);
            Assert.Equal(64, d.Fingerprint.Length);
        });
        Assert.True(disks.Count(d => d.IsSystem) <= disks.Count);
    }
}

public class WriteGuardTests
{
    static DiskInfo Pc => FakeDevices.Usb(0, "PC에 달린 디스크");
    static WriteGuard Guard(Func<string, Place> where, params DiskInfo[] disks) => new(new FakeLocator(where), new FakeDevices(disks), SourceRef.Device(disks[0], @"E:\"));
    [Fact]
    public void 같은_디스크의_다른_드라이브도_막는다()
    {
        var g = Guard(_ => FakeLocator.On(3, @"F:\결과"), FakeDevices.Usb(3));
        var v = g.Check(@"F:\결과");
        Assert.Equal(Deny.SameDisk, v.Deny);
        Assert.Contains("F:는 E:와 같은 디스크", v.Message);
    }

    [Fact]
    public void 다른_디스크는_된다() => Assert.True(Guard(_ => FakeLocator.On(0), FakeDevices.Usb(3), Pc).Check(@"D:\x").Ok);
    [Theory]
    [InlineData(PlaceKind.Network), InlineData(PlaceKind.VirtualDisk), InlineData(PlaceKind.StorageSpaces), InlineData(PlaceKind.Unknown)]
    public void 모르는_위치는_막는다(PlaceKind k) => Assert.Equal(Deny.Undeterminable, Guard(p => new Place(k, [], p, null), FakeDevices.Usb(3)).Check(@"Z:\x").Deny);
    [Fact]
    public void 스팬_볼륨은_하나만_겹쳐도_막는다() => Assert.Equal(Deny.SameDisk, Guard(p => new Place(PlaceKind.Physical, [1, 3], p, "NTFS"), FakeDevices.Usb(3)).Check(@"D:\x").Deny);
    [Fact]
    public void 다시_꽂아_번호가_바뀌어도_같은_장치를_막는다()
    {
        var devices = new FakeDevices(FakeDevices.Usb(3), Pc);
        int where = 0;
        var g = new WriteGuard(new FakeLocator(_ => FakeLocator.On(where)), devices, SourceRef.Device(devices.Disks[0], null));
        Assert.True(g.Check(@"D:\x").Ok);
        devices.Disks.RemoveAt(1);
        devices.Disks[0] = FakeDevices.Usb(0, layout: "다시 나눈 파티션"); // 0번으로 다시 잡혔고 파티션 표도 바뀌었다
        Assert.Equal(Deny.SameDisk, g.Check(@"D:\x").Deny);
        devices.Disks[0] = FakeDevices.Usb(0, serial: "S2"); // 다른 장치
        Assert.True(g.Check(@"D:\x").Ok);
    }

    [Fact]
    public void 큰_파일을_못_담는_파일시스템과_모자란_공간을_알린다()
    {
        using var t = new Temp();
        var g = Guard(p => FakeLocator.On(0, p, "FAT32"), FakeDevices.Usb(3), Pc);
        Assert.Equal(Deny.NoLargeFiles, g.Check(t.Path, needLargeFiles: true).Deny);
        Assert.Equal(Deny.NoSpace, g.Check(t.Path, needBytes: long.MaxValue / 2).Deny);
        Assert.True(g.Check(t.Path, needBytes: 1, tryWrite: true).Ok);
        Assert.Empty(Directory.GetFileSystemEntries(t.Path));
    }

    static readonly FakeDevices Usb = new(FakeDevices.Usb(9), Pc);
    static WriteGuard Real() => new(new FakeLocator(p => FakeLocator.On(0, p)), Usb, SourceRef.Device(Usb.Disks[0], null));
    [Fact]
    public void 막힌_곳에는_폴더도_만들지_않는다()
    {
        using var t = new Temp();
        var g = new WriteGuard(new FakeLocator(p => FakeLocator.On(9, p)), Usb, SourceRef.Device(Usb.Disks[0], null));
        Assert.Throws<GuardException>(() => new SafeRoot(g, t["결과"]));
        Assert.False(Directory.Exists(t["결과"]));
    }

    [Fact]
    public void 저장_폴더_안의_정션을_따라가지_않는다()
    {
        using var t = new Temp();
        Directory.CreateDirectory(t["밖"]);
        using var root = new SafeRoot(Real(), t["결과"]);
        Temp.Junction(t[@"결과\DCIM"], t["밖"]);
        Assert.Throws<IOException>(() => root.Create(@"DCIM\a.jpg"));
        Assert.Empty(Directory.GetFileSystemEntries(t["밖"]));
        Directory.Delete(t[@"결과\DCIM"]);
    }

    [Fact]
    public void 판정한_뒤에는_폴더를_바꿔치기할_수_없다()
    {
        using var t = new Temp();
        using var root = new SafeRoot(Real(), t["결과"]);
        using (root.Create(@"DCIM\100\a.jpg"))
        {
        }

        Assert.ThrowsAny<Exception>(() => Directory.Move(t["결과"], t["옮김"]));
        Assert.ThrowsAny<Exception>(() => Directory.Move(t[@"결과\DCIM"], t["옮김"]));
    }

    [Fact]
    public void 쓰는_도중_위치가_원본으로_바뀌면_멈춘다()
    {
        using var t = new Temp();
        int disk = 0;
        var g = new WriteGuard(new FakeLocator(p => FakeLocator.On(disk, p)), Usb, SourceRef.Device(Usb.Disks[0], null));
        using var root = new SafeRoot(g, t["결과"]);
        using (root.Create("a.txt"))
        {
        }

        disk = 9;
        Assert.Throws<GuardException>(() => root.Create("b.txt"));
        Assert.False(File.Exists(t[@"결과\b.txt"]));
    }

    [Theory]
    [InlineData(@"..\밖.txt"), InlineData(@"a\..\..\밖.txt"), InlineData("a:스트림"), InlineData(@"C:\밖.txt")]
    public void 폴더를_벗어나는_상대_경로를_거절한다(string rel)
    {
        using var t = new Temp();
        using var root = new SafeRoot(Real(), t["결과"]);
        Assert.ThrowsAny<IOException>(() => root.Create(rel));
    }

    [Fact]
    public void 같은_이름은_덮어쓰지_않고_번호를_붙인다()
    {
        using var t = new Temp();
        using var root = new SafeRoot(Real(), t["결과"]);
        var names = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            var (s, r) = root.CreateUnique(@"사진\고양이.jpg");
            s.Dispose();
            names.Add(r);
        }

        Assert.Equal([@"사진\고양이.jpg", @"사진\고양이 (2).jpg", @"사진\고양이 (3).jpg"], names);
    }
}
