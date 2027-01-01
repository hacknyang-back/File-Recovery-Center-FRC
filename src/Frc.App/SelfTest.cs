using System.Text;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App;
/// <summary>
/// 설치 점검: Bokgunyang.exe --self-test "폴더". 창을 보이지 않고 연습 이미지를 만들어 두 검색, 검사, 미리보기, 저장, 해시 비교까지 해 본다.
/// 진짜 디스크는 읽지 않는다. 결과는 그 폴더의 self-test.txt에 적고, 모두 맞으면 0으로 끝난다.
/// </summary>
static class SelfTest
{
    public static async Task<int> Run(AppHost host, Shell shell, string folder)
    {
        var log = new StringBuilder();
        int wrong = 0;
        void Say(bool ok, string what)
        {
            if (!ok)
                wrong++;
            log.AppendLine((ok ? "맞음  " : "틀림  ") + what);
        }

        folder = Path.GetFullPath(folder);
        using var root = new Safety.SafeRoot(new(host.Locator, host.Devices, new(null, null, [])), folder);
        if (Directory.EnumerateFileSystemEntries(folder).Any()) return 2;
        try
        {
            shell.Left = shell.Top = -32000;
            shell.WindowStartupLocation = WindowStartupLocation.Manual;
            shell.ShowActivated = shell.ShowInTaskbar = false;
            shell.Show();
            shell.UpdateLayout();
            Say(shell.Current is HomePage && shell.ActualWidth > 0, "화면이 만들어짐");
            foreach (var (name, use) in new (string, Func<string>)[]
            {
                ("The Sleuth Kit", () => host.Engines.TskLoadDb),
                ("PhotoRec", () => host.Engines.PhotoRec),
                ("FFmpeg", () => host.Engines.Ffmpeg)
            }

            )
                try
                {
                    use();
                    Say(true, name + " 파일의 해시");
                }
                catch (EngineMissingException e)
                {
                    Say(false, name + ": " + e.Message);
                }

            Say(File.Exists(host.ReaderExe), "장치 읽기 도구가 있음");
            string image = Path.Combine(folder, "self-test.img");
            var photos = Enumerable.Range(0, 4).Select(LearnPage.Photo).ToList();
            var answers = await Task.Run(() => Practice.Create(image, photos));
            File.SetAttributes(image, FileAttributes.ReadOnly);
            byte[] before = Sha(image);
            await using (var job = RecoveryJob.Create(host.Engines, host.Locator, host.Devices, JobShelf.NewFolder(folder, "점검", DateTime.Now), JobPlan.ForImage(image, Situation.Deleted, Enum.GetValues<FileKind>())))
            {
                var q = await job.QuickAsync();
                Say(q.Found == answers.Count, $"빠른 검색 {q.Found}개");
                var d = await job.DeepAsync(Enum.GetValues<FileKind>());
                Say(d.End == CarveEnd.Completed && d.Found > 0, $"정밀 검색 {d.Found}개");
                for (int i = 0; i < 1200 && job.CheckingLeft > 0; i++)
                    await Task.Delay(50);
                var n = job.View.Counts(true);
                Say(n.Passed >= 2 && n.Suspect >= 2, $"검사 통과 {n.Passed}, 손상 의심 {n.Suspect}, 확인 못 함 {n.Unknown}");
                var c = job.View.Many(job.View.Ids(new Filter { Text = "바다" })).First();
                Say(await job.Thumbs.GetAsync(c, 200, 0, 1, default) is not null, "미리보기");
                var x = await job.Extractor.CopyAsync(c, Stream.Null, null, default);
                Say(string.Equals(x.Sha256, answers.First(a => a.Name == c.Name).Sha256, StringComparison.OrdinalIgnoreCase), "꺼낸 사진이 처음 내용과 같음");
                var saved = await job.SaveAsync(Path.Combine(folder, "사본"), [c.Id], new(Resume: true), null, default);
                Say(saved.Confirmed == 1 && saved.Items.Single().Relative is { } rel &&
                    Convert.ToHexStringLower(Sha(Path.Combine(saved.Folder, rel))) == x.Sha256, "저장한 사진을 다시 열어 정답과 대조");
                int lies = job.View.Many(job.View.Ids(new Filter { DeletedOnly = true })).Count(f => f.Shown == Shown.Passed && answers.FirstOrDefault(a => a.Name == f.Name) is { } a && f.Sha256 is { } h && !h.Equals(a.Sha256, StringComparison.OrdinalIgnoreCase));
                Say(lies == 0, $"틀린 내용에 검사 통과가 붙은 수 {lies}");
            }

            Say(before.AsSpan().SequenceEqual(Sha(image)), "검색 앞뒤로 이미지가 그대로임");
        }
        catch (Exception e)
        {
            Say(false, e.GetType().Name + ": " + e.Message);
        }

        using var writer = new StreamWriter(root.Create("self-test.txt"), new UTF8Encoding(true));
        writer.Write($"복구냥 {Product.Version} 설치 점검\n{log}{(wrong == 0 ? "모두 맞음" : $"틀림 {wrong}개")}\n");
        return wrong == 0 ? 0 : 1;
    }

    static byte[] Sha(string f)
    {
        using var s = File.OpenRead(f);
        return System.Security.Cryptography.SHA256.HashData(s);
    }
}
