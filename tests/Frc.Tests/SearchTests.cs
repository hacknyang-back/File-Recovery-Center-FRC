using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

public class SearchTests
{
    static async Task<List<Candidate>> Quick(string image, Workspace ws, SourceReader src)
    {
        await QuickSearch.RunAsync(Lab.Engines, src, ws, null, default);
        return ws.Store.Many(ws.Store.Ids(new Filter()));
    }

    [EngineFact]
    public async Task 지운_파일을_원래_이름과_내용으로_찾고_이미지는_그대로다()
    {
        foreach (var fs in new[]
        {
            ForgeFs.Fat32,
            ForgeFs.ExFat
        }

        )
        {
            using var t = new Temp();
            string img = t["사진 카드, 1.img"]; // 한글, 공백, 쉼표가 든 경로
            byte[] a = Samples.Jpeg(1), b = Samples.Docx(), keep = Samples.Png(3);
            using (var f = new ImageForge(img, fs))
            {
                f.Write(@"DCIM\100CANON\IMG_0001.JPG", a);
                f.Write(@"문서\졸업 논문 최종 😀.docx", b);
                f.Write(@"DCIM\keep.png", keep);
                f.Delete(@"DCIM\100CANON\IMG_0001.JPG");
                f.Delete(@"문서\졸업 논문 최종 😀.docx");
            }

            string before = Lab.ShaFile(img);
            using var ws = Lab.Workspace(img, t["작업 폴더"]);
            using var src = SourceReader.OpenImage(img);
            var all = await Quick(img, ws, src);
            var x = new Extractor(Lab.Engines, src, ws);
            Assert.True(all.Count == 3, string.Join(", ", all.Select(c => $"{c.Engine} {c.Folder}/{c.Name} {c.Size}")));
            var photo = all.Single(c => c.Name.EndsWith("G_0001.JPG"));
            var doc = all.Single(c => c.Name == "졸업 논문 최종 😀.docx");
            var live = all.Single(c => c.Name == "keep.png");
            Assert.Equal(fs == ForgeFs.Fat32 ? "_MG_0001.JPG" : "IMG_0001.JPG", photo.Name);
            Assert.True(photo.Deleted && doc.Deleted && !live.Deleted);
            Assert.Equal("문서", doc.Folder);
            Assert.Equal(NameState.Guessed, doc.NameState);
            Assert.Equal(FileKind.Document, doc.Kind);
            Assert.Equal(Lab.Sha(a), Lab.Sha(await Lab.Read(x, photo)));
            Assert.Equal(Lab.Sha(b), Lab.Sha(await Lab.Read(x, doc)));
            Assert.All(all, c => Assert.Equal(Shown.Unknown, c.Shown)); // 검사하기 전에는 아무것도 통과가 아니다
            Assert.Equal(before, Lab.ShaFile(img));
        }
    }

