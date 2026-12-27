using HackNyang.Frc.App;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Check;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;
/// <summary>
/// 2026-12-25 진짜 USB를 읽는 도중에 USB가 Windows에서 사라졌다. The Sleuth Kit은 읽기 오류를 글로만 남기고 "정상"으로 끝났다.
/// 연습 이미지를 장치인 척 열고, 정한 때에 사라지게 해서 되풀이한다.
/// </summary>
[Collection("ui")]
public class DeviceLostTests
{
    /// <summary>뺐다 꽂을 수 있는 가짜 USB.</summary>
    sealed class Plug : IDeviceCatalog
    {
        public readonly string Image;
        public bool Gone;
        public string Letter = "Q:\\";
        readonly long _size;
        public Plug(Temp t)
        {
            Image = t["usb.img"];
            Practice.Create(Image, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]);
            _size = new FileInfo(Image).Length;
        }

        public DiskInfo Usb => Fakes.Card() with
        {
            Volumes = [new VolumeInfo(@"\\?\Volume{Q}", Letter, null, "FAT32", _size, 0, false, [3])]
        };
        public IReadOnlyList<DiskInfo> List() => Gone ? [Fakes.System()] : [Fakes.System(), Usb];
        public SourceReader OpenVolume(char letter, long length, int sector)
        {
            Assert.Equal(Letter[0], letter);
            bool dead = false; // 한 번 끊긴 핸들은 다시 꽂아도 살아나지 않는다
            return SourceReader.Pretend(Image, () => dead |= Gone);
        }

