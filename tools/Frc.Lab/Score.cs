using System.Security.Cryptography;
using System.Text.Json;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Lab;

public sealed record Answer(string Rel, long Size, string Sha256, string Role, long BytesPresent, bool Intact, int Fragments, long FirstOffset);
/// <summary>정답(삭제 전 SHA-256)과 견주어 채점한다. SHA-256이 같은 것만 성공이다.</summary>
static class Score
{
    public static List<Answer> Load(string map)
    {
        using var d = JsonDocument.Parse(File.ReadAllText(map));
        return [.. d.RootElement.GetProperty("Files").EnumerateArray().Select(f => new Answer(f.GetProperty("Rel").GetString()!, f.GetProperty("Size").GetInt64(), f.GetProperty("Sha256").GetString()!.ToLowerInvariant(), f.TryGetProperty("Role", out var r) ? r.GetString() ?? "" : "", f.TryGetProperty("BytesPresent", out var b) ? b.GetInt64() : 0, f.TryGetProperty("Intact", out var i) && i.GetBoolean(), f.TryGetProperty("Fragments", out var g) ? g.GetInt32() : 0, f.TryGetProperty("FirstOffset", out var o) && o.ValueKind == JsonValueKind.Number ? o.GetInt64() : -1))];
    }

    /// <summary>FAT32의 짧은 이름은 지울 때 첫 글자가 사라진다. 그래서 첫 글자를 뺀 이름과 크기로 짝을 짓는다.</summary>
    static string Key(string rel, long size) => Path.GetFileName(rel.Replace('/', '\\'))[1..].ToUpperInvariant() + "|" + size;
    public static string HashFile(string f)
    {
        using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    public static Workspace Open(string image, string work)
    {
        if (Directory.Exists(work))
            Directory.Delete(work, true);
        return new Workspace(new WriteGuard(new DiskLocator(), new DeviceCatalog(), SourceRef.Image(image, null)), work);
    }

    /// <summary>
    /// 상황별 점수. "이름으로"는 이름과 크기가 같은 후보 가운데 하나라도 SHA-256이 같으면 맞음이다.
    /// "정밀"은 내용으로 찾은 결과의 SHA-256이 정답에 있는지만 본다. 마지막 칸은 틀린 내용에 "검사 통과"가 붙은 수다.
    /// 끝내는 값은 <see cref = "Bench.Arena.Judge"/>가 정한다. 거짓 통과만이 아니라 원본이 바뀐 것, 끝까지 못 간 것, 정답이 없는 이미지, 기준보다 덜 되살린 것도 실패다.
    /// </summary>
    public static async Task<int> Run(string engineRoot, string vhdDir, string answers, string work, string mode, string? only, string? save = null, string? floor = null)
    {
        using var engines = new EngineCatalog(engineRoot);
        Console.WriteLine("| 이미지 | 지운 파일 | 이름으로: 같음 | 틀림 | 못 찾음 | TSK만 | 사슬 후보 | 정밀: 같음 | 정밀 후보 | 합쳐서 같음 | 맞는 것: 통과 | 의심 | 모름 | 틀린 것: 거짓 통과 | 의심 | 모름 | 원본 그대로 | 초 |\n|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        var clockAll = System.Diagnostics.Stopwatch.StartNew();
        var report = new Bench.Report { Method = mode, Set = only ?? "모두" };
        foreach (string img in Directory.GetFiles(vhdDir).Where(f => Path.GetExtension(f) is ".vhd" or ".img" && (only is null || f.Contains(only))).Order())
        {
            string name = Path.GetFileNameWithoutExtension(img), map = Path.Combine(answers, $"map-{name.Replace("dirlost", "contig")}.json");
            if (!File.Exists(map))
            {
                Console.WriteLine($"| {name} | 정답 없음 |");
                report.Unfinished++;
                report.Notes.Add(name + ": 정답 없음");
                continue;
            }

            string before = HashFile(img);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using (var ws = Open(img, Path.Combine(work, name)))
            using (var src = SourceReader.OpenImage(img))
            {
                var q = await QuickSearch.RunAsync(engines, src, ws, null, default);
                CarveResult? carve = mode.Contains("deep") ? await new PhotoRecEngine(engines).RunAsync(src, ws, [FileKind.Photo, FileKind.Video, FileKind.Document, FileKind.Archive], null, default) : null;
                var ext = new Extractor(engines, src, ws);
                var truth = Load(map);
                var good = truth.Select(t => t.Sha256).ToHashSet();
                var got = new List<(Candidate C, string Sha)>();
                foreach (var c in ws.Store.Many(ws.Store.Ids(new Filter())).Where(c => c.Size > 0))
                {
                    using var ms = new NullHash();
                    await ext.CopyAsync(c, ms, null, default);
                    got.Add((c, ms.Hash()));
                }

                int same = 0, wrong = 0, miss = 0, tsk = 0, both = 0, deep = 0;
                foreach (var a in truth)
                {
                    var named = got.Where(g => !g.C.Carved && Key(g.C.Name, g.C.Size) == Key(a.Rel, a.Size) && (g.C.Marks & (Mark.StartReused | Mark.NameReused)) == 0).ToList();
                    bool ok = named.Any(g => g.Sha == a.Sha256), d = got.Any(g => g.C.Carved && g.Sha == a.Sha256);
                    if (ok)
                        same++;
                    else if (named.Count > 0)
                        wrong++;
                    else
                        miss++;
                    if (named.Any(g => g.C.Engine == Engine.Tsk && g.Sha == a.Sha256))
                        tsk++;
                    if (d)
                        deep++;
                    if (ok || d)
                        both++;
                }

                var state = new int[2, 3];
                if (mode.Contains("check"))
                {
                    var checker = new HackNyang.Frc.Check.Checker(engines, ext, ws);
                    foreach (var g in got.Where(g => g.C.Deleted))
                    {
                        var fresh = ws.Store.Find(g.C.Id)!;
                        await checker.CheckAsync(fresh, true, null, default);
                    }

                    var truthKeys = truth.Select(t => Key(t.Rel, t.Size)).ToHashSet();
                    foreach (var g in got.Where(g => g.C.Deleted))
                    {
                        var c = ws.Store.Find(g.C.Id)!;
                        bool right = good.Contains(g.Sha);
                        if (right || c.Carved || truthKeys.Contains(Key(c.Name, c.Size)))
                            state[right ? 0 : 1, (int)c.Shown]++;
                        if (right && c.Shown == Shown.Suspect && (c.Marks & Mark.OverlapsLive) == 0)
                            Console.WriteLine($"  맞는데 의심: {c.Engine} {c.Name} {c.Reason} {c.RawMessage}");
                    }
                }

                // 정답에 있는 이름인데 내용이 다르거나, 정밀 결과인데 어떤 정답과도 같지 않은 것에 "검사 통과"가 붙으면 거짓 통과다.
                var keys = truth.Select(t => Key(t.Rel, t.Size)).ToHashSet();
                var liars = got.Where(g =>
                {
                    var c = ws.Store.Find(g.C.Id)!;
                    return c.Deleted && c.Shown == Shown.Passed && !good.Contains(g.Sha) && (c.Carved || keys.Contains(Key(c.Name, c.Size)));
                }).ToList();
                string after = HashFile(img);
                Console.WriteLine($"| {name} | {truth.Count} | {same} | {wrong} | {miss} | {tsk} | {q.SecondCandidates} | {(carve is null ? "-" : deep)} | {got.Count(g => g.C.Carved)} | {both} | {state[0, 0]} | {state[0, 1]} | {state[0, 2]} | {liars.Count} | {state[1, 1]} | {state[1, 2]} | {(before == after ? "예" : "아니오!")} | {clock.Elapsed.TotalSeconds:0.0} |");
                foreach (var l in liars)
                    Console.WriteLine($"  거짓 통과: {l.C.Engine} {l.C.Folder}/{l.C.Name} {l.C.Size} {l.Sha[..12]}");
                bool finished = (q.Done || q.NoFileSystem) && carve is null or { End: CarveEnd.Completed };
                if (!finished)
                    Console.WriteLine($"  끝까지 못 감: {q.Message} / {carve?.Message}");
                report.Images++;
                report.Files += truth.Count;
                report.Formats[name] = new Bench.Tally { Findable = truth.Count, Same = same, Cut = wrong, Missed = miss, Whole = truth.Count, Both = both, PassedRight = state[0, 0], SuspectRight = state[0, 1] };
                report.FalsePass += liars.Count;
                report.SourceChanged += before == after ? 0 : 1;
                report.Unfinished += finished ? 0 : 1;
            }
        }

        return Bench.Arena.Finish(report, clockAll.Elapsed.TotalSeconds, save, floor);
    }

    sealed class NullHash : Stream
    {
        readonly IncrementalHash _h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long _n;
        public string Hash() => _n == 0 ? "" : Convert.ToHexStringLower(_h.GetHashAndReset());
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

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _n;

        public override long Position
        {
            get => _n;
            set
            {
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] b, int o, int c) => 0;
        public override long Seek(long o, SeekOrigin s) => 0;
        public override void SetLength(long v)
        {
        }
    }
}
