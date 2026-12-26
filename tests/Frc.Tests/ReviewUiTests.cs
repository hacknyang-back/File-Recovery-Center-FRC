using System.Windows.Controls;
using HackNyang.Frc.App;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;
/// <summary>2026-12-25 독립 검토에서 나온 화면 쪽 문제를 되살리는 시험. 고치기 전에는 모두 실패했다.</summary>
[Collection("ui")]
public class ReviewUiTests
{
    sealed class On<T>(Action<T> a) : IProgress<T>
    {
        public void Report(T v) => a(v);
    }

    static async Task<RecoveryJob> Practised(Shell s, Temp t, bool search = true)
    {
        string img = t["p.img"];
        if (!File.Exists(img))
            await Task.Run(() => Practice.Create(img, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]));
        s.Host.ImagePath = img;
        string folder = JobShelf.NewFolder(t["works"], "시험", DateTime.Now);
        var job = await Task.Run(() => RecoveryJob.Create(Lab.Engines, s.Host.Locator, s.Host.Devices, folder, JobPlan.ForImage(img, Situation.Deleted, Enum.GetValues<FileKind>())));
        s.Host.Attach(job);
        if (search)
        {
            await job.QuickAsync();
            job.Store.Select(new Filter { DeletedOnly = true }, true, true);
        }