        public JobPlan Plan => JobPlan.ForDevice(Usb, Usb.Volumes[0], Situation.Deleted, Method.Direct, [FileKind.Photo]);
        public RecoveryJob Start(Temp t) => RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), this, t["work"], Plan);
    }

    static async Task Checked(RecoveryJob j)
    {
        for (int i = 0; i < 600 && j.Store.Unchecked(null, long.MaxValue, Checker.Automatic).Length > 0; i++)
            await Task.Delay(50);
        await Task.Delay(100);
    }

    [EngineFact]
    public async Task 찾는_도중에_장치가_사라지면_빠른_검색이_끝났다고_하지_않는다()
    {
        using var t = new Temp();
        var usb = new Plug(t);
        await using var j = usb.Start(t);
        usb.Gone = true; // 엔진은 이미지 파일을 끝까지 읽지만, 우리 핸들은 죽어 있다
        var r = await j.QuickAsync();
        Assert.False(r.Done);
        Assert.False(j.QuickDone);
        Assert.Contains("연결이 끊", r.Message);
        Assert.DoesNotContain("끝났습니다", r.Message);
        Assert.Equal(0, j.View.Count()); // 어디까지 읽었는지 모르는 목록은 남기지 않는다
        Assert.False(j.HasSource);
        Assert.Contains("연결이 끊", j.SourceBlocked);
        var item = JobShelf.List([t.Path]).Single();
        Assert.Equal(JobStatus.Unplugged, item.Status);

        // 다시 꽂으면 같은 작업에서 처음부터 다시 찾는다. 드라이브 글자가 달라져도 된다.
        await Assert.ThrowsAnyAsync<IOException>(j.QuickAsync);
        usb.Gone = false;
        usb.Letter = "R:\\";
        r = await j.QuickAsync();
        Assert.True(r.Done, r.Message);
        Assert.Equal(5, r.Found);
        Assert.True(j.HasSource);
        Assert.Null(j.SourceBlocked);
    }

    [EngineFact]
    public async Task 정밀_검색_도중에_사라져도_그렇게_말한다()
    {
        using var t = new Temp();
        var usb = new Plug(t);
        await using var j = usb.Start(t);
        await j.QuickAsync();
        await Checked(j);
        usb.Gone = true;
        var r = await j.DeepAsync([FileKind.Photo]);
        Assert.Equal(CarveEnd.EngineFailed, r.End);
        Assert.Contains("연결이 끊", r.Message);
        Assert.False(j.HasSource);
        Assert.Equal(JobStatus.Unplugged, JobShelf.List([t.Path]).Single().Status); // 작업 목록에도 "장치가 멈춤"이 아니라 뽑힌 것으로 남는다
        usb.Gone = false;
        r = await j.DeepAsync([FileKind.Photo]);
        Assert.Equal(CarveEnd.Completed, r.End);
        Assert.True(j.HasSource);
    }

    [EngineFact]
    public async Task 검사하다_사라졌다고_멀쩡한_파일을_의심하지_않는다()
    {
        using var t = new Temp();
        var usb = new Plug(t);
        await using var j = usb.Start(t);
        await j.QuickAsync();
        await Checked(j);
        var c = j.Store.Many(j.Store.Ids(new Filter())).Single(c => c.Name == "바다.jpg");
        Assert.Equal(Shown.Passed, c.Shown);
        j.Store.SetCheck(c.Id, CheckState.NotChecked, "", "", null, false);
        File.Delete(j.Ws.Full(c.Stage ?? "없음"));
        c.Stage = null;
        usb.Gone = true;
        await Assert.ThrowsAnyAsync<IOException>(() => j.Checker.CheckAsync(c, true, null, default));
        Assert.Equal(CheckState.NotChecked, j.Store.Find(c.Id)!.State);
    }

    [EngineFact]
    public async Task 저장하다_사라지면_일부만_저장했다고_말한다()
    {
        using var t = new Temp();
        var usb = new Plug(t);
        await using var j = usb.Start(t);
        await j.QuickAsync();
        await Checked(j);
        var all = j.Store.Many(j.Store.Ids(new Filter { DeletedOnly = true })).ToList();
        usb.Gone = true;
        var r = await j.SaveAsync(t["out"], [.. all.Select(c => c.Id)], new SaveOptions(), null, default);
        Assert.Equal(SaveEnd.SourceLost, r.End);
        Assert.Contains("연결이 끊", r.Message);
        Assert.True(r.Failed > 0);
        Assert.Equal(r.Failed, r.Items.Count(i => i.Relative is null)); // 저장하지 못한 것은 하나도 빠짐없이 센다
        Assert.All(r.Items.Where(i => i.Relative is not null), i => Assert.Equal(i.Sha256, Lab.ShaFile(Path.Combine(r.Folder, i.Relative!))));
        Assert.Equal(all.Count, r.Items.Count);
        Assert.All(r.Items.Where(i => i.Problem is not null), i => Assert.Contains("연결이 끊", i.Problem));
        Assert.False(j.SuggestDelete);
        // 다시 꽂고 다시 연결하면 검색을 다시 하지 않아도 나머지를 저장한다
        Assert.ThrowsAny<IOException>(j.Reconnect);
        usb.Gone = false;
        j.Reconnect();
        r = await j.SaveAsync(t["out2"], [.. all.Select(c => c.Id)], new SaveOptions(), null, default);
        Assert.Equal(SaveEnd.Completed, r.End);
        Assert.Equal(0, r.Failed);
    }

    /// <summary>FRC_SHOTS에 폴더를 주었을 때만 화면 그림을 남긴다.</summary>
    static Task Snap(Shell s, string name) => Environment.GetEnvironmentVariable("FRC_SHOTS") is { } to ? Ui0.Shot(s, Path.Combine(to, name + ".png")) : Task.CompletedTask;

    [EngineFact]
    public Task 화면은_다시_꽂고_이어_하는_길을_보여_준다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var usb = new Plug(t);
        var s = new Shell(new AppHost(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), usb, new Settings { FilePath = t["settings.json"], WorkRoot = t["works"] }, t["none.exe"]))
        {
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1280,
            Height = 800
        };
        s.Show();
        s.Host.Situation = Situation.Deleted;
        s.Host.Disk = usb.Usb;
        s.Host.Volume = usb.Usb.Volumes[0];
        s.Host.Attach(await Task.Run(() => usb.Start(t)));
        usb.Gone = true;
        s.Go(new SearchPage(s));
        await Ui0.Until(() => s.DialogOpen, "알림");
        Assert.Contains("장치 연결이 끊겼습니다", Ui0.Words(s));
        Assert.Contains("다른 구멍", Ui0.Words(s));
        await Snap(s, "lost");
        await Ui0.Click(s, "Dialog0"); // 아직 꽂지 않았는데 다시 찾기를 눌렀다
        await Ui0.Until(() => s.DialogOpen, "아직 없음");
        Assert.Contains("연결돼 있지 않습니다", Ui0.Words(s));
        await Snap(s, "lost-still-missing");
        await Ui0.Click(s, "Dialog0");
        await Snap(s, "lost-search");
        usb.Gone = false;
        await Ui0.Click(s, "AgainQuick");
        await Ui0.Until(() => s.Current is ResultPage, "결과 화면");
        Assert.Equal(5, s.Host.Job!.View.CountOf(new Filter { DeletedOnly = true }));
        // 결과를 보는 사이에 빠졌을 때
        Assert.Null(Ui0.Find(s, "Reconnect"));
        usb.Gone = true;
        await Task.Run(() => s.Host.Job.Extractor.Source.StillThere());
        await Ui0.Until(() => Ui0.Find(s, "Reconnect") is not null, "다시 연결 단추", 10);
        await Snap(s, "lost-result");
        await Ui0.Click(s, "Reconnect");
        await Ui0.Until(() => s.DialogOpen, "아직 없음", 10);
        Assert.Contains("연결돼 있지 않습니다", Ui0.Words(s));
        await Ui0.Click(s, "Dialog0");
        usb.Gone = false;
        await Ui0.Click(s, "Reconnect");
        await Ui0.Until(() => Ui0.Find(s, "Reconnect") is null, "다시 연결됨", 10);
        Assert.True(s.Host.Job.HasSource);
    });
}

