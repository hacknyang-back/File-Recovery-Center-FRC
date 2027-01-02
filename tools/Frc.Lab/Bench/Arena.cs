using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;
using Microsoft.Win32.SafeHandles;

namespace HackNyang.Frc.Lab.Bench;

/// <summary>
/// 채점할 때 끼우는 가짜 위치 판정. 경로 글자만 보고 답하며 어떤 장치도 열거나 묻지 않는다.
/// 채점은 우리가 만든 이미지 파일로만 하므로 진짜 판정이 필요 없다. 제품에는 들어가지 않는다.
/// </summary>
sealed class PathOnly : IDiskLocator
{
    public Place Locate(string path) => new(PlaceKind.Physical, [0], Path.GetFullPath(path), "NTFS");
    public Place Locate(SafeFileHandle handle) => new(PlaceKind.Physical, [0], "", "NTFS");
}

/// <summary>장치 목록을 물으면 실패한다. 채점하는 길에 장치를 묻는 코드가 끼어들면 바로 드러난다.</summary>
sealed class NoDevices : IDeviceCatalog
{
    public IReadOnlyList<DiskInfo> List() => throw new InvalidOperationException("채점 도구는 장치를 조회하지 않습니다.");
}

/// <summary>형식 하나, 또는 상황 하나의 점수.</summary>
sealed class Tally
{
    /// <summary>내용만으로 찾을 수 있는 파일. 지워졌고 이어져 있고 덮이지 않은 것.</summary>
    public int Findable { get; set; }
    public int Same { get; set; }
    public int Cut { get; set; }
    public int Missed { get; set; }
    /// <summary>이름 기록까지 더해 똑같이 되살린 수와 그 분모(내용이 온전히 남은 파일 모두).</summary>
    public int Whole { get; set; }
    public int Both { get; set; }
    public int PassedRight { get; set; }
    public int SuspectRight { get; set; }

    public void Add(Tally t)
    {
        foreach (var p in typeof(Tally).GetProperties())
            p.SetValue(this, (int)p.GetValue(this)! + (int)p.GetValue(t)!);
    }
}

sealed record InputEvidence(string Label, string Scene, string ImageSha256, string TruthSha256,
    int PdfFindable, int PdfWhole, string AfterSha256);

sealed class Report
{
    public List<InputEvidence> Inputs { get; set; } = [];
    public string Method { get; set; } = "";
    public string Set { get; set; } = "";
    public int Images { get; set; }
    public int Files { get; set; }
    public SortedDictionary<string, Tally> Formats { get; set; } = [];
    public SortedDictionary<string, Tally> Scenes { get; set; } = [];
    public SortedDictionary<string, Tally> Whats { get; set; } = [];
    /// <summary>정밀 검색이 내놓았지만 정답 어디에도 없는 것(시작 자리도 내용도 모름), 다른 파일 속에 든 것, 같은 자리의 같은 파일을 두 번 내놓은 것, 같은 자리에서 끝만 다른 것을 함께 남긴 것.</summary>
    public int Carved { get; set; }
    public int Unknown { get; set; }
    public int InsideOther { get; set; }
    public int Twice { get; set; }
    public int TwoEnds { get; set; }
    public int FalsePass { get; set; }
    public int SourceChanged { get; set; }
    public int Unfinished { get; set; }
    public double QuickSeconds { get; set; }
    public double DeepSeconds { get; set; }
    public double WallSeconds { get; set; }
    public long PeakSelf { get; set; }
    public long PeakEngine { get; set; }
    /// <summary>찾는 동안에만 재고, 시작할 때 쓰고 있던 만큼을 뺀 것. 이미지를 하나씩 채점할 때만 뜻이 있다.</summary>
    public long PeakSearch { get; set; }
    public List<string> Notes { get; set; } = [];
    public Tally All
    {
        get
        {
            var t = new Tally();
            foreach (var f in Formats.Values)
                t.Add(f);
            return t;
        }
    }
}

