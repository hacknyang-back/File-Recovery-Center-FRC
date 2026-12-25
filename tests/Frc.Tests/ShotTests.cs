using System.Windows.Controls;
using HackNyang.Frc.App;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;
/// <summary>FRC_SHOTS에 폴더를 주면 화면 그림을 만든다. 가짜 장치와 연습 이미지로만 그린다.</summary>
[Collection("ui")]
public class ShotTests
{
    sealed class ShotFactAttribute : FactAttribute
    {
        public ShotFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FRC_SHOTS") is null)
                Skip = "FRC_SHOTS가 없음";
        }
    }

    [ShotFact]
    public Task 화면_그림을_만든다() => Ui0.Run(async () =>
    {
        string to = Environment.GetEnvironmentVariable("FRC_SHOTS")!;
        foreach (bool dark in new[]
        {
            false,
            true
        }

        )
        {
            Look.Apply(System.Windows.Application.Current, dark ? ThemeChoice.Dark : ThemeChoice.Light);
            using var t = new Temp();
            var s = Ui0.Open(t, Fakes.Several, 1280, 800);
            string d = dark ? "dark" : "light";
            int n = 0;
            Task Snap(string name) => Ui0.Shot(s, Path.Combine(to, d, $"{++n:00}-{name}.png"));
            await Snap("home");
            await Ui0.Click(s, "SituationFormatted");
            await Ui0.Listed(s);
            foreach (var e in Ui0.All<Expander>(s))
                e.IsExpanded = true;
            await Task.Delay(600);
            Ui0.All<RadioButton>(s).First(r => r.IsEnabled && Ui0.Words(r).Contains("SanDisk")).IsChecked = true;
            await Snap("device");
            await Ui0.Click(s, "Next");
            await Snap("method");
            s.Host.Situation = Situation.Deleted;
            await s.Home();
            await Ui0.Click(s, "SituationDeleted");
            await Ui0.Listed(s);
            Ui0.All<RadioButton>(s).First(r => r.IsEnabled && Ui0.Words(r).Contains("T7")).IsChecked = true;
            await Ui0.Click(s, "Next");
            await Snap("ssd-dialog");
            await Ui0.Click(s, "Dialog1");
            await Ui0.Click(s, "Learn");
            await Ui0.Click(s, "Lesson_delete");
            await Snap("learn");
            await Ui0.Click(s, "Lesson_pieces");
            for (int i = 0; i < 4; i++)
                await Ui0.Click(s, "Step");
            await Snap("learn-pieces");
            await Ui0.Click(s, "Lesson_trust");
            await Snap("learn-trust");
            await Ui0.Click(s, "Lesson_practice");
            await Snap("learn-practice");
            if (Directory.Exists(Lab.Engines.Root))
            {
                await Ui0.Click(s, "StartPractice");
                await Ui0.Click(s, "Dialog0");
                await Ui0.Until(() => s.Current is ResultPage, "결과");
                var page = (ResultPage)s.Current;
                var job = s.Host.Job!;
                await Ui0.Until(() => page.Rows.Count == 5 && job.CheckingLeft == 0 && job.View.Counts(true) is { Passed: 2, Suspect: 2 }, "검사");
                await Ui0.Until(() => Ui0.Words(s).Contains("검사 통과 2"), "숫자");
                await Ui0.Click(s, "SelectAll");
                var dr = await job.DeepAsync(Enum.GetValues<FileKind>());
                if (dr.Found == 0)
                    throw new Exception(dr.End + " " + dr.Message + " " + dr.NotPublished + " " + job.Store.Count(Engine.PhotoRec));
                await Ui0.Until(() => job.CheckingLeft == 0, "검사");
                page.Reload();
                await Ui0.Until(() => page.Rows.Count > 5, "정밀 결과");
                page.Table.SelectedIndex = Array.IndexOf(page.Rows.Ids, job.View.Many(page.Rows.Ids).First(c => c.Name == "바다.jpg").Id);
                await Task.Delay(1500);
                await Snap("result-list");
                page.Table.SelectedIndex = Array.IndexOf(page.Rows.Ids, job.View.Many(page.Rows.Ids).First(c => c.Name == "산.jpg").Id);
                await Ui0.Click(s, "AsTiles");
                await Task.Delay(2000);
                await Snap("result-tiles");
                await Ui0.Click(s, "Big");
                await Task.Delay(1000);
                await Snap("look");
                await Ui0.Click(s, "Back");
                await Ui0.Click(s, "Answers");
                await Snap("answers");
                await Ui0.Click(s, "Dialog0");
                await Ui0.Click(s, "Recover");
                await Ui0.Until(() => Ui0.Find(s, "StartSave") is not null, "저장");
                ((SavePage)s.Current).Pick(t["out"]);
                await Snap("save");
                await Ui0.Click(s, "StartSave");
                await Ui0.Until(() => Ui0.Words(s).Contains("저장을 마쳤습니다"), "끝");
                await Snap("done");
                await Ui0.Click(s, "Shelf");
                await Ui0.Until(() => Ui0.Words(s).Contains("지금 열려"), "목록");
                await Snap("shelf");
                await s.ReleaseJob();
            }

            await UiTests.Copying(s, t, 60);
            await Ui0.Until(() => s.Host.Job?.CopyProgress is { Done: > 20 << 20 }, "복사");
            await Task.Delay(700);
            await Snap("copy");
            await Ui0.Until(() => s.DialogOpen, "복사 끝");
            await Snap("copy-done");
            await Ui0.Click(s, "Dialog0");
            await Ui0.Until(() => s.Current is ResultPage, "결과");
            await s.ReleaseJob();
            await s.Home();
            await Ui0.Click(s, "Help");
            foreach (var e in Ui0.All<Expander>(s).Take(5))
                e.IsExpanded = true;
            await Task.Delay(500);
            await Snap("help");
            await Ui0.Click(s, "Settings");
            await Snap("settings");
            await Ui0.Click(s, "About");
            await Snap("about");
            s.Close();
        }

        Look.Apply(System.Windows.Application.Current, ThemeChoice.Light);
        // 가장 작은 창(1024×700)
        using (var t = new Temp())
        {
            var s = Ui0.Open(t, Fakes.Several, 1024, 700);
            int n = 0;
            Task Snap(string name) => Ui0.Shot(s, Path.Combine(to, "small", $"{++n:00}-{name}.png"));
            await Snap("home");
            await Ui0.Click(s, "SituationFormatted");
            await Snap("device");
            Ui0.All<RadioButton>(s).First(r => r.IsEnabled && Ui0.Words(r).Contains("SanDisk")).IsChecked = true;
            await Ui0.Click(s, "Next");
            await Snap("method");
            await Ui0.Click(s, "Learn");
            await Ui0.Click(s, "Lesson_ssd");
            await Snap("learn-ssd");
            await Ui0.Click(s, "Lesson_practice");
            await Ui0.Click(s, "StartPractice");
            await Ui0.Click(s, "Dialog0");
            await Ui0.Until(() => s.Current is ResultPage { Rows.Count: 5 } && s.Host.Job!.CheckingLeft == 0, "결과");
            ((ResultPage)s.Current).Table.SelectedIndex = 0;
            await Task.Delay(1500);
            await Snap("result");
            await s.ReleaseJob();
            s.Close();
        }
    });
    sealed class IconFactAttribute : FactAttribute
    {
        public IconFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("FRC_ICON") is null)
                Skip = "FRC_ICON이 없음";
        }
    }

    /// <summary>고양이 그림에서 프로그램 아이콘(app.ico)을 만든다.</summary>
    [IconFact]
    public Task 아이콘을_만든다() => Ui0.Run(() =>
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        var png = sizes.Select(n =>
        {
            var v = new System.Windows.Media.DrawingVisual();
            using (var c = v.RenderOpen())
                c.DrawImage(Mascot.Image, new System.Windows.Rect(0, 0, n, n));
            var b = new System.Windows.Media.Imaging.RenderTargetBitmap(n, n, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            b.Render(v);
            var e = new System.Windows.Media.Imaging.PngBitmapEncoder();
            e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b));
            using var m = new MemoryStream();
            e.Save(m);
            return m.ToArray();
        }).ToArray();
        using var w = new BinaryWriter(File.Create(Environment.GetEnvironmentVariable("FRC_ICON")!));
        w.Write((short)0);
        w.Write((short)1);
        w.Write((short)sizes.Length);
        int at = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)sizes[i]);
            w.Write((byte)sizes[i]);
            w.Write((short)0);
            w.Write((short)1);
            w.Write((short)32);
            w.Write(png[i].Length);
            w.Write(at);
            at += png[i].Length;
        }

        foreach (var b in png)
            w.Write(b);
        return Task.CompletedTask;
    });
}
