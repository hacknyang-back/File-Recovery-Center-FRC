using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Store;
using System.Windows.Controls;
using System.Windows.Media;

namespace HackNyang.Frc.Tests;

[Collection("ui")]
public class TripTests
{
    [EngineFact]
    public Task Travel_at_1366x768() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t, w: 1366, h: 768);
        async Task Capture(string name)
        {
            if (Environment.GetEnvironmentVariable("FRC_SHOTS") is { } shots)
                await Ui0.Shot(s, Path.Combine(shots, name + ".png"));
        }
        await Capture("first");
        await Ui0.Click(s, "StopAdvice");
        await Ui0.Until(() => s.DialogOpen, "중단 안내");
        s.CloseDialog();
        await Ui0.Click(s, "PracticeFirst");
        await Ui0.Click(s, "TripPractice");
        await Ui0.Click(s, "Dialog0");
        await Ui0.Until(() => s.Current is ResultPage { Rows.Count: 6 }, "여행 사진과 PDF");
        var job = s.Host.Job!;
        var ids = job.Store.Ids(new Filter { DeletedOnly = true });
        await job.CheckFullyAsync(ids, null, default);
        var all = job.Store.Many(ids);
        Assert.Equal(5, all.Count(c => c.Kind == FileKind.Photo));
        var pair = all.Where(c => c.Name == "여행.jpg").ToArray();
        Assert.Equal(2, pair.Length);
        Assert.Single(job.View.WithSameName(pair[0]));
        Assert.NotEqual(pair[0].Sha256, pair[1].Sha256);
        var raw = all.Single(c => c.Extension == ".dng");
        var p = await job.Thumbs.GetAsync(raw, 320, 0, 1, default);
        Assert.NotNull(p);
        Assert.True(p.Embedded);
        Assert.True(p.Width <= 256);
        var pdf = all.Single(c => c.Extension == ".pdf");
        if (Media.PageRenderer.Available)
            Assert.NotNull(await job.Thumbs.GetAsync(pdf, 400, 0, 1, default));
        await Ui0.Click(s, "Answers");
        await Ui0.Until(() => s.DialogOpen, "정답");
        Assert.Contains("이전 판", Ui0.Words(s));
        await Ui0.Click(s, "Dialog0");
        var resultPage = (ResultPage)s.Current;
        resultPage.Table.SelectedIndex = 0;
        await Ui0.Until(() => Ui0.All<Image>(s).Any(i => i.IsVisible && i.Source is System.Windows.Media.Imaging.BitmapSource { PixelWidth: > 100 }), "사진 미리보기");
        await Capture("trip");
        var comparison = new LookPage(s, resultPage, pair[0], pair[1]);
        s.Go(comparison);
        await Ui0.Until(() => Ui0.All<Image>(s).Count(i => i.IsVisible && i.Source is System.Windows.Media.Imaging.BitmapSource { PixelWidth: > 100 }) >= 2, "같은 이름 두 장");
        await Capture("pair");
        s.Go(resultPage);
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0, 2.5 })
        {
            // Layout simulation only. No change to desktop DPI, input or other windows.
            s.Current.LayoutTransform = new ScaleTransform(scale, scale);
            s.UpdateLayout();
            await Ui0.Idle();
            Assert.True(s.Current.IsVisible);
        }
        s.Current.LayoutTransform = Transform.Identity;
        await Ui0.Click(s, "SelectAll");
        await Ui0.Until(() => job.View.SelectedIds().Length > 0, "선택");
        await Ui0.Click(s, "Recover");
        await Ui0.Until(() => Ui0.Find(s, "StartSave") is not null, "저장");
        var save = (SavePage)s.Current;
        save.Pick(job.Ws.Path);
        Assert.False(Ui0.Find(s, "StartSave")!.IsEnabled);
        save.Pick(t["out"]);
        await Ui0.Click(s, "StartSave");
        await Ui0.Until(() => Ui0.Find(s, "RecheckCopies") is not null, "사본 재확인");
        await Ui0.Click(s, "RecheckCopies");
        await Ui0.Until(() => s.DialogOpen, "검증 결과");
        Assert.Contains("저장 기록과 같습니다", Ui0.Words(s));
        s.CloseDialog();
        await Ui0.Click(s, "ShareCounts");
        var text = File.ReadAllText(t[@"out\공유용 요약.txt"]);
        Assert.DoesNotContain(t.Path, text);
        Assert.DoesNotContain("여행", text);
        s.CloseDialog();
    });
}