/// <summary>진짜 USB에서 빠른 검색은 5분 넘게 걸렸는데 화면에는 "몇 분 지남, 0개 찾음"만 나왔다.</summary>
public class QuickProgressTests
{
    [EngineFact]
    public async Task 빠른_검색도_얼마나_읽었는지_알려_준다()
    {
        using var t = new Temp();
        string img = t["a.img"];
        Practice.Create(img, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]);
        await using var j = RecoveryJob.Create(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["work"], JobPlan.ForImage(img, Situation.Deleted, [FileKind.Photo]));
        Assert.Equal(0, j.QuickRead);
        await j.QuickAsync();
        Assert.InRange(j.QuickRead, 40L << 20, 60L << 20); // FAT32는 48MB 이미지를 거의 끝까지 읽는다
    }

    [Fact]
    public void 진행을_사람이_알아보게_적는다()
    {
        long gb = 1L << 30;
        Assert.Equal(("3초 지남", 0), SearchPage.QuickLine(TimeSpan.FromSeconds(3), 0, 0, 8 * gb));
        Assert.Equal(("5초 지남, 8GB 가운데 1GB 읽음", 0.125), SearchPage.QuickLine(TimeSpan.FromSeconds(5), 0, gb, 8 * gb)); // 처음 몇 초의 빠르기는 믿지 않는다
        var (line, part) = SearchPage.QuickLine(TimeSpan.FromMinutes(2), 0, 4 * gb, 8 * gb);
        Assert.Equal(0.5, part);
        Assert.Equal("2분 0초 지남, 8GB 가운데 4GB 읽음, 남은 시간 최대 약 2분", line);
        Assert.Equal(("6분 0초 지남, 목록을 정리하는 중", 1), SearchPage.QuickLine(TimeSpan.FromMinutes(6), 0, 9 * gb, 8 * gb));
        Assert.Equal(("6분 0초 지남, 목록을 정리하는 중, 1,200개 찾음", 1), SearchPage.QuickLine(TimeSpan.FromMinutes(6), 1200, 9 * gb, 8 * gb));
    }
}