    [EngineFact]
    public async Task 조각난_exFAT는_두_후보를_모두_남기고_합치지_않는다()
    {
        using var t = new Temp();
        byte[] a = Samples.Bytes(60_000, 5);
        using (var f = new ImageForge(t["e.img"], ForgeFs.ExFat))
        {
            f.Write("movie.bin", a, fragments: 4, gap: 7);
            f.Delete("movie.bin");
        }

        using var ws = Lab.Workspace(t["e.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["e.img"]);
        var all = await Quick(t["e.img"], ws, src);
        var x = new Extractor(Lab.Engines, src, ws);
        var tsk = all.Single(c => c.Engine == Engine.Tsk);
        var chain = all.Single(c => c.Engine == Engine.ExFatChain);
        Assert.NotEqual(Lab.Sha(a), Lab.Sha(await Lab.Read(x, tsk)));
        Assert.Equal(Lab.Sha(a), Lab.Sha(await Lab.Read(x, chain)));
        Assert.True(tsk.Group > 0 && tsk.Group == chain.Group && tsk.GroupSize == 2);
        Assert.True(tsk.Marks.HasFlag(Mark.ChainFound));
        Assert.Equal(chain.Id, ws.Store.Related(tsk).Single().Id);
    }

    [EngineFact]
    public async Task 덮어써진_파일은_이름이_맞아도_손상_의심이다()
    {
        foreach (var fs in new[]
        {
            ForgeFs.Fat32,
            ForgeFs.ExFat
        }

        )
        {
            using var t = new Temp();
            using (var f = new ImageForge(t["o.img"], fs))
            {
                f.Write("lost.bin", Samples.Bytes(40_000, 1));
                f.Write("part.bin", Samples.Bytes(40_000, 2));
                f.Delete("lost.bin");
                f.Delete("part.bin");
                f.Write("new.bin", Samples.Bytes(50_000, 3), reuse: true);
            }

            using var ws = Lab.Workspace(t["o.img"], t["w"]);
            using var src = SourceReader.OpenImage(t["o.img"]);
            var all = await Quick(t["o.img"], ws, src);
            Assert.All(all.Where(c => c.Deleted), c => Assert.Equal(Shown.Suspect, c.Shown));
            Assert.Equal(2, all.Count(c => c.Deleted && c.Engine == Engine.Tsk));
        }
    }

    [EngineFact]
    public async Task 자리로_바로_읽은_것과_icat이_꺼낸_것이_같다()
    {
        using var t = new Temp();
        using (var f = new ImageForge(t["i.img"], ForgeFs.Fat32))
        {
            for (int i = 0; i < 6; i++)
            {
                f.Write($"f{i}.bin", Samples.Bytes(9_000 * (i + 1), i));
                f.Write($"g{i}.bin", Samples.Bytes(700, i));
            }

            for (int i = 0; i < 6; i++)
                f.Delete($"f{i}.bin");
        }

        using var ws = Lab.Workspace(t["i.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["i.img"]);
        var x = new Extractor(Lab.Engines, src, ws);
        int n = 0;
        foreach (var c in await Quick(t["i.img"], ws, src))
        {
            using var m = new MemoryStream();
            var r = await x.IcatAsync(c, m, null, default);
            Assert.True(r.Complete);
            Assert.Equal(r.Sha256, Lab.Sha(await Lab.Read(x, c)));
            n++;
        }

        Assert.Equal(12, n);
    }

    [EngineFact]
    public async Task 폴더를_벗어나려는_이름은_저장할_때_이름_조각이_된다()
    {
        using var t = new Temp();
        using (var f = new ImageForge(t["n.img"], ForgeFs.ExFat))
        {
            f.Write("../../evil.txt", Samples.Bytes(900, 1));
            f.Write("con.jpg", Samples.Bytes(900, 2));
            f.Write("a:b|c.jpg", Samples.Bytes(900, 3));
            f.Write("cod\u202Egpj.exe", Samples.Bytes(900, 4));
            foreach (string n in new[]
            {
                "../../evil.txt",
                "con.jpg",
                "a:b|c.jpg",
                "cod\u202Egpj.exe"
            }

            )
                f.Delete(n);
        }

        using var ws = Lab.Workspace(t["n.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["n.img"]);
        var all = await Quick(t["n.img"], ws, src);
        Assert.Equal(4, all.Count(c => c.Deleted));
        foreach (var c in all)
        {
            string rel = SafeNames.Relative(t["save"], c.Folder, c.Name);
            string full = Path.GetFullPath(Path.Combine(t["save"], rel));
            Assert.StartsWith(t["save"] + "\\", full);
            Assert.False(rel.Contains((char)0x202E) || rel.Contains(':'), rel);
        }

        Assert.Contains(all, c => c.Name.EndsWith(".exe"));
        Assert.All(all, c => Assert.Equal(SafeNames.IsRisky(c.Name), c.Marks.HasFlag(Mark.Risky)));
    }

    [EngineFact]
    public async Task 깨진_이미지에서도_죽지_않는다()
    {
        using var t = new Temp();
        using (var f = new ImageForge(t["ok.img"], ForgeFs.ExFat))
            for (int i = 0; i < 40; i++)
            {
                f.Write($@"d{i % 5}\f{i}.bin", Samples.Bytes(3000 + i * 97, i), 2);
                if (i % 2 == 0)
                    f.Delete($@"d{i % 5}\f{i}.bin");
            }

        byte[] ok = File.ReadAllBytes(t["ok.img"]);
        for (int k = 0; k < 6; k++)
        {
            byte[] b = (byte[])ok.Clone();
            var r = new Random(k);
            if (k == 5)
                b = b[..(b.Length / 3)]; // 잘린 이미지
            else
                for (int i = 0; i < 3000; i++)
                    b[(k == 0 ? 512 : 65536 + 512) + r.Next(600_000)] = (byte)r.Next(256);
            string img = t[$"bad{k}.img"];
            File.WriteAllBytes(img, b);
            using var ws = Lab.Workspace(img, t[$"w{k}"]);
            using var src = SourceReader.OpenImage(img);
            var x = new Extractor(Lab.Engines, src, ws);
            foreach (var c in await Quick(img, ws, src))
                if (c.Size < 1 << 24)
                    await Lab.Read(x, c);
            Assert.Equal(Lab.Sha(b), Lab.ShaFile(img));
        }
    }

    [EngineFact]
    public async Task 파일시스템이_없으면_없다고_말한다()
    {
        using var t = new Temp();
        File.WriteAllBytes(t["zero.img"], new byte[1 << 20]);
        using var ws = Lab.Workspace(t["zero.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["zero.img"]);
        var q = await QuickSearch.RunAsync(Lab.Engines, src, ws, null, default);
        Assert.True(q.NoFileSystem);
        Assert.Equal(0, q.Found);
        Assert.Contains("찾지 못했습니다", q.Message);
    }

    [Fact]
    public void 엔진이_만든_DB도_믿지_않는다()
    {
        using var t = new Temp();
        File.WriteAllBytes(t["s.img"], new byte[1 << 20]);
        using var src = SourceReader.OpenImage(t["s.img"]);
        using var store = new JobStore(t["job.db"]);
        using (var db = new Sqlite(t["view.db"]))
        {
            db.Run("CREATE TABLE real(x)");
            db.Run("CREATE VIEW tsk_files AS SELECT 1 AS name FROM real");
            db.Run("CREATE TABLE tsk_image_info(x)");
            db.Run("INSERT INTO tsk_image_info VALUES(1)");
            db.Run("CREATE TABLE tsk_fs_info(x)");
            db.Run("CREATE TABLE tsk_file_layout(x)");
        }

        Assert.Null(TskEngine.Import(t["view.db"], src, store, null, default).Item1);
        Assert.Empty(TskEngine.Validate([new Extent(0, 512), new Extent(1 << 20, 1)], 1 << 20));
        Assert.Empty(TskEngine.Validate([new Extent(-5, 10)], 100));
        Assert.Empty(TskEngine.Validate([new Extent(8, long.MaxValue)], 100));
        Assert.Equal([new Extent(0, 1024)], TskEngine.Validate([new Extent(0, 512), new Extent(512, 512)], 4096));
    }

    [Fact]
    public void 읽을_수_없는_이미지_형식은_까닭을_말하며_거절한다()
    {
        using var t = new Temp();
        byte[] b = new byte[4096];
        void Head(string name, string head)
        {
            var c = (byte[])b.Clone();
            System.Text.Encoding.Latin1.GetBytes(head).CopyTo(c, 0);
            File.WriteAllBytes(t[name], c);
        }

        Head("a.vhdx", "vhdxfile");
        Head("b.vhd", "conectix");
        Head("c.e01", "EVF\x09");
        Head("d.vmdk", "KDMV");
        Head("e.zip", "PK\x03\x04");
        foreach (string f in new[]
        {
            "a.vhdx",
            "b.vhd",
            "c.e01",
            "d.vmdk",
            "e.zip"
        }

        )
            Assert.Throws<UnsupportedImageException>(() => SourceReader.OpenImage(t[f]));
        Assert.Throws<UnsupportedImageException>(() => SourceReader.OpenImage(@"\\.\PhysicalDrive0"));
        var fixedVhd = new byte[4096 + 512];
        System.Text.Encoding.Latin1.GetBytes("conectix").CopyTo(fixedVhd, 4096);
        File.WriteAllBytes(t["f.vhd"], fixedVhd);
        using var r = SourceReader.OpenImage(t["f.vhd"]);
        Assert.Equal(4096, r.Length);
        Assert.Throws<IOException>(() => new FileStream(t["f.vhd"], FileMode.Open, FileAccess.Write, FileShare.ReadWrite)); // 여는 동안 아무도 쓰지 못한다
    }
}

public class CarveTests
{
    static (byte[][] Files, string Image) Card(Temp t, int n = 12)
    {
        var files = Enumerable.Range(0, n).Select(i => i % 3 == 0 ? Samples.Png(i) : Samples.Jpeg(i)).ToArray();
        using var f = new ImageForge(t["card.img"], ForgeFs.Fat32);
        for (int i = 0; i < n; i++)
            f.Write($"P{i}.{(i % 3 == 0 ? "PNG" : "JPG")}", files[i]);
        for (int i = 0; i < n; i++)
            if (i != 1)
                f.Delete($"P{i}.{(i % 3 == 0 ? "PNG" : "JPG")}");
        return (files, t["card.img"]);
    }

    [EngineFact]
    public async Task 이름_없이도_내용으로_찾고_지금_있는_파일은_따로_표시한다()
    {
        using var t = new Temp();
        var (files, img) = Card(t);
        string before = Lab.ShaFile(img);
        using var ws = Lab.Workspace(img, t["작업"]);
        using var src = SourceReader.OpenImage(img);
        await QuickSearch.RunAsync(Lab.Engines, src, ws, null, default);
        var r = await new PhotoRecEngine(Lab.Engines).RunAsync(src, ws, [FileKind.Photo], null, default);
        Assert.Equal(CarveEnd.Completed, r.End);
        Assert.Equal(0, r.NotPublished);
        var x = new Extractor(Lab.Engines, src, ws);
        var carved = ws.Store.Many(ws.Store.Ids(new Filter())).Where(c => c.Engine == Engine.PhotoRec).ToList();
        Assert.Equal(files.Length, carved.Count);
        var shas = files.Select(Lab.Sha).ToHashSet();
        foreach (var c in carved)
        {
            Assert.Contains(Lab.Sha(await Lab.Read(x, c)), shas);
            Assert.Equal(NameState.None, c.NameState);
            Assert.Equal(Shown.Unknown, c.Shown);
        }

        var live = Assert.Single(carved, c => !c.Deleted);
        Assert.True(live.Marks.HasFlag(Mark.LiveCopy));
        Assert.Equal(Lab.Sha(files[1]), Lab.Sha(await Lab.Read(x, live)));
        Assert.All(carved.Where(c => c.Deleted), c => Assert.True(c.Group > 0)); // 빠른 검색 후보와 이어져 있다
        Assert.Equal(before, Lab.ShaFile(img));
    }

    [EngineFact]
    public async Task 공간이_모자라면_멈추고_그때까지_찾은_것은_남긴다()
    {
        using var t = new Temp();
        var (_, img) = Card(t);
        using var ws = Lab.Workspace(img, t["w"]);
        using var src = SourceReader.OpenImage(img);
        using (var s = new FileStream(t["big.img"], FileMode.CreateNew))
            s.SetLength(3L << 30);
        using var big = SourceReader.OpenImage(t["big.img"]);
        var r = await new PhotoRecEngine(Lab.Engines)
        {
            Reserve = long.MaxValue
        }.RunAsync(big, ws, [FileKind.Photo], null, default);
        Assert.Equal(CarveEnd.OutOfSpace, r.End);
        Assert.Contains("공간이 부족", r.Message);
    }

    [EngineFact]
    public async Task 멈추기를_누르면_바로_멈춘다()
    {
        using var t = new Temp();
        using (var s = new FileStream(t["big.img"], FileMode.CreateNew))
            s.SetLength(3L << 30);
        using var ws = Lab.Workspace(t["big.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["big.img"]);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = await new PhotoRecEngine(Lab.Engines).RunAsync(src, ws, [FileKind.Photo], null, stop.Token);
        Assert.Equal(CarveEnd.Cancelled, r.End);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), clock.Elapsed.ToString());
    }

    [Fact]
    public void 다_쓰지_않은_파일은_결과에_올리지_않는다()
    {
        using var t = new Temp();
        File.WriteAllBytes(t["s.img"], new byte[4096]);
        using var ws = Lab.Workspace(t["s.img"], t["w"]);
        string dir = ws.EngineDir("photorec"), recup = Path.Combine(dir, "recup.1");
        Directory.CreateDirectory(recup);
        File.WriteAllText(t["w"] + @"\outside.jpg", "밖");
        string One(string name, long size, long at) => $"  <fileobject>\n    <filename>{name}</filename>\n    <filesize>{size}</filesize>\n    <byte_runs>\n      <byte_run offset='0' img_offset='{at}' len='{size}'/>\n    </byte_runs>\n  </fileobject>\n";
        File.WriteAllBytes(Path.Combine(recup, "f1.jpg"), new byte[100]);
        File.WriteAllBytes(Path.Combine(recup, "f2.jpg"), new byte[50]);
        File.WriteAllBytes(Path.Combine(recup, "f3.jpg"), new byte[70]);
        string xml = Path.Combine(recup, "report.xml");
        string third = One("f3.jpg", 70, 1536);
        File.WriteAllText(xml, "<dfxml>\n" + One("f1.jpg", 100, 0) + One("f2.jpg", 999, 512) + One("../../../outside.jpg", 3, 1024) + One("f1.jpg", 100, 0) + third[..40]);
        var book = new PhotoRecEngine.Book(dir, ws, [], []);
        using (new FileStream(Path.Combine(recup, "f1.jpg"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            Assert.Equal(0, book.Publish()); // f1은 아직 쓰는 중
        Assert.Equal(1, book.Publish()); // f2는 크기가 다르고, 세 번째는 폴더 밖이고, f3은 보고서가 덜 적혔다
        File.AppendAllText(xml, third[40..] + "</dfxml>");
        Assert.Equal(1, book.Publish());
        Assert.Equal(2, book.Held);
        Assert.Equal(2, ws.Store.Count());
        Assert.Equal([1536L, 0L], ws.Store.Many(ws.Store.Ids(new Filter(), Sort.Found, true)).Select(c => c.Start));
    }

    [EngineFact]
    public async Task 아는_형식_이름만_준다()
    {
        // PhotoRec은 모르는 형식 이름이 하나라도 있으면 아무 일도 하지 않고 "정상"으로 끝난다.
        using var t = new Temp();
        File.WriteAllBytes(t["z.img"], new byte[1 << 20]);
        using var ws = Lab.Workspace(t["z.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["z.img"]);
        var r = await new PhotoRecEngine(Lab.Engines).RunAsync(src, ws, Enum.GetValues<FileKind>(), null, default);
        Assert.Equal(CarveEnd.Completed, r.End);
    }

    [Fact]
    public void 터미널_그림에서_진행률을_읽는다()
    {
        var s = new Screen();
        s.Feed("\x1b[2J\x1b[8;1HPass 1 - Reading sector     133232/4194312, 32 files found\x1b[9;1HElapsed time 0h00m02s - Estimated time to completion 0h01m07"u8);
        var p = PhotoRecEngine.Parse(s.Text())!;
        Assert.Equal(1, p.Pass);
        Assert.Equal(133232.0 / 4194312, p.Fraction, 6);
        Assert.Equal(TimeSpan.FromSeconds(67), p.Left);
        s.Feed("\x1b[8;25H\x1b[5X2027636\x1b[Junk"u8);
        Assert.NotNull(s.Text()); // 이상한 조각도 받아 준다
        s.Feed(Samples.Bytes(200_000, 9));
        s.Text();
        Assert.Null(PhotoRecEngine.Parse("Pass 1 - Reading sector 5/0"));
    }
}
