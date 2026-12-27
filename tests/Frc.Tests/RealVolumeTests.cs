using System.Diagnostics;
using HackNyang.Frc.App;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

/// <summary>GitHub의 일회용 Windows에서만 도는 시험. 가상 디스크를 붙여 진짜 볼륨을 만든다. 개발 PC에서는 디스크를 건드리지 않도록 건너뛴다.</summary>
public sealed class VolumeTheoryAttribute : TheoryAttribute
{
    public VolumeTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            Skip = "GitHub의 일회용 Windows에서만 돕니다.";
        else if (Lab.EngineRoot is null)
            Skip = "engines 폴더가 없습니다.";
    }
}

/// <summary>
/// 2026-12-27 v0.1.4의 정밀 검색이 진짜 USB에서 시작하자마자 실패했다. PhotoRec(Cygwin)이 \\.\F:라는 이름을 열지 못했다.
/// 이미지 파일로 하는 시험은 이 이름을 한 번도 쓰지 않아 모두 통과했다. 그래서 여기서는 Windows가 붙인 진짜 볼륨을 제품과 같은 길로 연다.
/// </summary>
[Collection("ui")]
public class RealVolumeTests
{
    const char Letter = 'V';

    sealed class Volume(string? engineName) : IDeviceCatalog
    {
        public readonly VolumeInfo Info = new DeviceCatalog().List().SelectMany(d => d.Volumes).Single(v => v.Letter?.StartsWith(Letter) == true);
        public DiskInfo Card => Fakes.Card() with { Volumes = [Info] };
        public IReadOnlyList<DiskInfo> List() => [Fakes.System(), Card];
        public string? Used;
        public SourceReader OpenVolume(char letter, long length, int sector)
        {
            var s = SourceReader.OpenVolume(letter, length, sector);
            if (engineName != null)
                s.Named(engineName);
            Used = s.EngineName;
            return s;
        }
    }

    sealed class Shorter(string image, string seen) : IDeviceCatalog
    {
        public DiskInfo Card => Fakes.Card() with { Volumes = [new VolumeInfo(@"\\?\Volume{Q}", "Q:\\", null, "FAT32", new FileInfo(image).Length, 0, false, [3])] };
        public IReadOnlyList<DiskInfo> List() => [Fakes.System(), Card];
        public SourceReader OpenVolume(char letter, long length, int sector) => SourceReader.Pretend(image, () => false, engineName: seen);
    }

