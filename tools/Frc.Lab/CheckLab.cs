using HackNyang.Frc.Check;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Lab;
/// <summary>검사기를 재는 자. 멀쩡한 파일을 틀렸다고 하는지, 망가뜨린 파일을 통과시키는지 센다.</summary>
static class CheckLab
{
    static async Task<CheckResult> One(EngineCatalog engines, Workspace ws, byte[] data, string ext)
    {
        switch (ext)
        {
            case ".jpg" or ".jpeg":
                return JpegCheck.Run(data);
            case ".png":
                return PngCheck.Run(data);
            case ".pdf":
                return PdfCheck.Run(data, default);
            case ".mp4" or ".mov" or ".m4a":
                var (fail, l) = Mp4Check.Structure(new MemoryStream(data), default);
                if (fail is not null)
                    return fail;
                string rel = $@"stage\{Guid.NewGuid():N}{ext}";
                string full = ws.Full(rel);
                await using (var f = ws.Root.Create(rel))
                    f.Write(data);
                try
                {
                    return await Mp4Check.DecodeAsync(engines, ws, full, l!, null, default);
                }
                finally
                {
                    File.Delete(full);
                }

            default:
                return ZipCheck.Run(new MemoryStream(data), ext, default);
        }
    }

    static Workspace Space(string work)
    {
        if (Directory.Exists(work))
            Directory.Delete(work, true);
        return new Workspace(new WriteGuard(new DiskLocator(), new DeviceCatalog(), new SourceRef(null, null, [])), work);
    }

    static readonly string[] Known = [".jpg", ".jpeg", ".png", ".pdf", ".mp4", ".mov", ".m4a", ".zip", ".docx", ".xlsx", ".pptx", ".nupkg", ".jar", ".odt", ".epub"];
    /// <summary>멀쩡한 파일을 그대로 검사한다. 통과가 아닌 것과 까닭을 보여 준다.</summary>
    public static async Task<int> Good(string engineRoot, string work, IEnumerable<string> roots)
    {
        using var engines = new EngineCatalog(engineRoot);
        using var ws = Space(work);
        var tally = new SortedDictionary<string, int[]>();
        foreach (string f in roots.SelectMany(r => File.Exists(r) ? [r] : Directory.EnumerateFiles(r, "*", new EnumerationOptions { RecurseSubdirectories = true })).Where(f => Known.Contains(Path.GetExtension(f).ToLowerInvariant())))
        {
            var info = new FileInfo(f);
            if (info.Length is 0 or > 200 << 20)
                continue;
            string ext = info.Extension.ToLowerInvariant();
            var t = System.Diagnostics.Stopwatch.StartNew();
            CheckResult r;
            try
            {
                r = await One(engines, ws, File.ReadAllBytes(f), ext);
            }
            catch (Exception e)
            {
                r = CheckResult.CannotCheck("예외", e.ToString());
            }

            if (!tally.TryGetValue(ext, out var c))
                tally[ext] = c = new int[3];
            c[(int)Candidate.Of(r.State)]++;
            if (r.State != CheckState.FullPassed)
                Console.WriteLine($"{Candidate.Label(Candidate.Of(r.State))} {Path.GetFileName(f)} {info.Length} {t.ElapsedMilliseconds}ms | {r.Reason} | {r.Raw}");
        }

        foreach (var (e, c) in tally)
            Console.WriteLine($"{e}: 검사 통과 {c[0]}, 손상 의심 {c[1]}, 확인 못 함 {c[2]}");
        return 0;
    }

