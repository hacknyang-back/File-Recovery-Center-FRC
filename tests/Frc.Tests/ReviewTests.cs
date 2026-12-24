using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using HackNyang.Frc.Check;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;
/// <summary>2026-12-25 독립 검토에서 나온 문제를 하나씩 되살리는 시험. 고치기 전에는 모두 실패했다. 이야기는 docs/SECURITY.md에 있다.</summary>
public class ReviewTests
{
    static readonly FileKind[] All = Enum.GetValues<FileKind>();
    static void Practise(string path) => Practice.Create(path, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]);
    static RecoveryJob Start(Temp t, string image) => RecoveryJob.Create(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"], JobPlan.ForImage(image, Situation.Deleted, All));
    static Candidate Lost(string name, long at, long size = 4096) => new() { Engine = Engine.Tsk, Name = name, Kind = Kinds.Of(name), Deleted = true, Size = size, Start = at };
    static async Task Settle(RecoveryJob j)
    {
        for (int i = 0; i < 300 && j.Store.Many(j.Store.Ids(new Filter())).Any(c => c.State == CheckState.NotChecked && c.Deleted && c.Size > 0 && Checker.Automatic.Contains(c.Extension)); i++)
            await Task.Delay(100);
    }

    [Fact]
    public void 겹침_표시가_검사보다_먼저_오든_나중에_오든_결론이_같다()
    {
        using var s = new JobStore(":memory:");
        s.Add([(Lost("덮임.jpg", 0), [new(0, 4096)]), (Lost("다툼1.jpg", 8192), [new(8192, 4096)]), (Lost("다툼2.jpg", 8192, 8192), [new(8192, 8192)]), (Lost("다툼.zip", 10240), [new(10240, 512)]), (Lost("혼자.jpg", 40960), [new(40960, 4096)])]);
        s.AddLive([new(2048, 512)]);
        void Pass()
        {
            foreach (var c in s.Many(s.Ids(new Filter())))
                s.SetCheck(c.Id, CheckState.FullPassed, "", "시험", null, c.Name.EndsWith("zip"));
        }

        void Same(string when)
        {
            var got = s.Many(s.Ids(new Filter())).ToDictionary(c => c.Name, c => c.Shown);
            Assert.True(got["덮임.jpg"] == Shown.Suspect, when);
            Assert.True(got["다툼1.jpg"] == Shown.Unknown && got["다툼2.jpg"] == Shown.Unknown, when);
            Assert.True(got["다툼.zip"] == Shown.Passed && got["혼자.jpg"] == Shown.Passed, when); // 확인 값이 맞으면 다툼에서 이긴 쪽이다
        }

        Pass();
        TskEngine.MarkOverlaps(s, Engine.Tsk);
        Same("검사가 먼저");
        Pass();
        Same("표시가 먼저");
    }

    [EngineFact]
    public async Task 빠른_검색이_자리_표시를_마칠_때까지_결과를_검사하지_않는다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        await using var j = Start(t, t["p.img"]);
        var q = j.QuickAsync();
        Assert.NotNull(j.SourceBlocked);
        await q;
        Assert.Null(j.SourceBlocked);
    }

    [Theory, InlineData(EngineEnd.Crashed), InlineData(EngineEnd.TimedOut), InlineData(EngineEnd.Stalled), InlineData(EngineEnd.OutOfMemory)]
    public void 엔진이_죽은_것을_파일시스템이_없다고_말하지_않는다(EngineEnd end)
    {
        var q = new QuickResult(new EngineResult(end, 5, TimeSpan.Zero, "", 0, 0), [], 0, 0);
        Assert.False(q.NoFileSystem);
        Assert.DoesNotContain("파일시스템을 찾지 못했습니다", q.Message);
        Assert.Contains("끝까지 가지 못했습니다", q.Message);
    }

    sealed class On<T>(Action<T> a) : IProgress<T>
    {
        public void Report(T v) => a(v);
    }

    [EngineFact]
    public async Task 빠른_검색을_어느_때_멈춰도_어중간한_목록이_남지_않고_다시_할_수_있다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        using (var src = SourceReader.OpenImage(t["p.img"]))
        using (var ws = Lab.Workspace(t["p.img"], t["w0"]))
        {
            using var stop = new CancellationTokenSource();
            var r = await QuickSearch.RunAsync(Lab.Engines, src, ws, new On<long>(_ => stop.Cancel()), stop.Token); // 목록을 옮겨 적는 도중에 멈춘다
            Assert.Equal(EngineEnd.Cancelled, r.Engine.End);
            Assert.Equal(0, ws.Store.Count());
            Assert.Empty(ws.Store.LiveExtents());
        }

        await using var j = Start(t, t["p.img"]);
        var q = j.QuickAsync();
        j.StopSearch();
        Assert.Equal(EngineEnd.Cancelled, (await q).Engine.End);
        Assert.False(j.QuickDone);
        Assert.Equal(5, (await j.QuickAsync()).Found);
        Assert.True(j.QuickDone);
        Assert.Equal(6, j.Store.Count());
        await Assert.ThrowsAsync<InvalidOperationException>(j.QuickAsync);
    }

    [Fact]
    public void 지운_번호를_다시_쓰지_않는다()
    {
        using var s = new JobStore(":memory:");
        var a = Lost("a.jpg", -1);
        a.Engine = Engine.PhotoRec;
        s.Add([(a, [])]);
        long first = a.Id;
        s.Remove(Engine.PhotoRec);
        s.Add([(a, [])]);
        Assert.True(a.Id > first);
    }

    [Fact]
    public void 열_수_없는_목록_파일을_붙잡고_있지_않는다()
    {
        using var t = new Temp();
        using (var s = new JobStore(t["job.db"]))
            s.Set("schema", "99");
        Assert.Throws<IOException>(() => new JobStore(t["job.db"]));
        File.Delete(t["job.db"]);
        File.WriteAllText(t["x.db"], new string('x', 9000));
        Assert.Throws<SqliteException>(() => new JobStore(t["x.db"]));
        File.Delete(t["x.db"]);
    }

    static List<string> Watching(string dir, Action a)
    {
        var seen = new List<string>();
        using var w = new FileSystemWatcher(dir) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
        void Add(string s)
        {
            lock (seen)
                seen.Add(s);
        }

        w.Created += (_, e) => Add("만듦 " + e.Name);
        w.Changed += (_, e) =>
        {
            if (!Directory.Exists(e.FullPath)) // 폴더를 읽기만 해도 "바뀜"이 올 때가 있다. 파일이 생기거나 바뀌는 것만 본다
                Add("고침 " + e.Name);
        };
        w.Deleted += (_, e) => Add("지움 " + e.Name);
        w.EnableRaisingEvents = true;
        Thread.Sleep(400); // 앞서 폴더를 만든 일이 늦게 알려지는 것은 흘려보낸다
        lock (seen)
            seen.Clear();
        a();
        Thread.Sleep(400);
        lock (seen)
            return [.. seen.Distinct()];
    }

    [EngineFact]
    public async Task 작업_목록을_보거나_막힌_작업을_열어_봐도_그_폴더에_쓰지_않는다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        Directory.CreateDirectory(t["shelf"]);
        var usb = FakeDevices.Usb(91);
        var plan = JobPlan.ForImage(t["p.img"], Situation.Deleted, All) with { ImagePath = null, Method = Method.Preserve, BlockKey = usb.BlockKey, Fingerprint = usb.Fingerprint, DiskNumber = 91 };
        var devices = new FakeDevices(usb, FakeDevices.Usb(92, "S2"));
        int disk = 92;
        var where = new FakeLocator(p => FakeLocator.On(disk, p));
        await using (RecoveryJob.Create(Lab.Engines, where, devices, t[@"shelf\a"], plan))
        {
        }

        Directory.CreateDirectory(t[@"shelf\남의 폴더"]);
        using (var db = new Sqlite(t[@"shelf\남의 폴더\job.db"]))
            db.Run("CREATE TABLE mine(x)");
        Directory.CreateDirectory(t[@"shelf\글"]);
        File.WriteAllText(t[@"shelf\글\job.db"], "데이터베이스가 아님");
        List<ShelfItem> list = [];
        Assert.Empty(Watching(t["shelf"], () => list = JobShelf.List([t["shelf"]])));
        Assert.Equal("a", Path.GetFileName(Assert.Single(list, i => i.Problem is null).Folder));
        foreach (string foreign in new[] { @"shelf\남의 폴더", @"shelf\글" })
        {
            Directory.CreateDirectory(t[foreign + @"\cache"]);
            File.WriteAllText(t[foreign + @"\cache\내 것.txt"], "x");
            Assert.Throws<IOException>(() => JobShelf.Delete(t[foreign])); // 우리 작업인지 모르면 지우지 않는다
            Assert.True(File.Exists(t[foreign + @"\cache\내 것.txt"]));
        }

        disk = 91; // 이제 작업 폴더가 원본과 같은 디스크에 있다
        Assert.Empty(Watching(t["shelf"], () => Assert.Throws<GuardException>(() => RecoveryJob.Open(Lab.Engines, where, devices, t[@"shelf\a"]))));
    }

    [Fact]
    public void 목록에_없거나_정체를_모르는_디스크에는_쓰지_않는다()
    {
        var usb = FakeDevices.Usb(3);
        Verdict Ask(int on, params DiskInfo[] listed) => new WriteGuard(new FakeLocator(p => FakeLocator.On(on, p)), new FakeDevices([usb, .. listed]), SourceRef.Device(usb, null)).Check(@"D:\x");
        Assert.True(Ask(5, FakeDevices.Usb(5, "S5")).Ok);
        Assert.Equal(Deny.Undeterminable, Ask(5).Deny);
        Assert.Equal(Deny.Undeterminable, Ask(5, FakeDevices.Usb(5, "S5") with { Size = 0 }).Deny);
        Assert.Equal(Deny.Undeterminable, Ask(5, FakeDevices.Usb(5, "") with { Model = DiskInfo.NoModel, Bus = BusType.Unknown }).Deny);
        Assert.Equal(DeviceText.Block.Undeterminable, DeviceText.Judge(usb with { Size = 0 }, null).Why);
    }

    [EngineFact]
    public async Task 작업_폴더_안에는_저장하지_않는다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        await using var j = Start(t, t["p.img"]);
        await j.QuickAsync();
        long sea = j.Store.Ids(new Filter { Text = "바다" })[0];
        Temp.Junction(t["돌아가는 길"], j.Ws.Path);
        foreach (string where in new[] { j.Ws.Path, Path.Combine(j.Ws.Path, "cache", "내 사진"), t[@"돌아가는 길\stage"] })
        {
            Assert.Equal(Deny.WorkFolder, j.Ws.CheckSave(where).Deny);
            Assert.Equal(Deny.WorkFolder, (await Assert.ThrowsAsync<GuardException>(() => j.SaveAsync(where, [sea], new SaveOptions(), null, default))).Verdict.Deny);
        }

        Directory.Delete(t["돌아가는 길"]);
        Assert.True(j.Ws.CheckSave(t["out"]).Ok);
        // 저장 폴더가 작업 폴더의 윗폴더이고, 파일의 원래 폴더 이름이 하필 작업 폴더와 같을 때
        var c = Lost("a.txt", 0, 512);
        c.Folder = "w/stage";
        j.Store.Add([(c, [new(0, 512)])]);
        var r = await j.SaveAsync(t.Path, [c.Id], new SaveOptions(), null, default);
        Assert.Equal("a.txt", Assert.Single(r.Items).Relative);
    }

    [EngineFact]
    public async Task 장치에서_읽지_못한_자리가_든_파일을_알려_준다()
    {
        using var t = new Temp();
        // 첫머리만 보는 형식이라, 가운데가 비어도 내용 검사로는 알 수 없다.
        byte[] wav = Samples.Bytes(400_000, 5);
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        new byte[] { 16, 0, 0, 0, 1, 0, 2, 0, 0x44, 0xAC, 0, 0, 0x10, 0xB1, 2, 0, 4, 0, 16, 0 }.CopyTo(wav, 16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), wav.Length - 44);
        using (var f = new ImageForge(t["p.img"], ForgeFs.Fat32))
        {
            f.Write("먼저.jpg", Samples.Jpeg(1));
            f.Write("노래.wav", wav);
            f.Delete("노래.wav");
        }

        byte[] data = File.ReadAllBytes(t["p.img"]);
        long at = data.AsSpan().IndexOf(wav.AsSpan(200_000, 512));
        var usb = FakeDevices.Usb(91);
        var plan = new JobPlan(Situation.Deleted, Method.Preserve, "시험 USB", data.Length, All) { BlockKey = usb.BlockKey, Fingerprint = usb.Fingerprint, DiskNumber = 91 };
        await using var k = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(92, p)), new FakeDevices(usb, FakeDevices.Usb(92, "S2")), t["w2"], plan);
        var copied = await k.CopyAsync(new BlockWalk((o, m) =>
        {
            if (o <= at && at < o + m.Length)
                throw new IOException("읽기 오류", unchecked((int)0x80070017));
            data.AsMemory((int)o, m.Length).CopyTo(m);
            return m.Length;
        }, data.Length));
        var bad = Assert.Single(copied.Bad);
        await k.QuickAsync();
        await Settle(k);
        var song = k.Store.Many(k.Store.Ids(new Filter())).Single(c => c.Name == "노래.wav");
        Assert.Equal(Shown.Suspect, song.Shown);
        Assert.Contains("읽지 못한", song.Reason);
        await k.DeepAsync(All);
        await Settle(k);
        var hit = k.Store.Many(k.Store.Ids(new Filter())).Where(c => c.Size > 0 && k.Store.Extents(c.Id).Any(x => x.Start < bad.Start + bad.Length && bad.Start < x.Start + x.Length)).ToList();
        Assert.Contains(hit, c => c.Engine == Engine.PhotoRec);
        Assert.All(hit, c => Assert.True(c.Shown == Shown.Suspect && c.Reason!.Contains("읽지 못한"), $"{c.Engine} {c.Name} {c.Shown} {c.Reason}"));
    }

    sealed class Stuck : IBlockWalk
    {
        public readonly ManualResetEventSlim Gate = new();
        public long Length => 10 << 20;

        public int Next(byte[] b, List<Extent> bad)
        {
            Gate.Wait();
            return 0;
        }

        public void Dispose() => Gate.Set();
    }

    [Fact]
    public async Task 장치가_대답하지_않아도_복사를_취소할_수_있다()
    {
        using var t = new Temp();
        using var ws = Lab.Workspace(t["없음.img"], t["w"]);
        using var walk = new Stuck();
        using var stop = new CancellationTokenSource(300);
        var copy = Imager.CopyAsync(walk, ws, null, stop.Token, 0);
        bool ended = await Task.WhenAny(copy, Task.Delay(5000)) == copy;
        walk.Gate.Set();
        Assert.True(ended);
        Assert.Equal(ImageEnd.Cancelled, (await copy).End);
        Assert.False(File.Exists(ws.Full(Imager.FileName)));
    }

    [Fact]
    public void 정밀_검색의_기록에서_읽기_오류를_알아본다()
    {
        const long sectors = 1000;
        string Line(long at, int n = 8) => $"file_win32_pread(3,{n},buffer,{at}(0/12/3)) read err: Partial read\n";
        Assert.False(PhotoRecEngine.LostReads("photorec 7.2\nPass 1\n", sectors));
        Assert.True(PhotoRecEngine.LostReads("Pass 1\n" + Line(200), sectors));
        Assert.True(PhotoRecEngine.LostReads($"file_pread(3,8,buffer,10(0/0/11)) lseek err Input/output error\n", sectors));
        Assert.False(PhotoRecEngine.LostReads(Line(996), sectors)); // 장치 끝을 넘겨 읽은 마지막 조각
    }

    // ── 검사기 ──
    static byte[] Pdf(params (string Head, byte[] Body)[] objects)
    {
        var m = new MemoryStream();
        void W(string s) => m.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.7\n");
        var at = new List<long>();
        for (int i = 0; i < objects.Length; i++)
        {
            at.Add(m.Position);
            var (head, body) = objects[i];
            if (body.Length == 0)
                W($"{i + 1} 0 obj\n{head}\nendobj\n");
            else
            {
                W($"{i + 1} 0 obj\n<<{head}/Length {body.Length}>>\nstream\n");
                m.Write(body);
                W("\nendstream\nendobj\n");
            }
        }

        long x = m.Position;
        W($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n" + string.Concat(at.Select(a => $"{a:D10} 00000 n \n")) + $"trailer\n<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{x}\n%%EOF\n");
        return m.ToArray();
    }

    static byte[] Zlib(byte[] b)
    {
        var m = new MemoryStream();
        using (var z = new ZLibStream(m, CompressionLevel.SmallestSize, true))
            z.Write(b);
        return m.ToArray();
    }

    [Fact]
    public void 사진이_든_PDF는_통과해도_확인_값이_맞았다고_하지_않는다()
    {
        byte[] text = Zlib(Encoding.ASCII.GetBytes("BT /F1 12 Tf (hello) Tj ET"));
        CheckResult Run(bool photo) => PdfCheck.Run(Pdf(("<</Type/Catalog/Pages 2 0 R>>", []), ("<</Type/Pages/Kids[3 0 R]/Count 1>>", []), ("<</Type/Page/Parent 2 0 R/Contents 4 0 R>>", []), ("/Filter/FlateDecode", text), photo ? ("/Type/XObject/Subtype/Image/Filter/DCTDecode", Samples.Jpeg(1)) : ("/Filter/FlateDecode", text)), default);
        Assert.Equal((CheckState.FullPassed, true), (Run(false).State, Run(false).Checksum));
        Assert.Equal((CheckState.FullPassed, false), (Run(true).State, Run(true).Checksum));
    }

    [Fact]
    public void 일부러_복잡하게_만든_PDF에_오래_매달리지_않는다()
    {
        // 조각 묶음의 목차가 모두 같은 큰 배열을 가리킨다. 작은 파일이 읽을 값은 1억 개가 넘는다.
        const int refs = 4000, items = 40_000;
        string head = string.Concat(Enumerable.Range(0, refs).Select(i => $"{i + 10} 0 "));
        byte[] body = Encoding.ASCII.GetBytes(head + "[" + string.Concat(Enumerable.Repeat("0 ", items)) + "]");
        byte[] pdf = Pdf(("<</Type/Catalog/Pages 2 0 R>>", []), ("<</Type/Pages/Kids[]/Count 0>>", []), ($"/Type/ObjStm/N {refs}/First {head.Length}/Filter/FlateDecode", Zlib(body)));
        Assert.True(pdf.Length < 100_000);
        using var stop = new CancellationTokenSource(200);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Assert.NotEqual(CheckState.FullPassed, PdfCheck.Run(pdf, stop.Token).State);
        }
        catch (OperationCanceledException)
        {
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"취소까지 {clock.Elapsed}");
        clock.Restart();
        Assert.NotEqual(CheckState.FullPassed, PdfCheck.Run(pdf, default).State);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"끝까지 {clock.Elapsed}");
    }

    [Fact]
    public void 사진_검사도_취소할_수_있다()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => JpegCheck.Run(Samples.Jpeg(1, 1200, 900), stop.Token));
    }

    [Fact]
    public void 빙글빙글_도는_exFAT_사슬을_끝없이_따라가지_않는다()
    {
        using var t = new Temp();
        const int clusters = 3000;
        byte[] b = new byte[2 << 20];
        "EXFAT   "u8.CopyTo(b.AsSpan(3));
        void U32(int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
        U32(80, 8); // FAT가 시작하는 섹터
        U32(84, 24);
        U32(88, 64); // 내용이 시작하는 섹터
        U32(92, clusters);
        b[108] = 9;
        b[110] = 1;
        void Fat(uint c, uint next) => U32(8 * 512 + (int)c * 4, next);
        Fat(2, 4);
        Fat(4, 6);
        Fat(6, 4);
        File.WriteAllBytes(t["e.img"], b);
        using var src = SourceReader.OpenImage(t["e.img"]);
        using var s = new JobStore(":memory:");
        s.Add([(Lost("a.bin", 64 * 512, 4_000_000_000), [new(64 * 512, 512)])]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, ExFatChain.AddCandidates(src, s, new Partition(0, b.Length, 0x0A, 512), default));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 4 << 20, "메모리를 너무 많이 쓴다");
    }

    [Fact]
    public async Task 아주_큰_파일도_비어_있으면_비었다고_말한다()
    {
        using var t = new Temp();
        long size = Checker.InMemory + (1 << 20);
        using (var f = File.Create(t["big.img"]))
        {
            f.SetLength(size * 2);
            f.Position = size;
            f.Write("RIFF\0\0\0\0AVI "u8);
        }

        using var ws = Lab.Workspace(t["big.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["big.img"]);
        var check = new Checker(null!, new Extractor(null!, src, ws), ws);
        Candidate empty = Lost("빈 영상.avi", 0, size), head = Lost("머리만.avi", size, size), nowhere = Lost("자리 모름.avi", -1, size), short_ = Lost("반쪽.avi", 0, size);
        ws.Store.Add([(empty, [new(0, size)]), (head, [new(size, size)]), (nowhere, []), (short_, [new(0, size / 2)])]);
        foreach (var c in new[] { empty, head, nowhere, short_ })
            await check.CheckAsync(c, false, null, default);
        Candidate Now(Candidate c) => ws.Store.Find(c.Id)!;
        Assert.Equal(Shown.Suspect, Now(empty).Shown);
        Assert.Contains("비어", Now(empty).Reason);
        Assert.Equal(CheckState.FormatOnly, Now(head).State);
        Assert.Equal(CheckState.CannotCheck, Now(nowhere).State); // 아무것도 읽지 않았으면 종류를 확인했다고 하지 않는다
        Assert.Equal(CheckState.CannotCheck, Now(short_).State);
    }

    // ── 저장 ──
    [Fact]
    public async Task 저장한_실행_파일도_원래_날짜를_지키고_다시_읽을_때는_장치에서_읽는다()
    {
        using var t = new Temp();
        File.WriteAllBytes(t["s.img"], new byte[4096]);
        using var ws = Lab.Workspace(t["s.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["s.img"]);
        Directory.CreateDirectory(Path.Combine(ws.Path, "stage", "0"));
        var when = new DateTime(2020, 1, 2, 3, 4, 6);
        var list = new List<(Candidate, IReadOnlyList<Extent>)>();
        foreach (int n in new[] { 1, 4096, 5_000_123 })
        {
            File.WriteAllBytes(Path.Combine(ws.Path, "stage", "0", n + ".dat"), Samples.Bytes(n, n));
            list.Add((new Candidate { Engine = Engine.PhotoRec, Name = n + ".exe", NameState = NameState.Guessed, Deleted = true, Size = n, Modified = when, Stage = $@"stage\0\{n}.dat", Marks = Mark.Risky }, []));
        }

        ws.Store.Add(list);
        var r = await new Saver(new Extractor(null!, src, ws), ws).SaveAsync(t["out"], [.. list.Select(x => x.Item1.Id)], new SaveOptions(), null, default);
        Assert.Equal(3, r.Items.Count(i => i.Relative is not null));
        foreach (var i in r.Items)
        {
            string f = Path.Combine(r.Folder, i.Relative!);
            Assert.True(i.Risky);
            Assert.Contains("ZoneId=3", File.ReadAllText(f + ":Zone.Identifier"));
            Assert.Equal(when, File.GetLastWriteTime(f));
            Assert.Equal(Lab.ShaFile(f), Saver.HashOnDisk(f, default));
        }
    }

    [EngineFact]
    public async Task 저장하는_중에_작업을_닫으면_기다렸다가_깨끗이_멈춘다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        var j = Start(t, t["p.img"]);
        await j.QuickAsync();
        await Settle(j);
        var ids = j.Store.Ids(new Filter { DeletedOnly = true });
        Assert.Equal(SaveEnd.Completed, (await j.SaveAsync(t["처음"], ids, new SaveOptions(), null, default)).End);
        Assert.True(j.SuggestDelete);
        using var first = new ManualResetEventSlim();
        var saving = j.SaveAsync(t["out"], ids, new SaveOptions(), new On<SaveProgress>(_ =>
        {
            first.Set();
            Thread.Sleep(150);
        }), default);
        Assert.True(first.Wait(5000));
        Assert.True(j.Saving);
        Assert.False(j.SuggestDelete); // 앞서 다 저장했더라도 지금 저장이 끝나기 전에는 지우기를 권하지 않는다
        await Assert.ThrowsAsync<InvalidOperationException>(() => j.SaveAsync(t["둘"], ids, new SaveOptions(), null, default));
        await j.DisposeAsync();
        var r = await saving.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(SaveEnd.Cancelled, r.End);
        Assert.Empty(Directory.EnumerateFiles(t["out"], "~*", SearchOption.AllDirectories));
        Assert.Equal(r.Items.Count(i => i.Relative is not null), Directory.EnumerateFiles(t["out"], "*", SearchOption.AllDirectories).Count());
        await using var k = RecoveryJob.Open(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"]);
        Assert.False(k.SuggestDelete);
    }

    [EngineFact]
    public async Task 새로_검색하면_앞서_다_저장했다는_표시를_지운다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        await using var j = Start(t, t["p.img"]);
        await j.QuickAsync();
        await j.SaveAsync(t["out"], j.Store.Ids(new Filter { DeletedOnly = true }), new SaveOptions(), null, default);
        Assert.True(j.SuggestDelete);
        await j.DeepAsync(All);
        Assert.False(j.SuggestDelete);
    }
}