    static void Diskpart(Temp t, params string[] lines)
    {
        File.WriteAllLines(t["diskpart.txt"], lines);
        using var p = Process.Start(new ProcessStartInfo("diskpart.exe", ["/s", t["diskpart.txt"]]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        string said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, said);
    }

    [VolumeTheory]
    [InlineData(null)] // 제품이 고른 이름
    [InlineData("/dev/sddx15")] // 지은 이름이 열리지 않으면 드라이브 글자로 다시 해 본다
    [InlineData("//./V:")] // 번호가 없는 장치에서 쓰는 이름. 끝부분이 빠진다
    [InlineData(@"\\.\V:")] // v0.1.4가 쓰던 이름. 이것이 실패해야 이 시험이 결함을 알아챈다는 뜻이다
    public async Task 진짜_볼륨에서_정밀_검색을_끝까지_한다(string? name)
    {
        using var t = new Temp();
        string vhd = t["disk.vhd"];
        Diskpart(t, $"create vdisk file=\"{vhd}\" maximum=64 type=fixed", $"select vdisk file=\"{vhd}\"", "attach vdisk", "create partition primary", "format fs=fat32 quick", $"assign letter={Letter}");
        try
        {
            byte[][] files = [Samples.Jpeg(1), Samples.Png(2), Samples.Pdf(3), Samples.Docx(4)];
            for (int i = 0; i < files.Length; i++)
                using (var s = new FileStream($@"{Letter}:\파일 {i}.bin", FileMode.CreateNew))
                {
                    s.Write(files[i]);
                    s.Flush(true);
                }

            var v = new Volume(name);
            await using var j = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), v, t["work"], JobPlan.ForDevice(v.Card, v.Info, Situation.Formatted, Method.Direct, [FileKind.Photo, FileKind.Document]));
            var r = await j.DeepAsync([FileKind.Photo, FileKind.Document]);
            if (name == @"\\.\V:")
            {
                Assert.Equal(CarveEnd.EngineFailed, r.End);
                Assert.Contains("코드 1", r.Message);
                return;
            }

            Assert.True(r.End == CarveEnd.Completed, $"{v.Used}: {r.Message}");
            var found = j.Store.Many(j.Store.Ids(new Filter())).Where(c => c.Stage != null).Select(c => File.ReadAllBytes(Path.Combine(j.Ws.Path, c.Stage!))).ToList();
            Assert.All(files, f => Assert.Contains(found, g => g.AsSpan().SequenceEqual(f)));
            if (name is null)
            {
                Assert.Matches("^/dev/sd[a-z]+[0-9]+$", v.Used);
                Assert.Equal("", r.Gaps); // 끝까지 다 봤다
            }
            else
                Assert.Contains("맨 끝", r.Gaps);
        }
        finally
        {
            Diskpart(t, $"select vdisk file=\"{vhd}\"", "detach vdisk");
        }
    }

    [Theory]
    [InlineData(0, 1, "/dev/sda1")]
    [InlineData(1, 1, "/dev/sdb1")]
    [InlineData(25, 1, "/dev/sdz1")]
    [InlineData(25, 2, "/dev/sdz2")]
    [InlineData(26, 1, "/dev/sdaa1")]
    [InlineData(127, 15, "/dev/sddx15")]
    [InlineData(1, 0, "//./F:")] // 파티션이 없는 장치
    [InlineData(-1, -1, "//./F:")] // 번호를 대답하지 않는 장치
    [InlineData(128, 1, "//./F:")]
    [InlineData(1, 16, "//./F:")]
    public void 엔진에_넘길_이름(int disk, int part, string name) => Assert.Equal(name, SourceReader.CygwinName(@"\\.\F:", disk, part));

    /// <summary>
    /// 2026-12-27에 실제 USB(exFAT)에서 끝까지 되는 것을 확인한 패치와 같은 이름을 만드는지. 아래 식은 그 패치의 것이고, 제품의 식과 따로 짰다.
    /// 다른 것은 Cygwin이 모르는 범위(128번 디스크부터, 16번 파티션부터)뿐이다. 거기서 제품은 드라이브 글자로 연다.
    /// </summary>
    [Fact]
    public void 실제_USB에서_확인한_패치와_같은_이름을_만든다()
    {
        static string Patch(int disk, int part)
        {
            string letters = "";
            for (int n = disk; n >= 0; n = n / 26 - 1)
                letters = (char)('a' + n % 26) + letters;
            return $"/dev/sd{letters}{part}";
        }
        for (int disk = 0; disk <= 127; disk++)
            for (int part = 1; part <= 15; part++)
                Assert.Equal(Patch(disk, part), SourceReader.CygwinName(@"\\.\F:", disk, part));
    }

    /// <summary>엔진이 장치를 진짜보다 작게 알면, 다 봤다고 하지 않고 빠진 만큼을 말한다.</summary>
    [EngineFact]
    public async Task 엔진이_끝부분을_보지_못했으면_그렇게_말한다()
    {
        using var t = new Temp();
        var d = new byte[8 << 20];
        Samples.Jpeg(1).CopyTo(d, 1 << 20);
        File.WriteAllBytes(t["whole.img"], d);
        File.WriteAllBytes(t["short.img"], d[..(6 << 20)]);
        foreach (string seen in new[] { "short", "whole" })
        {
            var v = new Shorter(t["whole.img"], t[seen + ".img"]);
            await using var j = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), v, t["work-" + seen], JobPlan.ForDevice(v.Card, v.Card.Volumes[0], Situation.Formatted, Method.Direct, [FileKind.Photo]));
            var r = await j.DeepAsync([FileKind.Photo]);
            Assert.True(r.End == CarveEnd.Completed, r.Message);
            Assert.Equal(seen == "short", r.Message.Contains($"맨 끝 {Text.Size(2 << 20)}"));
            Assert.Equal(r.Message, j.View.Get("deep"));
            Assert.Equal(seen == "short", JobReport.Html(j.Plan, j.Store, new SaveResult(SaveEnd.Completed, t["out"], [], TimeSpan.Zero, null), DateTime.Now, false).Contains("맨 끝"));
        }
    }

    /// <summary>말을 만들어 놓고 보여 주지 않으면 없는 것과 같다. 결과 화면에 적혀 있고, 다시 열어도 그대로인지 본다.</summary>
    [EngineFact]
    public Task 보지_못한_끝부분을_결과_화면에_계속_적어_둔다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var d = new byte[8 << 20];
        Samples.Jpeg(1).CopyTo(d, 1 << 20);
        File.WriteAllBytes(t["whole.img"], d);
        File.WriteAllBytes(t["short.img"], d[..(6 << 20)]);
        var v = new Shorter(t["whole.img"], t["short.img"]);
        var s = Ui0.Open(t);
        var job = await Task.Run(() => RecoveryJob.Create(Lab.Engines, s.Host.Locator, v, t["w"], JobPlan.ForDevice(v.Card, v.Card.Volumes[0], Situation.Formatted, Method.Direct, [FileKind.Photo])));
        job.Store.Set("quick", "x");
        s.Host.Attach(job);
        s.Go(new SearchPage(s));
        s.RunDeep();
        await Ui0.Until(() => s.Current is ResultPage && Ui0.Words(s).Contains("맨 끝"), "결과 화면의 알림");
        s.Go(new HomePage(s));
        await Ui0.Idle();
        Assert.DoesNotContain("맨 끝", Ui0.Words(s));
        s.Go(new ResultPage(s)); // 다시 열었을 때
        await Ui0.Until(() => Ui0.Words(s).Contains("맨 끝"), "다시 연 결과 화면의 알림");
        // 다른 화면에 있을 때 끝나면 창으로 알린다
        s.Go(new HomePage(s));
        s.RunDeep();
        await Ui0.Until(() => s.DialogOpen, "알림 창");
        Assert.Contains("맨 끝", Ui0.Words(s));
        await Ui0.Click(s, "Dialog0");
    });

    /// <summary>엔진이 보고서에 적은 크기가 맞지 않으면, 도는 동안에도 결과를 하나도 올리지 않는다.</summary>
    [Fact]
    public void 다른_장치의_결과는_도는_동안에도_올리지_않는다()
    {
        foreach (bool fits in new[] { true, false })
        {
            using var t = new Temp();
            File.WriteAllBytes(t["d.img"], new byte[1 << 20]);
            using var j = new Holder(RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), new FakeDevices(), t["w"], JobPlan.ForImage(t["d.img"], Situation.Formatted, [FileKind.Photo])));
            string dir = j.Job.Ws.EngineDir("photorec");
            Directory.CreateDirectory(Path.Combine(dir, "recup.1"));
            File.WriteAllBytes(Path.Combine(dir, "recup.1", "f0000001.jpg"), new byte[10]);
            File.WriteAllText(Path.Combine(dir, "recup.1", "report.xml"), "<source><image_size>1048576</image_size></source><fileobject><filename>f0000001.jpg</filename><filesize>10</filesize><byte_runs><byte_run offset='0' img_offset='512' len='10'/></byte_runs></fileobject>");
            var book = new PhotoRecEngine.Book(dir, j.Job.Ws, [], [], _ => fits);
            Assert.Equal(fits ? 1 : 0, book.Publish());
            Assert.Equal(!fits, book.Wrong);
            Assert.Equal(fits ? 1 : 0, j.Job.Store.Count());
        }
    }

    sealed class Holder(RecoveryJob job) : IDisposable
    {
        public RecoveryJob Job => job;
        public void Dispose() => job.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    [Theory]
    [InlineData(CarveEnd.Completed)]
    [InlineData(CarveEnd.OutOfSpace)]
    [InlineData(CarveEnd.EngineFailed)]
    [InlineData(CarveEnd.Cancelled)]
    public void 마지막_확인이_어떻게_끝나도_앞에서_못_본_곳을_잊지_않는다(CarveEnd end)
    {
        var first = new CarveResult(CarveEnd.Completed, new EngineResult(EngineEnd.Completed, 0, TimeSpan.Zero, "", 0, 0), 1, 0, "끝났습니다.") { Gaps = "맨 끝을 못 봤습니다." };
        var r = RecoveryJob.After(first, new Carve.FollowResult(end, 0, 0, 0, true, true), null, 1);
        Assert.Equal(end, r.End);
        Assert.StartsWith("맨 끝을 못 봤습니다. 장치에서 읽지 못한 곳", r.Gaps);
        Assert.Contains("복잡해", r.Gaps);
    }

    /// <summary>엔진이 원본보다 큰 것을 봤다면 다른 장치를 연 것이다. 거기서 나온 것을 이 장치의 파일이라고 보여 주지 않는다.</summary>
    [EngineFact]
    public async Task 엔진이_다른_장치를_열었으면_그_결과를_버린다()
    {
        using var t = new Temp();
        var d = new byte[16 << 20];
        Samples.Jpeg(1).CopyTo(d, 1 << 20);
        File.WriteAllBytes(t["other.img"], d);
        File.WriteAllBytes(t["mine.img"], new byte[8 << 20]);
        var v = new Shorter(t["mine.img"], t["other.img"]);
        await using var j = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), v, t["work"], JobPlan.ForDevice(v.Card, v.Card.Volumes[0], Situation.Formatted, Method.Direct, [FileKind.Photo]));
        var r = await j.DeepAsync([FileKind.Photo]);
        Assert.Equal(CarveEnd.EngineFailed, r.End);
        Assert.Contains("다른 곳을 연", r.Message);
        Assert.Equal(0, r.Found);
        Assert.Equal(0, j.Store.Count());
        // 도중에 멈춘 것은 결과 화면과 보고서에도 적힌다
        Assert.Equal(r.Message, RecoveryJob.Unseen(j.View));
        Assert.Contains("다른 곳을 연", JobReport.Html(j.Plan, j.Store, new SaveResult(SaveEnd.Completed, t["out"], [], TimeSpan.Zero, null), DateTime.Now, false));
    }
}