    /// <summary>
    /// 멀쩡한 파일을 여러 방법으로 망가뜨려 검사한다. 실제로 일어나는 일만 흉내 낸다.
    /// 다른 파일 조각으로 덮어쓰기, 0으로 지워짐, 뒤가 잘림, 가운데가 빠지고 뒤가 당겨짐, 뒤섞인 순서.
    /// </summary>
    public static async Task<int> Harm(string engineRoot, string work, string root, int rounds, string? only = null)
    {
        using var engines = new EngineCatalog(engineRoot);
        using var ws = Space(work);
        var rnd = new Random(20261225);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(f => (only is null || f.EndsWith(only, StringComparison.OrdinalIgnoreCase)) && Known.Contains(Path.GetExtension(f).ToLowerInvariant())).Select(f => (Ext: Path.GetExtension(f).ToLowerInvariant(), Name: Path.GetFileName(f), Data: File.ReadAllBytes(f))).ToList();
        string[] ways = ["같은 종류 조각으로 덮어씀", "아무 조각으로 덮어씀", "0으로 지워짐", "뒤가 잘림", "가운데가 빠짐", "두 조각 순서가 바뀜"];
        var tally = new SortedDictionary<string, (int N, int Pass, int Unknown)>();
        foreach (var f in files)
            for (int way = 0; way < ways.Length; way++)
                for (int k = 0; k < rounds; k++)
                {
                    int cluster = new[]
                    {
                        512,
                        2048,
                        4096,
                        32768
                    }[rnd.Next(4)], n = f.Data.Length / cluster;
                    if (n < 4)
                    {
                        cluster = 512;
                        n = f.Data.Length / 512;
                    }

                    if (n < 4)
                        continue;
                    byte[] d = (byte[])f.Data.Clone();
                    int at = rnd.Next(1, n - 1) * cluster, len = Math.Min(cluster * (rnd.Next(3) == 0 ? rnd.Next(1, 9) : 1), d.Length - at);
                    var from = way == 0 ? files.Where(x => x.Ext == f.Ext && x.Name != f.Name && x.Data.Length > len + cluster).ToList() : files.Where(x => x.Name != f.Name && x.Data.Length > len + cluster).ToList();
                    if (way < 2)
                    {
                        if (from.Count == 0)
                            continue;
                        var o = from[rnd.Next(from.Count)].Data;
                        o.AsSpan(rnd.Next(0, (o.Length - len) / cluster) * cluster, len).CopyTo(d.AsSpan(at));
                    }
                    else if (way == 2)
                        d.AsSpan(at, len).Clear();
                    else if (way == 3)
                        d = d[..Math.Max(1024, at)];
                    else if (way == 4)
                    {
                        byte[] x = new byte[d.Length];
                        d.AsSpan(0, at).CopyTo(x);
                        d.AsSpan(at + len).CopyTo(x.AsSpan(at));
                        var o = files[rnd.Next(files.Count)].Data;
                        if (o.Length > len)
                            o.AsSpan(0, len).CopyTo(x.AsSpan(x.Length - len));
                        d = x;
                    }
                    else
                    {
                        int b = rnd.Next(1, n - 1) * cluster;
                        if (b == at)
                            continue;
                        var t = d.AsSpan(at, cluster).ToArray();
                        d.AsSpan(b, cluster).CopyTo(d.AsSpan(at));
                        t.CopyTo(d.AsSpan(b));
                    }

                    if (d.AsSpan().SequenceEqual(f.Data))
                        continue;
                    CheckResult r;
                    try
                    {
                        r = await One(engines, ws, d, f.Ext);
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"예외 {f.Name} {ways[way]}: {e.GetType().Name} {e.StackTrace?.Split('\n').FirstOrDefault()}");
                        continue;
                    }

                    string key = $"{f.Ext} | {ways[way]}";
                    var c = tally.GetValueOrDefault(key);
                    var s = Candidate.Of(r.State);
                    if (s == Shown.Passed)
                        Console.WriteLine($"  거짓 통과: {f.Name} {ways[way]} 위치 {at} 길이 {len}");
                    tally[key] = (c.N + 1, c.Pass + (s == Shown.Passed ? 1 : 0), c.Unknown + (s == Shown.Unknown ? 1 : 0));
                }

        Console.WriteLine("| 형식 | 망가뜨린 방법 | 시험 수 | 거짓 통과 | 확인 못 함 | 손상 의심 |\n|---|---|---|---|---|---|");
        foreach (var (k, c) in tally)
            Console.WriteLine($"| {k} | {c.N} | {c.Pass} | {c.Unknown} | {c.N - c.Pass - c.Unknown} |");
        return 0;
    }
}