static class Arena
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    /// <summary>frc-lab bench engines=폴더 work=폴더 seed=1 count=100 way=photorec|both [jobs=2] [scene=상황] [out=결과.json] [floor=기준.json]</summary>
    public static async Task<int> Run(string[] args)
    {
        var o = args.Select(a => a.Split('=', 2)).ToDictionary(a => a[0], a => a.ElementAtOrDefault(1) ?? "");
        string engineRoot = o["engines"], work = Path.GetFullPath(o["work"]), way = o.GetValueOrDefault("way", "photorec");
        int seed = int.Parse(o.GetValueOrDefault("seed", "1")), count = int.Parse(o.GetValueOrDefault("count", "100")), jobs = int.Parse(o.GetValueOrDefault("jobs", "2"));
        string? scene = o.GetValueOrDefault("scene");
        using var engines = new EngineCatalog(engineRoot);
        var clips = Making.Clips(engines.Ffmpeg, Path.Combine(work, "clips"));
        var report = new Report { Method = way, Set = $"seed {seed}, {count}개{(scene is null ? "" : ", " + scene)}" };
        var gate = new Lock();
        var clock = Stopwatch.StartNew();
        int done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(seed, count), new ParallelOptions { MaxDegreeOfParallelism = jobs }, async (n, _) =>
        {
            string folder = Path.Combine(work, "s" + n);
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            try
            {
                var s = Corpus.Make(n, folder, clips, scene);
                await One(engines, s, Path.Combine(folder, "job"), way, report, gate, n.ToString());
            }
            catch (Exception e)
            {
                lock (gate)
                {
                    report.Unfinished++;
                    report.Notes.Add($"{n}: 끝까지 가지 못함 {e}");
                }
            }

            if (!o.ContainsKey("keep"))
                Directory.Delete(folder, true);
            if (Interlocked.Increment(ref done) % 50 == 0)
                Console.Error.WriteLine($"{done}/{count} {clock.Elapsed:mm\\:ss}");
        });
        return Finish(report, clock.Elapsed.TotalSeconds, o.GetValueOrDefault("out"), o.GetValueOrDefault("floor"));
    }

    public static int Finish(Report report, double wall, string? save, string? floor)
    {
        report.WallSeconds = Math.Round(wall, 1);
        report.PeakSelf = Process.GetCurrentProcess().PeakWorkingSet64;
        report.Notes.Sort(StringComparer.Ordinal);
        report.Inputs.Sort((a, b) => StringComparer.Ordinal.Compare(a.Label, b.Label));
        Print(report);
        if (save is not null)
            File.WriteAllText(save, JsonSerializer.Serialize(report, Json));
        var wrong = Judge(report, floor is null ? null : JsonSerializer.Deserialize<Report>(File.ReadAllText(floor)));
        foreach (string w in wrong)
            Console.WriteLine("실패: " + w);
        return wrong.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// 끝내는 값을 정하는 규칙. 거짓 통과만이 아니라 원본이 바뀐 것, 끝까지 못 간 것, 지난번보다 덜 되살린 것이 모두 실패다.
    /// 아무것도 채점하지 못했으면 그것도 실패다.
    /// </summary>
    public static List<string> Judge(Report now, Report? before)
    {
        var wrong = new List<string>();
        if (now.Images == 0 || now.All.Findable == 0)
            wrong.Add("채점한 것이 없습니다.");
        if (now.SourceChanged > 0)
            wrong.Add($"원본의 해시가 바뀐 이미지 {now.SourceChanged}개");
        if (now.Unfinished > 0)
            wrong.Add($"끝까지 가지 못한 작업 {now.Unfinished}개");
        if (now.FalsePass > (before?.FalsePass ?? 0))
            wrong.Add($"틀린 내용에 검사 통과가 붙은 파일 {now.FalsePass}개 (기준 {before?.FalsePass ?? 0}개)");
        if (now.Inputs.Count > 0 && (now.Inputs.Count != now.Images ||
            now.Inputs.Select(x => x.Label).Distinct(StringComparer.Ordinal).Count() != now.Images ||
            now.Inputs.Any(x => x.ImageSha256 != x.AfterSha256)))
            wrong.Add("입력 근거의 개수·식별자 또는 원본 해시가 맞지 않습니다.");
        if (before is null)
            return wrong;
        // Legacy floors have no per-image hashes. Keep their count checks intact.
        if (before.Inputs.Count > 0 && (before.Inputs.Count != before.Images ||
            !before.Inputs.OrderBy(x => x.Label, StringComparer.Ordinal)
                .SequenceEqual(now.Inputs.OrderBy(x => x.Label, StringComparer.Ordinal))))
            wrong.Add("기준과 이미지·정답·PDF 대상이 다릅니다. Inputs를 씨앗별로 대조하세요.");
        if ((now.Images, now.Set) != (before.Images, before.Set))
            wrong.Add($"기준과 다른 이미지로 채점했습니다. 지금 {now.Set}, 기준 {before.Set}");
        void Less(string what, int a, int b)
        {
            if (a < b)
                wrong.Add($"{what}: {b}개에서 {a}개로 줄었습니다.");
        }

        void More(string what, int a, int b)
        {
            if (a > b)
                wrong.Add($"{what}: {b}개에서 {a}개로 늘었습니다.");
        }

        foreach (var (k, b) in before.Formats)
        {
            var t = now.Formats.GetValueOrDefault(k) ?? new Tally();
            Less($"{k} 찾을 수 있는 파일", t.Findable, b.Findable);
            Less($"{k} 똑같이 되살린 파일", t.Same, b.Same);
            Less($"{k} 이름 기록까지 더해 되살린 파일", t.Both, b.Both);
            Less($"{k} 맞는 것에 검사 통과가 붙은 파일", t.PassedRight, b.PassedRight);
            More($"{k} 맞는데 손상 의심이 붙은 파일", t.SuspectRight, b.SuspectRight);
        }

        More("정답에 없는 것", now.Unknown, before.Unknown);
        More("두 번 내놓은 것", now.Twice, before.Twice);
        return wrong;
    }

    static string Hash(string f)
    {
        using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    static long Used()
    {
        using var p = Process.GetCurrentProcess();
        return p.PrivateMemorySize64;
    }

    /// <summary>이미지 하나를 제품이 쓰는 길(RecoveryJob) 그대로 찾고, 정답과 견준다.</summary>
    public static async Task One(EngineCatalog engines, Scene s, string work, string way, Report report, Lock gate, string label)
    {
        string before = Hash(s.Image);
        var notes = new List<string>();
        bool checksFinished;
        QuickResult q;
        CarveResult d;
        double quickSec, deepSec;
        var got = new List<(Candidate C, string Sha)>();
        GC.Collect(2, GCCollectionMode.Aggressive, true, true); // 이미지를 만들 때 쓴 메모리를 찾는 데 쓴 것으로 세지 않는다
        long start = Used(), most = start;
        using var meter = new Timer(_ => most = Math.Max(most, Used()), null, 0, 100);
        await using (var job = RecoveryJob.Create(engines, new PathOnly(), new NoDevices(), work, JobPlan.ForImage(s.Image, Situation.Formatted, Enum.GetValues<FileKind>())))
        {
            if (s.Unread.Count > 0)
                job.Store.Set("image_bad", string.Join(' ', s.Unread.Select(x => $"{x.Start}+{x.Length}")));
            var t = Stopwatch.StartNew();
            q = await job.QuickAsync();
            quickSec = t.Elapsed.TotalSeconds;
            t.Restart();
            d = await Deep(job, way);
            deepSec = t.Elapsed.TotalSeconds;
            meter.Change(Timeout.Infinite, Timeout.Infinite);
            var ids = job.Store.Ids(new Filter { DeletedOnly = true });
            await job.CheckFullyAsync(ids, null, default);
            for (int i = 0; i < 1200 && job.CheckingLeft > 0; i++)
                await Task.Delay(50);
            checksFinished = job.CheckingLeft == 0;
            if (!checksFinished) notes.Add("내용 검사 대기 한도 초과");
            foreach (var c in job.Store.Many(ids).Where(c => c.Size > 0))
            {
                using var h = new HashOnly();
                await job.Extractor.CopyAsync(c, h, null, default);
                got.Add((c, h.Done()));
            }
        }

        string after = Hash(s.Image);
        bool same = after == before;
        if (!same)
            notes.Add("원본이 바뀜!");
        bool whole = checksFinished && (q.Done || !s.HasFs && q.NoFileSystem) && d.End == CarveEnd.Completed;
        if (!whole)
            notes.Add($"끝까지 못 감: {q.Message} / {d.Message}");

        var shas = s.Files.Select(f => f.Sha).ToHashSet();
        var inner = s.Files.SelectMany(f => f.Inner).ToHashSet();
        var carved = got.Where(g => g.C.Engine is not (Engine.Tsk or Engine.ExFatChain)).ToList();
        var byStart = carved.ToLookup(g => g.C.Start);
        var carvedSha = carved.Select(g => g.Sha).ToHashSet();
        var allSha = got.Select(g => g.Sha).ToHashSet();
        var formats = new Dictionary<string, Tally>();
        var whats = new Dictionary<string, Tally>();
        var scene = new Tally();
        foreach (var f in s.Files.Where(f => !f.Live && f.Whole && f.Size > 0))
        {
            var t = new Tally { Whole = 1, Both = allSha.Contains(f.Sha) ? 1 : 0 };
            if (f.Findable)
            {
                t.Findable = 1;
                if (carvedSha.Contains(f.Sha))
                    t.Same = 1;
                else if (byStart[f.Start].Any())
                    t.Cut = 1;
                else
                    t.Missed = 1;
                if (t.Same == 0)
                    notes.Add($"{(t.Cut == 1 ? "잘림" : "놓침")} {f.What} {f.Size} 자리 {f.Start} → {string.Join(", ", byStart[f.Start].Select(g => $"{g.C.Name} {g.C.Size} {g.C.Shown}"))}");
            }

            var right = got.Where(g => g.Sha == f.Sha && (g.C.Marks & (Mark.OverlapsLive | Mark.StartReused | Mark.NameReused)) == 0).ToList();
            t.PassedRight = right.Any(g => g.C.Shown == Shown.Passed) ? 1 : 0;
            if (right.Count > 0 && t.PassedRight == 0 && Check.Checker.HasFull("." + f.Ext))
                notes.Add($"맞는데 통과 못 함: {f.What} {right[0].C.Engine} {right[0].C.Name} {right[0].C.State} {right[0].C.Reason} {right[0].C.RawMessage}");
            if (right.FirstOrDefault(g => g.C.Shown == Shown.Suspect) is { C: not null } sus)
            {
                t.SuspectRight = 1;
                notes.Add($"맞는데 의심: {f.What} {sus.C.Engine} {sus.C.Name} {sus.C.Reason} {sus.C.RawMessage}");
            }

            foreach (var (map, key) in new[] { (formats, f.Ext), (whats, f.What) })
                (map.TryGetValue(key, out var x) ? x : map[key] = new Tally()).Add(t);
            scene.Add(t);
        }

        var starts = s.Files.Where(f => f.Size > 0).Select(f => f.Start).ToHashSet();
        bool Known((Candidate C, string Sha) g) => shas.Contains(g.Sha) || inner.Contains(g.Sha);
        var lost = carved.Where(g => !Known(g) && !starts.Contains(g.C.Start)).ToList();
        foreach (var g in lost)
            notes.Add($"정답에 없음: {g.C.Engine} {g.C.Name} {g.C.Size} 자리 {g.C.Start} {g.C.Shown}");
        // 정답 목록에 없는 내용인데 "검사 통과"가 붙은 것. 한 바이트만 달라도 센다.
        var liars = got.Where(g => g.C.Shown == Shown.Passed && !Known(g)).ToList();
        foreach (var g in liars)
            notes.Add($"거짓 통과: {g.C.Engine} {g.C.Folder}/{g.C.Name} {g.C.Size} 자리 {g.C.Start} (정답 {string.Join(", ", s.Files.Where(f => f.Start == g.C.Start).Select(f => $"{f.What} {f.Size} 온전 {f.Whole}"))})");
        // Only synthetic truth and offsets go into the comparison digest, never the job path.
        string truth = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { s.Files, s.Unread, s.HasFs })));
        var input = new InputEvidence(label, s.Kind, before, truth,
            s.Files.Count(f => f.Ext == "pdf" && f.Findable),
            s.Files.Count(f => f.Ext == "pdf" && !f.Live && f.Whole && f.Size > 0), after);
        int twice = carved.GroupBy(g => (g.C.Start, g.Sha)).Sum(g => g.Count() - 1);
        if (twice > 0)
            notes.Add($"두 번 내놓음 {twice}");
        lock (gate)
        {
            report.Inputs.Add(input);
            report.Images++;
            report.Files += s.Files.Count;
            foreach (var (into, from) in new[] { (report.Formats, formats), (report.Whats, whats) })
                foreach (var (k, t) in from)
                    (into.TryGetValue(k, out var x) ? x : into[k] = new Tally()).Add(t);
            (report.Scenes.TryGetValue(s.Kind, out var y) ? y : report.Scenes[s.Kind] = new Tally()).Add(scene);
            report.Carved += carved.Count;
            report.Unknown += lost.Count;
            report.InsideOther += carved.Count(g => !shas.Contains(g.Sha) && inner.Contains(g.Sha));
            report.Twice += twice;
            report.TwoEnds += carved.GroupBy(g => g.C.Start).Count(g => g.Key >= 0 && g.Select(x => x.Sha).Distinct().Count() > 1);
            report.FalsePass += liars.Count;
            report.SourceChanged += same ? 0 : 1;
            report.Unfinished += whole ? 0 : 1;
            report.QuickSeconds += quickSec;
            report.DeepSeconds += deepSec;
            report.PeakSearch = Math.Max(report.PeakSearch, most - start);
            report.PeakEngine = Math.Max(report.PeakEngine, Math.Max(q.Engine.PeakMemory, d.Engine.PeakMemory));
            report.Notes.AddRange(notes.Select(n => $"{label} [{s.Kind}] {n}"));
        }
    }

    /// <summary>① photorec: PhotoRec만. ② both: 거기에 구조 따라가기를 더한 것.</summary>
    static Task<CarveResult> Deep(RecoveryJob job, string way)
    {
        job.Follow = way switch { "photorec" => false, "both" => true, _ => throw new ArgumentException("way는 photorec이나 both입니다.") };
        return job.DeepAsync(Enum.GetValues<FileKind>());
    }

    static void Print(Report r)
    {
        var a = r.All;
        Console.WriteLine($"### {r.Method} ({r.Set})\n");
        Console.WriteLine($"이미지 {r.Images}개, 넣은 파일 {r.Files}개. 정밀 검색이 내놓은 것 {r.Carved}개.\n");
        void Table(string head, SortedDictionary<string, Tally> map)
        {
            Console.WriteLine($"| {head} | 찾을 수 있는 파일 | 똑같음 | 잘리거나 섞임 | 놓침 | 이름 기록까지 더해 똑같음 / 온전히 남은 파일 | 맞는 것에 통과 | 맞는 것에 의심 |\n|---|---|---|---|---|---|---|---|");
            foreach (var (k, t) in map.Append(new("모두", a)))
                Console.WriteLine($"| {k} | {t.Findable} | {t.Same} | {t.Cut} | {t.Missed} | {t.Both} / {t.Whole} | {t.PassedRight} | {t.SuspectRight} |");
            Console.WriteLine();
        }

        Table("형식", r.Formats);
        Table("상황", r.Scenes);
        Table("무엇", r.Whats);
        Console.WriteLine($"| 정답에 없는 것 | 다른 파일 속의 것 | 두 번 내놓음 | 끝이 다른 둘을 함께 남김 | 거짓 통과 | 원본이 바뀜 | 끝까지 못 감 |\n|---|---|---|---|---|---|---|\n| {r.Unknown} | {r.InsideOther} | {r.Twice} | {r.TwoEnds} | {r.FalsePass} | {r.SourceChanged} | {r.Unfinished} |\n");
        Console.WriteLine($"빠른 검색 {r.QuickSeconds:0.0}초, 정밀 검색 {r.DeepSeconds:0.0}초(이미지마다 잰 시간의 합), 전체 {r.WallSeconds:0}초. 가장 많이 쓴 메모리: 복구냥 쪽 {r.PeakSelf >> 20}MB(채점 도구가 이미지를 만드는 데 쓴 것까지), 찾는 동안 더 쓴 것 {r.PeakSearch >> 20}MB(한 번에 하나씩 채점할 때만 맞음), 엔진 {r.PeakEngine >> 20}MB\n");
    }

    sealed class HashOnly : Stream
    {
        readonly IncrementalHash _h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long _n;
        public string Done() => _n == 0 ? "" : Convert.ToHexStringLower(_h.GetHashAndReset());
        public override void Write(ReadOnlySpan<byte> b)
        {
            _h.AppendData(b);
            _n += b.Length;
        }

        public override void Write(byte[] b, int o, int c) => Write(b.AsSpan(o, c));
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken c = default)
        {
            Write(b.Span);
            return ValueTask.CompletedTask;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _h.Dispose();
            base.Dispose(disposing);
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _n;
        public override long Position { get => _n; set => throw new NotSupportedException(); }
        public override void Flush()
        {
        }

        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
    }
}
