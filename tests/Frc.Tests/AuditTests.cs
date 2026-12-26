using System.Diagnostics;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;
/// <summary>2026-12-27 점검(v0.1.4)에서 고친 문제를 되살리는 시험. 고치기 전에는 모두 실패했다. 이야기는 docs/SECURITY.md에 있다.</summary>
public class AuditTests
{
    /// <summary>작업 기록에 적는 일을 다른 연결의 방아쇠로 막는다. 작업 폴더의 디스크가 가득 찬 것과 같은 자리에서 실패한다.</summary>
    internal static void Refuse(string jobFolder, params string[] triggers)
    {
        using var db = new Sqlite(Path.Combine(jobFolder, "job.db"));
        foreach (string t in triggers)
            db.Run(t);
    }

    const string NoSaved = "CREATE TRIGGER no_saved BEFORE UPDATE OF saved ON candidate BEGIN SELECT RAISE(FAIL, '막힘'); END";
    const string NoEvent = "CREATE TRIGGER no_event BEFORE INSERT ON event WHEN NEW.kind='save' BEGIN SELECT RAISE(FAIL, '막힘'); END";
    const string NoDone = "CREATE TRIGGER no_done BEFORE UPDATE ON job WHEN NEW.key='saved_all' AND NEW.value='1' BEGIN SELECT RAISE(FAIL, '막힘'); END";

    static (Workspace Ws, SourceReader Src, long[] Ids) Staged(Temp t, params string[] names)
    {
        File.WriteAllBytes(t["s.img"], new byte[4096]);
        var ws = Lab.Workspace(t["s.img"], t["w"]);
        Directory.CreateDirectory(Path.Combine(ws.Path, "stage", "0"));
        var list = new List<(Candidate C, IReadOnlyList<Extent>)>();
        foreach (var (i, n) in names.Index())
        {
            File.WriteAllBytes(Path.Combine(ws.Path, "stage", "0", i + ".dat"), Samples.Bytes(1000 + i, i));
            list.Add((new Candidate { Engine = Engine.PhotoRec, Name = n, NameState = NameState.Guessed, Deleted = true, Size = 1000 + i, Stage = $@"stage\0\{i}.dat", Marks = SafeNames.IsRisky(n) ? Mark.Risky : 0 }, []));
        }

        ws.Store.Add(list);
        return (ws, SourceReader.OpenImage(t["s.img"]), [.. list.Select(x => x.C.Id)]);
    }

    [Fact]
    public async Task 실행_파일에_표시를_붙이지_못하면_세어서_보고서에_적는다()
    {
        using var t = new Temp();
        var (ws, src, ids) = Staged(t, "하나.exe", "둘.exe", "셋.txt");
        using (ws)
        using (src)
        {
            // FAT32와 exFAT에서는 표시를 적을 자리가 없어 실패한다.
            var saver = new Saver(new Extractor(null!, src, ws), ws)
            {
                Mark = _ => false
            };
            var r = await saver.SaveAsync(t["out"], ids, new SaveOptions(), null, default);
            Assert.Equal((2, 2, 3), (r.Risky, r.Unmarked, r.Items.Count(i => i.Relative is not null)));
            string html = JobReport.Html(JobPlan.ForImage(t["s.img"], Situation.Deleted, Enum.GetValues<FileKind>()), ws.Store, r, DateTime.Now, false);
            Assert.Contains("표시를 붙이지 못했습니다", html);
            // 붙일 수 있는 곳에서는 그런 말을 하지 않는다.
            r = await new Saver(new Extractor(null!, src, ws), ws).SaveAsync(t["out2"], ids, new SaveOptions(), null, default);
            Assert.Equal((2, 0), (r.Risky, r.Unmarked));
            Assert.DoesNotContain("표시를 붙이지 못했습니다", JobReport.Html(JobPlan.ForImage(t["s.img"], Situation.Deleted, Enum.GetValues<FileKind>()), ws.Store, r, DateTime.Now, false));
        }
    }

    [Fact]
    public async Task 파일을_저장한_뒤_작업_기록만_실패하면_저장했다고_말한다()
    {
        using var t = new Temp();
        var (ws, src, ids) = Staged(t, "하나.txt", "둘.txt");
        using (ws)
        using (src)
        {
            Refuse(ws.Path, NoSaved, NoEvent);
            var r = await new Saver(new Extractor(null!, src, ws), ws).SaveAsync(t["out"], ids, new SaveOptions(), null, default);
            Assert.Equal(SaveEnd.Completed, r.End);
            Assert.Equal((2, 0), (r.Items.Count(i => i.Relative is not null), r.Failed));
            Assert.All(r.Items, i => Assert.True(File.Exists(Path.Combine(r.Folder, i.Relative!))));
            Assert.Contains("작업 기록", r.Message); // 목록에 "저장함"이 빠지는 까닭을 말한다
        }
    }

