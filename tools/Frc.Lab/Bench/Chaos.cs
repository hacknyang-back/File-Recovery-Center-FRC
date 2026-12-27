using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using HackNyang.Frc.Carve;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Lab.Bench;

/// <summary>
/// 규칙을 무작위로 깨 보는 곳. 규칙은 docs/RULES.md에 문장으로 적었고, 여기서는 번호로 부른다.
/// 한 번에 장애를 둘 이상 겹친다. 씨앗이 같으면 같은 일이 되풀이된다(엔진의 빠르기 때문에 멈추는 때는 조금 달라질 수 있다).
/// </summary>
static class Chaos
{
    /// <summary>뺐다 꽂을 수 있고, 정한 자리는 읽히지 않는 가짜 USB. 이미지 파일을 장치인 척 연다.</summary>
    sealed class FakeUsb(string image, long left, List<Extent> bad) : IDeviceCatalog
    {
        long _left = left;
        public bool Back;
        readonly long _size = new FileInfo(image).Length;
        public DiskInfo Disk => new(3, "시험 USB", "S3", BusType.Usb, true, _size, 512, null, null, Health.Unknown, false, "L3", [new VolumeInfo(@"\\?\Volume{Q}", @"Q:\", null, "FAT32", _size, 0, false, [3])]);
        public static DiskInfo System => new(0, "시험 SSD", "S0", BusType.Nvme, false, 1L << 40, 512, false, true, Health.Good, true, "L0", [new VolumeInfo(@"\\?\Volume{C}", @"C:\", null, "NTFS", 1L << 40, 1L << 39, false, [0])]);
        public IReadOnlyList<DiskInfo> List() => [System, Disk];
        public SourceReader OpenVolume(char letter, long length, int sector)
        {
            bool dead = false;
            return SourceReader.Pretend(image, () => dead |= !Back && Interlocked.Decrement(ref _left) < 0, (at, n) => bad.Any(x => x.Start < at + n && at < x.Start + x.Length));
        }
    }

    public static readonly string[] Faults = ["장치 사라짐", "읽기 오류", "사용자가 멈춤", "작업 디스크 가득", "저장 디스크 가득", "저장 멈춤", "프로그램 강제 종료", "두 번 검색"];

    static string Hash(string f)
    {
        using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    /// <summary>한 판. 깨진 규칙을 문장으로 돌려준다. 비어 있으면 모두 지킨 것이다.</summary>
    public static async Task<(List<string> Broken, string Story)> One(EngineCatalog engines, int seed, string folder, IReadOnlyList<byte[]> clips, string engineRoot)
    {
        var broken = new List<string>();
        var lies = new List<(string Say, string Sha)>();
        var r = new Random(seed * 104729 + 5);
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
        var s = Corpus.Make(seed, folder, clips);
        var faults = Faults.OrderBy(_ => r.Next()).Take(r.Next(2, 4)).ToHashSet();
        string story = $"씨앗 {seed} [{s.Kind}] {string.Join(" + ", faults)}";
        string before = Hash(s.Image), work = Path.Combine(folder, "job"), save = Path.Combine(folder, "out");
        var truth = s.Files.Select(f => f.Sha).Concat(s.Files.SelectMany(f => f.Inner)).ToHashSet();
        if (faults.Contains("프로그램 강제 종료"))
            Killed(r, s, folder, work, save, engineRoot);
        else
            await Alive(engines, r, s, work, save, faults, truth, broken, lies);
        await After(engines, work, save, truth, broken, lies);
        if (lies.Count > 0)
        {
            var calm = await Calm(engines, s, Path.Combine(folder, "calm"));
            foreach (var (say, sha) in lies)
                if (calm.Contains(sha))
                    Interlocked.Increment(ref Blind);
                else
                    broken.Add("규칙 3: " + say);
        }

        if (Hash(s.Image) != before)
            broken.Add("규칙 1: 원본의 바이트가 바뀌었습니다.");
        return (broken, story);
    }

    static async Task Alive(EngineCatalog engines, Random r, Scene s, string work, string save, HashSet<string> faults, HashSet<string> truth, List<string> broken, List<(string, string)> lies)
    {
        bool device = faults.Contains("장치 사라짐") || faults.Contains("읽기 오류");
        var bad = new List<Extent>();
        if (faults.Contains("읽기 오류"))
            for (int i = r.Next(1, 6); i > 0; i--)
                bad.Add(new Extent(r.NextInt64(new FileInfo(s.Image).Length / 4096) * 4096, 4096));
        var usb = new FakeUsb(s.Image, faults.Contains("장치 사라짐") ? r.Next(3, 400) : long.MaxValue, bad);
        var kinds = Enum.GetValues<FileKind>();
        var plan = device ? JobPlan.ForDevice(usb.Disk, usb.Disk.Volumes[0], Situation.Formatted, Method.Direct, kinds) : JobPlan.ForImage(s.Image, Situation.Formatted, kinds);
        long workLeft = faults.Contains("작업 디스크 가득") ? r.Next(1, 40) : long.MaxValue, saveLeft = faults.Contains("저장 디스크 가득") ? r.Next(1, 12) : long.MaxValue;
        // 물을 때마다 조금씩 줄어드는 디스크. 정한 횟수가 지나면 꽉 찬다.
        WriteGuard.PretendFree.Value = p => Path.GetFullPath(p).StartsWith(save, StringComparison.OrdinalIgnoreCase) ? Interlocked.Decrement(ref saveLeft) > 0 ? 1L << 40 : 1000 : Interlocked.Decrement(ref workLeft) > 0 ? 1L << 40 : 1000;
        try
        {
            await using var job = RecoveryJob.Create(engines, new PathOnly(), device ? usb : new NoDevices(), work, plan);
            if (s.Unread.Count > 0)
                job.Store.Set("image_bad", string.Join(' ', s.Unread.Select(x => $"{x.Start}+{x.Length}")));
            for (int turn = faults.Contains("두 번 검색") ? 2 : 1; turn > 0; turn--)
            {
                if (turn == 1 && job.SourceLost)
                    usb.Back = true;
                if (!job.QuickDone)
                    try
                    {
                        var q = await Halfway(job, r, faults.Contains("사용자가 멈춤") && r.Next(3) == 0, job.QuickAsync);
                        if (q.Lost && q.Message.Contains("끝났습니다"))
                            broken.Add("규칙 4: 장치가 사라졌는데 빠른 검색이 끝났다고 했습니다.");
                    }
                    catch (IOException)
                    {
                    }

                try
                {
                    var d = await Halfway(job, r, faults.Contains("사용자가 멈춤"), () => job.DeepAsync(kinds));
                    if (d.End != CarveEnd.Completed && (d.Message.Contains("끝났습니다") || job.Store.Get("deep_end") == nameof(CarveEnd.Completed)))
                        broken.Add($"규칙 4: 정밀 검색이 {d.End}인데 끝났다고 했습니다. {d.Message}");
                    if (d.End == CarveEnd.Completed && job.SourceLost)
                        broken.Add("규칙 4: 장치가 사라졌는데 정밀 검색이 끝났다고 했습니다.");
                }
                catch (IOException)
                {
                }
            }

            var ids = job.Store.Ids(new Filter { DeletedOnly = true });
            try
            {
                await job.CheckFullyAsync(ids, null, default);
            }
            catch (IOException)
            {
            }

            for (int i = 0; i < 400 && job.CheckingLeft > 0; i++)
                await Task.Delay(25);
            using var stop = new CancellationTokenSource();
            if (faults.Contains("저장 멈춤"))
                stop.CancelAfter(r.Next(0, 200));
            var saved = await job.SaveAsync(save, ids, new SaveOptions(), null, stop.Token);
            if (saved.End == SaveEnd.Completed && saved.Items.Count != ids.Length)
                broken.Add($"규칙 5: 저장을 마쳤다고 했는데 {ids.Length}개 가운데 {saved.Items.Count}개만 적혀 있습니다.");
            if (saved.End != SaveEnd.Completed && string.IsNullOrEmpty(saved.Message))
                broken.Add("규칙 5: 저장이 도중에 멈췄는데 아무 말도 하지 않았습니다.");
            foreach (var i in saved.Items.Where(i => i.Relative is not null))
            {
                string f = Path.Combine(save, i.Relative!);
                if (!File.Exists(f) || Hash(f) != i.Sha256)
                    broken.Add($"규칙 5: 저장했다고 적힌 파일이 없거나 내용이 다릅니다. {i.Relative}");
                if (i.State == Shown.Passed && !truth.Contains(i.Sha256!))
                    lies.Add(($"정답과 다른 내용에 검사 통과가 붙어 저장됐습니다. {i.Name} {i.Size}", i.Sha256!));
            }

            if (Directory.Exists(save) && Directory.EnumerateFiles(save, "*" + Saver.Temporary, SearchOption.AllDirectories).Any())
                broken.Add("규칙 5: 쓰다 만 임시 파일이 남았습니다.");
            if (job.SuggestDelete && (saved.End != SaveEnd.Completed || saved.Failed > 0 || job.Store.Get("deep_end") != nameof(CarveEnd.Completed)))
                broken.Add("규칙 5: 다 저장하지 못했는데 작업을 지워도 된다고 했습니다.");
        }
        finally
        {
            WriteGuard.PretendFree.Value = null;
        }
    }

    static async Task<T> Halfway<T>(RecoveryJob job, Random r, bool stop, Func<Task<T>> work)
    {
        int wait = r.Next(0, 1500);
        var t = work();
        if (stop && await Task.WhenAny(t, Task.Delay(wait)) != t)
            job.StopSearch();
        return await t;
    }

    /// <summary>다른 프로세스에서 찾고 저장하게 한 뒤 아무 때나 죽인다. 전원이 나간 것과 비슷하지만 디스크 캐시까지 흉내 내지는 못한다.</summary>
    static void Killed(Random r, Scene s, string folder, string work, string save, string engineRoot)
    {
        File.WriteAllText(Path.Combine(folder, "bad.txt"), string.Join(' ', s.Unread.Select(x => $"{x.Start}+{x.Length}")));
        string exe = Path.Combine(AppContext.BaseDirectory, "frc-lab.exe");
        using var p = Process.Start(new ProcessStartInfo(exe, ["victim", Path.GetFullPath(engineRoot), s.Image, work, save, Path.Combine(folder, "bad.txt")]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        string? until = r.Next(3) switch { 0 => "quick", 1 => "deep", _ => "save" }; // 정한 단계에 들어간 다음 조금 있다가 죽인다
        while (p.StandardOutput.ReadLine() is { } line && line != until)
        {
        }

        Thread.Sleep(r.Next(0, until == "save" ? 150 : 1500));
        p.Kill(true);
        p.WaitForExit();
    }

    /// <summary>죽을 쪽. 단계마다 한 줄씩 알린다.</summary>
    public static async Task<int> Victim(string engineRoot, string image, string work, string save, string bad)
    {
        void Say(string s)
        {
            Console.WriteLine(s);
            Console.Out.Flush();
        }

        using var engines = new EngineCatalog(engineRoot);
        await using var job = RecoveryJob.Create(engines, new PathOnly(), new NoDevices(), work, JobPlan.ForImage(image, Situation.Formatted, Enum.GetValues<FileKind>()));
        job.Store.Set("image_bad", File.ReadAllText(bad));
        Say("quick");
        await job.QuickAsync();
        Say("deep");
        await job.DeepAsync(Enum.GetValues<FileKind>());
        var ids = job.Store.Ids(new Filter { DeletedOnly = true });
        await job.CheckFullyAsync(ids, null, default);
        Say("save");
        await job.SaveAsync(save, ids, new SaveOptions(), null, default);
        Say("done");
        return 0;
    }

    /// <summary>무슨 일이 있었든, 작업을 다시 열었을 때 지켜져야 하는 것.</summary>
    static async Task After(EngineCatalog engines, string work, string save, HashSet<string> truth, List<string> broken, List<(string, string)> lies)
    {
        if (!File.Exists(Path.Combine(work, "job.db")))
            return; // 만들기도 전에 죽었다
        var item = JobShelf.List([Path.GetDirectoryName(work)!]).Single();
        if (item.Problem is not null)
        {
            broken.Add("규칙 5: 다시 열 수 없는 작업이 남았습니다. " + item.Problem);
            return;
        }

        await using var job = RecoveryJob.Open(engines, new PathOnly(), new Empty(), work);
        var bad = (job.Store.Get("image_bad") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('+')).Select(p => new Extent(long.Parse(p[0]), long.Parse(p[1]))).ToList();
        var shas = new HashSet<string>();
        foreach (var c in job.Store.Many(job.Store.Ids(new Filter())).Where(c => c.Size > 0))
        {
            string? sha = null;
            if (c.Stage is not null)
            {
                string f = job.Ws.Full(c.Stage);
                if (!File.Exists(f) || new FileInfo(f).Length != c.Size && c.State == CheckState.FullPassed)
                    broken.Add($"규칙 5: 목록에 있는데 꺼낸 파일이 없거나 크기가 다릅니다. {c.Engine} {c.Name}");
                else
                    shas.Add(sha = Hash(f));
                if (sha is not null && c.Sha256 is not null && c.State == CheckState.FullPassed && sha != c.Sha256)
                    broken.Add($"규칙 3: 검사한 내용과 꺼내 둔 내용이 다릅니다. {c.Engine} {c.Name}");
            }
            else if (job.HasSource)
            {
                using var m = new MemoryStream();
                await job.Extractor.CopyAsync(c, m, null, default);
                shas.Add(sha = Convert.ToHexStringLower(SHA256.HashData(m.ToArray())));
            }

            if (c.Shown != Shown.Passed)
                continue;
            if (sha is not null && !truth.Contains(sha))
                lies.Add(($"정답과 다른 내용에 검사 통과가 붙었습니다. {c.Engine} {c.Name} {c.Size} 자리 {c.Start}", sha));
            if (job.Store.Extents(c.Id).Any(x => bad.Any(b => b.Start < x.Start + x.Length && x.Start < b.Start + b.Length)))
                broken.Add($"규칙 3: 읽지 못한 자리가 든 파일에 검사 통과가 붙었습니다. {c.Engine} {c.Name}");
        }

        if (Directory.Exists(save) && job.HasSource)
            foreach (string f in Directory.EnumerateFiles(save, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(Saver.Temporary)))
                if (new FileInfo(f).Length > 0 && !shas.Contains(Hash(f)))
                    broken.Add($"규칙 5: 저장 폴더에 제 이름을 단 반쪽 파일이 있습니다. {Path.GetFileName(f)}");
    }

    /// <summary>
    /// 장애가 없어도 똑같이 붙는 거짓 통과의 수. 장애가 만든 것이 아니라 검사의 한계이고, 얼마나 되는지는 채점(bench)이 센다.
    /// 여기서는 "장애가 거짓말을 새로 만들지 않는다"만 본다. 눈대중으로 봐주지 않으려고, 같은 이미지를 장애 없이 한 번 더 찾아 견준다.
    /// </summary>
    public static int Blind;
    static async Task<HashSet<string>> Calm(EngineCatalog engines, Scene s, string work)
    {
        var kinds = Enum.GetValues<FileKind>();
        await using var job = RecoveryJob.Create(engines, new PathOnly(), new NoDevices(), work, JobPlan.ForImage(s.Image, Situation.Formatted, kinds));
        if (s.Unread.Count > 0)
            job.Store.Set("image_bad", string.Join(' ', s.Unread.Select(x => $"{x.Start}+{x.Length}")));
        await job.QuickAsync();
        await job.DeepAsync(kinds);
        var ids = job.Store.Ids(new Filter { DeletedOnly = true });
        await job.CheckFullyAsync(ids, null, default);
        for (int i = 0; i < 400 && job.CheckingLeft > 0; i++)
            await Task.Delay(25);
        var passed = new HashSet<string>();
        foreach (var c in job.Store.Many(ids).Where(c => c.Size > 0 && c.Shown == Shown.Passed))
        {
            using var m = new MemoryStream();
            await job.Extractor.CopyAsync(c, m, null, default);
            passed.Add(Convert.ToHexStringLower(SHA256.HashData(m.ToArray())));
        }

        return passed;
    }

    sealed class Empty : IDeviceCatalog
    {
        public IReadOnlyList<DiskInfo> List() => [FakeUsb.System]; // 원본 USB는 뽑혀 있다
    }

    // ── 일부러 비싸게 만든 이미지 ──
    /// <summary>훑기만 하는 데 끝없이 일하게 만들려는 이미지들. 규칙 6: 읽은 양에 견줘 정한 만큼만 일하고 끝난다.</summary>
    public static IEnumerable<(string Name, byte[] Data)> Costly(int size)
    {
        byte[] Every(int step, byte[] what)
        {
            var b = new byte[size];
            for (int i = 0; i + what.Length <= size; i += step)
                what.CopyTo(b, i);
            return b;
        }

        yield return ("섹터마다 끝나지 않는 JPEG", Every(512, [0xFF, 0xD8, 0xFF, 0xDA, 0, 2, 1, 2, 3]));
        yield return ("섹터마다 길이 2짜리 조각이 이어지는 JPEG", Every(512, [0xFF, 0xD8, .. Enumerable.Repeat(new byte[] { 0xFF, 0xFE, 0, 2 }, 127).SelectMany(x => x)]));
        // 섹터의 마지막 조각이 다음 섹터의 머리 두 바이트를 건너뛴다. 그래서 어느 머리에서 시작해도 이미지 끝까지 간다.
        byte[] chain = Every(512, [0xFF, 0xD8, .. Enumerable.Repeat(new byte[] { 0xFF, 0xFE, 0, 2 }, 126).SelectMany(x => x), 0xFF, 0xFE, 0, 6, 0, 0]);
        "%%EOF"u8.CopyTo(chain.AsSpan(size - 8));
        yield return ("다음 머리를 건너뛰며 끝까지 이어지는 JPEG", chain);
        yield return ("FF로만 찬 JPEG", [0xFF, 0xD8, .. Enumerable.Repeat((byte)0xFF, size - 2)]);
        yield return ("섹터마다 시작하는 GIF의 한 바이트짜리 덩어리", Every(512, [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0, 0x21, 0xFE, .. Enumerable.Repeat(new byte[] { 1, 1 }, 248).SelectMany(x => x)]));
        byte[] png = [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 0, .. "IHDR"u8, 0, 0, 0, 0];
        yield return ("섹터마다 시작하는 PNG의 빈 조각", Every(512, [.. png, .. Enumerable.Repeat((byte[])[0, 0, 0, 0, .. "aaaa"u8, 0, 0, 0, 0], 40).SelectMany(x => x)]));
        yield return ("끝 표시로만 찬 PDF", [.. "%PDF-1.4\n"u8, .. Enumerable.Repeat("startxref\n9\n%%EOF\n"u8.ToArray(), size / 18 - 1).SelectMany(x => x)]);
        yield return ("섹터마다 시작하는 PDF와 끝 표시", Every(512, [.. "%PDF-1.4\n"u8, .. "startxref\n9\n%%EOF\n"u8]));
        yield return ("끝 표시로만 찬 ZIP", Every(22, [.. "PK\x05\x06"u8, 0, 0, 0, 0, 1, 0, 1, 0, 46, 0, 0, 0, 30, 0, 0, 0, 0, 0]));
        // 끝 표시마다 모두 같은 자리에서 시작한다고 말하는 ZIP. 다 믿으면 1MB로 24GB를 쓰게 만들 수 있다.
        var flood = new byte[size];
        "PK\x03\x04"u8.CopyTo(flood);
        "PK\x01\x02"u8.CopyTo(flood.AsSpan(30));
        for (int at = 76; at + 22 <= size; at += 22)
        {
            "PK\x05\x06"u8.CopyTo(flood.AsSpan(at));
            flood[at + 6] = flood[at + 10] = 1;
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(flood.AsSpan(at + 12), at - 30);
            flood[at + 16] = 30;
        }

        yield return ("모두 같은 자리를 가리키는 ZIP 끝 표시", flood);
        yield return ("압축 표시로만 찬 것", Every(4, "PK\x01\x02"u8.ToArray()));
    }

    public static (TimeSpan Took, long Memory, ScanResult Result) Scan(byte[] d)
    {
        GC.Collect();
        long at = GC.GetTotalMemory(true), most = 0;
        var t = Stopwatch.StartNew();
        var r = new StructureScan((o, into) =>
        {
            int n = (int)Math.Min(into.Length, d.Length - o);
            d.AsSpan((int)o, n).CopyTo(into);
            most = Math.Max(most, GC.GetTotalMemory(false) - at);
            return n;
        }, d.Length).Run(new HashSet<string> { "jpg", "png", "gif", "pdf", "zip" }, null, default);
        return (t.Elapsed, most, r);
    }

    /// <summary>frc-lab chaos engines=폴더 work=폴더 seed=1 count=100 jobs=4</summary>
    public static async Task<int> Run(string[] args)
    {
        var o = args.Select(a => a.Split('=', 2)).ToDictionary(a => a[0], a => a.ElementAtOrDefault(1) ?? "");
        string work = Path.GetFullPath(o["work"]);
        int seed = int.Parse(o.GetValueOrDefault("seed", "1")), count = int.Parse(o.GetValueOrDefault("count", "100")), jobs = int.Parse(o.GetValueOrDefault("jobs", "2")), bad = 0, done = 0;
        using var engines = new EngineCatalog(o["engines"]);
        var clips = Making.Clips(engines.Ffmpeg, Path.Combine(work, "clips"));
        var used = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        foreach (var (name, d) in Costly(32 << 20))
        {
            var (took, mem, res) = Scan(d);
            Console.WriteLine($"비싼 이미지: {name} 32MB {took.TotalSeconds:0.00}초 {mem >> 20}MB 후보 {res.Shapes.Count} 한도에 걸림 {res.Limited}");
            if (took.TotalSeconds > 60 || mem > 512L << 20)
            {
                bad++;
                Console.WriteLine("깨짐 규칙 6: 너무 오래 걸리거나 메모리를 너무 씀");
            }
        }

        await Parallel.ForEachAsync(Enumerable.Range(seed, count), new ParallelOptions { MaxDegreeOfParallelism = jobs }, async (n, _) =>
        {
            string folder = Path.Combine(work, "c" + n);
            List<string> broken;
            string story = "씨앗 " + n;
            try
            {
                (broken, story) = await One(engines, n, folder, clips, o["engines"]);
            }
            catch (Exception e)
            {
                broken = ["잡지 못한 오류: " + e];
            }

            foreach (string f in Faults.Where(story.Contains))
                used.AddOrUpdate(f, 1, (_, x) => x + 1);
            if (broken.Count > 0)
            {
                Interlocked.Increment(ref bad);
                lock (used)
                    Console.WriteLine($"깨짐 {story}\n  " + string.Join("\n  ", broken.Distinct().Take(12)));
            }

            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"치우지 못함 {n}: {e.Message}");
            }

            Interlocked.Increment(ref done);
        });
        Console.WriteLine($"{done}판 가운데 {bad}판에서 깨짐. 겹친 장애: {string.Join(", ", used.OrderBy(x => x.Key).Select(x => $"{x.Key} {x.Value}"))}");
        Console.WriteLine($"장애 없이 찾아도 똑같이 거짓 통과가 붙는 것 {Blind}개(장애가 만든 것이 아니라 여기서는 세지 않음. 채점에서는 거짓 통과로 센다)");
        return bad == 0 && done == count ? 0 : 1;
    }
}
