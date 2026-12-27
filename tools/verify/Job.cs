// 지난 버전이 만든 작업을 새 버전이 그대로 여는지 본다. 같은 글을 지난 버전의 Frc.Core로 한 번(make), 새 버전으로 한 번(open) 빌드해 돌린다.
// tools/verify-setup.ps1이 GitHub의 일회용 Windows에서만 부른다.
using System.Security.Cryptography;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

if (args[0] == "reader") // 관리자 권한 읽기 도구를 진짜로 띄워, 붙여 둔 가상 디스크를 관으로 끝까지 받아 본다
{
    var disks = new DeviceCatalog().List();
    foreach (var x in disks)
        Console.WriteLine($"  디스크 {x.Number} {x.Bus} {x.Size >> 20}MB 시스템 {x.IsSystem} 알 수 없음 {x.Undeterminable} [{string.Join(' ', x.Volumes.Select(v => v.Letter))}]");
    // 제품은 가상 디스크와 시스템 디스크를 거절한다. 그 보호를 끄지 않고, 거절하지 않는 디스크로만 확인한다.
    if (disks.FirstOrDefault(x => x.Volumes.Any(v => v.Letter == @"R:\")) is { } fake && (fake.IsSystem || fake.Undeterminable))
        try
        {
            using var w = await ElevatedReader.StartAsync(args[1], fake, null, 1 << 20, default);
            Console.WriteLine("틀림  가상 디스크를 거절하지 않음");
            Environment.ExitCode = 1;
        }
        catch (IOException e)
        {
            Console.WriteLine("맞음  가상 디스크는 거절함: " + e.Message);
        }

    var d = disks.FirstOrDefault(x => !x.IsSystem && !x.Undeterminable);
    if (d is null)
    {
        Console.WriteLine("NOT RUN  읽어도 되는 다른 디스크가 이 기계에 없어 관으로 받아 보지 못함");
        return Environment.ExitCode != 0 ? Environment.ExitCode : 3;
    }

    var vol = d.Volumes.FirstOrDefault(v => v.Letter is { Length: > 0 } && v.Disks.Count == 1);
    foreach (bool whole in vol is null ? new[] { true } : [false, true])
    {
        long length = Math.Min(64L << 20, d.Size / 4 / (1 << 20) * (1 << 20)); // 쓰이고 있는 디스크일 수 있어 앞부분만 본다
        async Task<(long, string)> All(IBlockWalk w)
        {
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var b = new byte[1 << 20];
            var bad = new List<Extent>();
            long n = 0;
            for (int k; n < length && (k = await Task.Run(() => w.Next(b, bad))) > 0; n += k)
                h.AppendData(b, 0, k);
            return bad.Count == 0 ? (n, Convert.ToHexStringLower(h.GetHashAndReset())) : (-1, "읽기 오류");
        }

        async Task<(long, string)> Direct()
        {
            using var s = whole ? SourceReader.OpenDisk(d.Number, length, d.SectorSize) : SourceReader.OpenVolume(vol!.Letter![0], length, d.SectorSize);
            return await All(new BlockWalk(s));
        }

        (long, string) piped = default, direct = default;
        bool same = false;
        for (int turn = 0; turn < 5 && !same; turn++) // 그사이 다른 프로그램이 디스크에 썼을 수 있어 몇 번 본다
        {
            using (var w = await ElevatedReader.StartAsync(args[1], d, whole ? null : vol, length, default))
                piped = await All(w);
            direct = await Direct();
            same = piped == direct && piped.Item1 == length;
        }

        Console.WriteLine($"{(same ? "맞음" : "틀림")}  읽기 도구가 {(whole ? "디스크" : "드라이브")}의 앞 {length}바이트를 똑같이 보냄 ({piped.Item1}, {piped.Item2[..12]})");
        if (!same)
            Environment.ExitCode = 1;
    }

    return Environment.ExitCode;
}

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