    [EngineFact]
    public async Task 다_저장했다는_표시만_실패해도_저장_결과를_돌려준다()
    {
        using var t = new Temp();
        Practice.Create(t["p.img"], [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]);
        await using var j = RecoveryJob.Create(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"], JobPlan.ForImage(t["p.img"], Situation.Deleted, Enum.GetValues<FileKind>()));
        await j.QuickAsync();
        Refuse(j.Ws.Path, NoDone);
        var r = await j.SaveAsync(t["out"], j.Store.Ids(new Filter { DeletedOnly = true }), new SaveOptions(), null, default);
        Assert.Equal(SaveEnd.Completed, r.End);
        Assert.NotEmpty(Directory.GetFiles(t["out"], "*", SearchOption.AllDirectories));
        Assert.Contains("작업 기록", r.Message);
        Assert.False(j.SuggestDelete); // 다 저장했는지 적지 못했으면 지우기를 권하지 않는다
    }

    /// <summary>
    /// 읽기 도구는 관리자 권한으로 돈다. 인자 없이 켜면 장치를 보기 전에 2를 돌려주고 끝나므로 디스크를 건드리지 않는다.
    /// </summary>
    [Fact]
    public async Task 관리자_권한_읽기_도구는_환경_변수로_심은_코드를_싣지_않는다()
    {
        using var t = new Temp();
        async Task<int> Run(string dll)
        {
            var i = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList =
                {
                    Path.Combine(AppContext.BaseDirectory, dll)
                }
            };
            i.Environment["DOTNET_STARTUP_HOOKS"] = Path.Combine(AppContext.BaseDirectory, "fake-engine.dll");
            i.Environment["FRC_TEST_HOOK"] = t[dll];
            using var p = Process.Start(i)!;
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            return p.ExitCode;
        }

        Assert.Equal(2, await Run("fake-engine.dll"));
        Assert.True(File.Exists(t["fake-engine.dll"])); // 막지 않은 프로그램에는 실린다. 시험이 진짜 훅을 쓰고 있다는 뜻이다
        Assert.Equal(2, await Run("frc-reader.dll"));
        Assert.False(File.Exists(t["frc-reader.dll"]));
    }
}

[Collection("ui")]
public class AuditUiTests
{
    static async Task<(SavePage Page, RecoveryJob Job)> Page(App.Shell s, Temp t)
    {
        string img = t["p.img"];
        await Task.Run(() => Practice.Create(img, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]));
        s.Host.ImagePath = img;
        string folder = JobShelf.NewFolder(t["works"], "시험", DateTime.Now);
        var job = await Task.Run(() => RecoveryJob.Create(Lab.Engines, s.Host.Locator, s.Host.Devices, folder, JobPlan.ForImage(img, Situation.Deleted, Enum.GetValues<FileKind>())));
        s.Host.Attach(job);
        await job.QuickAsync();
        job.Store.Select(new Filter { DeletedOnly = true }, true, true);
        var save = new SavePage(s, new ResultPage(s));
        s.Go(save);
        await Ui0.Until(() => Ui0.Find(s, "StartSave") is not null, "저장 화면");
        return (save, job);
    }

    [EngineFact]
    public Task 저장이_오류로_끝나면_고르는_화면으로_돌아가_다시_저장할_수_있다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        bool broken = false;
        string to = t["out"];
        var s = Ui0.Open(t, unwritable: p => broken && p.StartsWith(to, StringComparison.OrdinalIgnoreCase));
        var (save, _) = await Page(s, t);
        save.Pick(to);
        broken = true; // 고른 뒤 저장을 누르기 전에 쓸 수 없는 곳이 되었다
        var wrong = await Ui0.Unhandled(async () =>
        {
            save.Start();
            await Ui0.Until(() => s.DialogOpen, "저장 실패 알림", 30);
            await Ui0.Idle();
        });
        Assert.Contains("저장하지 못했습니다", Ui0.Words(s));
        Assert.Empty(wrong);
        Assert.DoesNotContain("저장하는 중", Ui0.Words(s));
        s.CloseDialog();
        broken = false;
        save.Pick(to);
        await Ui0.Click(s, "StartSave");
        await Ui0.Until(() => Ui0.Words(s).Contains("저장을 마쳤습니다"), "다시 저장", 30);
    });
    [EngineFact]
    public Task 표시를_붙이지_못한_실행_파일이_있으면_화면에_알린다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        var (save, _) = await Page(s, t);
        SavedItem Exe(bool unmarked) => new(1, "a.exe", "", 1, Shown.Unknown, null, "a.exe", new string('0', 64), false, true, null, null, unmarked);
        save.Done(new SaveResult(SaveEnd.Completed, t["out"], [Exe(false)], TimeSpan.Zero, null), null, null);
        await Ui0.Idle();
        Assert.Contains("실행 파일이 1개", Ui0.Words(s));
        Assert.DoesNotContain("표시를 붙이지 못했습니다", Ui0.Words(s));
        save.Done(new SaveResult(SaveEnd.Completed, t["out"], [Exe(true)], TimeSpan.Zero, null), null, null);
        await Ui0.Idle();
        Assert.Contains("표시를 붙이지 못했습니다", Ui0.Words(s));
    });
    [EngineFact]
    public Task 결과를_보여_줄_때_작업_기록을_읽지_못해도_저장_결과가_나온다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        var (save, job) = await Page(s, t);
        AuditTests.Refuse(job.Ws.Path, "ALTER TABLE job RENAME TO gone"); // 작업 폴더의 디스크가 빠진 것처럼 읽기가 실패한다
        save.Done(new SaveResult(SaveEnd.Completed, t["out"], [], TimeSpan.Zero, null), null, null);
        await Ui0.Idle();
        Assert.Contains("저장을 마쳤습니다", Ui0.Words(s));
        AuditTests.Refuse(job.Ws.Path, "ALTER TABLE gone RENAME TO job");
    });
}