        return job;
    }

    [EngineFact]
    public Task 저장하는_중에_나가려_하면_먼저_묻는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        var job = await Practised(s, t);
        var saving = job.SaveAsync(t["out"], job.Store.Ids(new Filter { DeletedOnly = true }), new SaveOptions(), new On<SaveProgress>(_ => Thread.Sleep(200)), default);
        var home = s.Home();
        await Ui0.Until(() => s.DialogOpen, "묻는 창", 5);
        Assert.Contains("저장하는 중입니다", Ui0.Words(s));
        await Ui0.Click(s, "Dialog1");
        await home;
        Assert.Same(job, s.Host.Job);
        Assert.Equal(SaveEnd.Completed, (await saving).End);
    });
    [EngineFact]
    public Task 파일은_저장하고_보고서만_실패하면_나눠서_말하고_다시_만들어도_사본이_없다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        bool broken = true;
        // 목록(.csv)만 쓸 수 없게 한다. 보고서(.html)를 먼저 쓰므로 반쪽만 남는 경우다.
        var s = Ui0.Open(t, unwritable: p => broken && p.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));
        await Practised(s, t);
        var save = new SavePage(s, new ResultPage(s));
        s.Go(save);
        await Ui0.Until(() => Ui0.Find(s, "StartSave") is not null, "저장 화면");
        save.Pick(t["out"]);
        save.Start();
        await Ui0.Until(() => s.DialogOpen || Ui0.Words(s).Contains("저장을 마쳤습니다"), "저장 끝", 30);
        Assert.False(s.DialogOpen, Ui0.Words(s)); // "저장하지 못했습니다" 창이 아니어야 한다
        Assert.Contains("파일은 저장했습니다", Ui0.Words(s));
        Assert.Contains("작업 보고서만 만들지 못했습니다", Ui0.Words(s));
        string[] Saved() => [.. Directory.GetFiles(t["out"], "*", SearchOption.AllDirectories).Order()];
        var files = Saved();
        Assert.NotEmpty(files);
        Assert.DoesNotContain(files, f => Path.GetFileName(f).StartsWith("복구 ", StringComparison.Ordinal)); // 반쪽 보고서가 남지 않는다
        // 정리 방법을 바꿔 두고, 저장한 폴더가 사라진 채로 다시 만들기를 누른다(장치를 뺀 경우).
        bool Keep(RadioButton r) => System.Windows.Automation.AutomationProperties.GetName(r) == "나중에 다시 열 수 있게 보관";
        Ui0.All<RadioButton>(s).Single(Keep).IsChecked = true;
        Directory.Move(t["out"], t["뺀 장치"]);
        await Ui0.Click(s, "RetryReport");
        await Ui0.Until(() => Ui0.Words(s).Contains("저장한 폴더를 찾을 수 없습니다"), "폴더 없음 안내", 30);
        Assert.NotNull(Ui0.Find(s, "RetryReport")); // 다시 할 수 있어야 한다
        Directory.Move(t["뺀 장치"], t["out"]);
        broken = false;
        await Ui0.Click(s, "RetryReport");
        await Ui0.Until(() => Ui0.Find(s, "OpenReport") is not null, "다시 만든 보고서", 30);
        var after = Saved();
        Assert.Equal(files.Length + 2, after.Length);
        Assert.Subset(after.ToHashSet(), files.ToHashSet());
        Assert.DoesNotContain(after, f => f.Contains("(2)"));
        Assert.DoesNotContain("만들지 못했습니다", Ui0.Words(s));
        Assert.True(Ui0.All<RadioButton>(s).Single(Keep).IsChecked); // 고른 것이 그대로다
    });
    [EngineFact]
    public Task 일부만_저장하고_보고서가_실패하면_다_저장했다고_하지_않는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        string folder = t["out"];
        // 파일 하나가 제자리에 놓인 뒤부터는 쓸 수 없는 곳으로 판정한다.
        bool OneSaved() => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Any(f => !Path.GetFileName(f).StartsWith('~'));
        var s = Ui0.Open(t, unwritable: p => OneSaved());
        await Practised(s, t);
        var save = new SavePage(s, new ResultPage(s));
        s.Go(save);
        await Ui0.Until(() => Ui0.Find(s, "StartSave") is not null, "저장 화면");
        save.Pick(folder);
        save.Start();
        await Ui0.Until(() => Ui0.Words(s).Contains("작업 보고서"), "저장 끝", 30);
        Assert.Contains("파일 1개는 저장했지만 작업 보고서를 만들지 못했습니다", Ui0.Words(s));
        Assert.DoesNotContain("작업 보고서만", Ui0.Words(s));
    });
    [EngineFact]
    public Task 다른_화면에_있을_때_저장이_끝나면_알려_준다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        await Practised(s, t);
        var back = new ResultPage(s);
        var save = new SavePage(s, back);
        s.Go(save);
        await Ui0.Until(() => Ui0.Find(s, "StartSave") is not null, "저장 화면");
        save.Pick(t["out"]);
        save.Start();
        s.Go(new HelpPage(s));
        await Ui0.Until(() => s.DialogOpen, "알림", 20);
        Assert.Contains("저장을 마쳤습니다", Ui0.Words(s));
        s.CloseDialog();
    });
    [EngineFact]
    public Task 멈춘_빠른_검색은_끝났다고_표시하지_않고_다시_할_수_있다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        var job = await Practised(s, t, false);
        var q = job.QuickAsync();
        job.StopSearch();
        await q;
        s.Go(new SearchPage(s));
        await Ui0.Until(() => Ui0.Words(s).Contains("멈췄습니다"), "멈춘 상태");
        Assert.DoesNotContain("✓ ", Ui0.Words(s));
        Assert.Equal(JobPhase.Idle, job.Phase); // 저절로 다시 시작하지 않는다
        await Ui0.Click(s, "AgainQuick");
        await Ui0.Until(() => s.Current is ResultPage { Rows.Count: 5 }, "결과");
    });
    [EngineFact]
    public Task 떠난_복사_화면이_새_작업을_건드리지_않는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t, [Fakes.Card()]);
        await UiTests.Copying(s, t, 100);
        await Ui0.Until(() => s.Host.Job?.CopyProgress is { Done: > 0 }, "복사 시작");
        await s.ReleaseJob();
        var job = await Practised(s, t, false);
        s.Go(new HelpPage(s));
        await Task.Delay(1500);
        Assert.False(s.DialogOpen, Ui0.Words(s));
        Assert.Same(job, s.Host.Job);
        Assert.IsType<HelpPage>(s.Current);
    });
    [EngineFact]
    public Task 연습_이미지를_만들기_전에_어디에_얼마나_쓰는지_알린다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        await Ui0.Click(s, "Learn");
        await Ui0.Click(s, "Lesson_practice");
        await Ui0.Click(s, "StartPractice");
        await Ui0.Until(() => s.DialogOpen, "묻는 창", 5);
        Assert.Contains("MB", Ui0.Words(s));
        Assert.Contains(t["works"], Ui0.Words(s));
        await Ui0.Click(s, "Dialog1");
        Assert.Null(s.Host.Job);
        Assert.False(Directory.Exists(t["works"]) && Directory.EnumerateFileSystemEntries(t["works"]).Any());
    });
    [Fact]
    public Task 복구냥의_작업인지_모르는_폴더는_지우는_단추를_막는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        Directory.CreateDirectory(t[@"works\남의 것"]);
        File.WriteAllText(t[@"works\남의 것\job.db"], "x");
        s.Go(new ShelfPage(s));
        await Ui0.Until(() => Ui0.All<Button>(s).Any(b => b.Content as string == "삭제"), "목록");
        Assert.All(Ui0.All<Button>(s).Where(b => b.Content as string == "삭제"), b => Assert.False(b.IsEnabled));
        Assert.Contains("직접 지워", Ui0.Words(s));
    });
}
