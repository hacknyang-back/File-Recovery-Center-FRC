// 지난 버전이 만든 작업을 새 버전이 그대로 여는지 본다. 같은 글을 지난 버전의 Frc.Core로 한 번(make), 새 버전으로 한 번(open) 빌드해 돌린다.
// tools/verify-setup.ps1이 GitHub의 일회용 Windows에서만 부른다.
using System.Security.Cryptography;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

string what = args[0], work = args[2], image = args[3], list = args[4];
using var engines = new EngineCatalog(args[1]);
var kinds = Enum.GetValues<FileKind>();
static string Sha(string f)
{
    using var s = File.OpenRead(f);
    return Convert.ToHexStringLower(SHA256.HashData(s));
}

static async Task Quiet(RecoveryJob j)
{
    await Task.Delay(1500);
    for (int i = 0; i < 1200 && j.CheckingLeft > 0; i++)
        await Task.Delay(50);
}

static string[] Lines(RecoveryJob j) => [.. j.View.Many(j.View.Ids(new Filter())).OrderBy(c => c.Id).Select(c => $"{c.Id}|{c.Engine}|{c.Folder}|{c.Name}|{c.Size}|{c.Start}|{c.State}|{c.Selected}|{c.Sha256}|{c.Reason}")];
void Must(bool ok, string say)
{
    Console.WriteLine((ok ? "맞음  " : "틀림  ") + say);
    if (!ok)
        Environment.ExitCode = 1;
}

if (what == "make")
{
    Practice.Create(image, [.. Directory.GetFiles(args[5], "*.jpg").Order().Take(4).Select(File.ReadAllBytes)]);
    await using var j = RecoveryJob.Create(engines, new DiskLocator(), new DeviceCatalog(), work, JobPlan.ForImage(image, Situation.Deleted, kinds));
    var q = await j.QuickAsync();
    var d = await j.DeepAsync(kinds);
    await Quiet(j);
    j.Store.Select([j.View.Ids(new Filter { DeletedOnly = true })[0]], true);
    File.WriteAllLines(list, Lines(j));
    Must(q.Found > 0 && d.Found > 0, $"지난 버전으로 작업을 만듦. 빠른 검색 {q.Found}, 정밀 검색 {d.Found}");
    return Environment.ExitCode;
}

string before = Sha(image);
var item = JobShelf.List([Path.GetDirectoryName(work)!]).Single(x => x.Folder.Equals(work, StringComparison.OrdinalIgnoreCase));
Must(item.Problem is null, "작업 목록에 문제없이 보임 " + item.Problem);
await using (var j = RecoveryJob.Open(engines, new DiskLocator(), new DeviceCatalog(), work))
{
    Must(j.HasSource, "원본 이미지를 다시 엶 " + j.SourceBlocked);
    await Quiet(j);
    var now = Lines(j);
    var old = File.ReadAllLines(list);
    Must(now.SequenceEqual(old), $"목록 {old.Length}줄이 상태, 고른 표시, 까닭까지 그대로임");
    foreach (string x in now.Except(old).Concat(old.Except(now)).Take(6))
        Console.WriteLine("    " + x);
    var ids = j.View.Ids(new Filter { DeletedOnly = true });
    var r = await j.SaveAsync(work + "-saved", ids, new SaveOptions(), null, default);
    Must(r.End == SaveEnd.Completed && r.Failed == 0 && r.Items.Where(i => i.Relative is not null).All(i => Sha(Path.Combine(work + "-saved", i.Relative!)) == i.Sha256), $"저장 {r.Items.Count}개, 저장한 내용의 해시가 모두 맞음");
    var d = await j.DeepAsync(kinds);
    await Quiet(j);
    Must(d.End == CarveEnd.Completed && d.Found > 0, $"새 버전으로 정밀 검색을 다시 함. {d.Found}개");
    Must(j.View.Count(Engine.Tsk) + j.View.Count(Engine.ExFatChain) == old.Count(l => l.Split('|')[1] is "Tsk" or "ExFatChain"), "이름 기록으로 찾은 목록은 그대로임");
}

Must(Sha(image) == before, "원본 이미지의 해시가 그대로임");
return Environment.ExitCode;
