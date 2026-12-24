using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using HackNyang.Frc.Check;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

public class CheckTests
{
    static Shown Of(CheckResult r) => Candidate.Of(r.State);
    static CheckResult Zip(byte[] b, string ext = ".zip") => ZipCheck.Run(new MemoryStream(b), ext, default);
    [Fact]
    public void 멀쩡한_파일은_통과한다()
    {
        foreach (int q in new[]
        {
            30,
            75,
            90,
            100
        }

        )
            Assert.Equal(CheckState.FullPassed, JpegCheck.Run(Samples.Jpeg(q, 333, 217, q)).State);
        Assert.Equal(CheckState.FullPassed, PngCheck.Run(Samples.Png(1)).State);
        Assert.Equal(CheckState.FullPassed, PngCheck.Run(Samples.Png(2, 77, 51, true)).State);
        Assert.Equal(CheckState.FullPassed, Zip(Samples.Zip(("a.txt", Samples.Bytes(5000, 1)), ("폴더/나.bin", new byte[90000]))).State);
        Assert.Equal(CheckState.FullPassed, Zip(Samples.Docx(), ".docx").State);
        Assert.Equal(CheckState.FullPassed, PdfCheck.Run(Samples.Pdf(), default).State);
        var j = JpegCheck.Run(Samples.Jpeg(1, 320, 240));
        Assert.Equal((320, 240), (j.Media!.Width, j.Media.Height));
        Assert.False(j.Checksum);
        Assert.True(PngCheck.Run(Samples.Png()).Checksum);
    }

    public static TheoryData<string> Kinds => new()
    {
        "jpg",
        "png",
        "zip",
        "docx",
        "pdf"
    };

    static (byte[] Data, Func<byte[], CheckResult> Run) Make(string k, int seed) => k switch
    {
        "jpg" => (Samples.Jpeg(seed, 640, 480), JpegCheck.Run),
        "png" => (Samples.Png(seed), PngCheck.Run),
        "zip" => (Samples.Zip(("a.bin", Samples.Bytes(30000, seed)), ("b.bin", Samples.Bytes(20000, seed + 1))), b => Zip(b)),
        "docx" => (Samples.Docx(seed), b => Zip(b, ".docx")),
        _ => (Samples.Pdf(seed, 30000), b => PdfCheck.Run(b, default)),
    };
    [Theory, MemberData(nameof(Kinds))]
    public void 망가진_파일은_어떤_방법으로도_통과하지_못한다(string kind)
    {
        // JPEG에는 확인 값이 없어 거의 똑같은 사진 조각이 끼면 천 번에 한 번쯤 숫자가 맞아떨어진다(재어 보니 2,807번에 3번). 다른 형식은 0이어야 한다.
        int lied = 0;
        void Bad(CheckResult x)
        {
            if (Of(x) == Shown.Passed)
                lied++;
        }

        var (good, run) = Make(kind, 1);
        var (other, _) = Make(kind, 2);
        var r = new Random(7);
        Assert.Equal(Shown.Passed, Of(run(good)));
        int cluster = Math.Min(512, good.Length / 6);
        for (int i = 0; i < 60; i++)
        {
            int at = r.Next(1, good.Length / cluster - 1) * cluster, n = Math.Min(cluster, good.Length - at);
            byte[] over = (byte[])good.Clone();
            other.AsSpan(Math.Min(at, other.Length - n), n).CopyTo(over.AsSpan(at));
            if (!over.AsSpan().SequenceEqual(good))
                Bad(run(over));
            byte[] zero = (byte[])good.Clone();
            zero.AsSpan(at, n).Clear();
            Bad(run(zero));
            byte[] noise = (byte[])good.Clone();
            r.NextBytes(noise.AsSpan(at, n));
            Bad(run(noise));
            Bad(run(good[..r.Next(1, good.Length - 1)])); // 잘림
            Bad(run([.. good, .. Samples.Bytes(700, i)])); // 뒤에 다른 내용
            Bad(run([.. good[..at], .. good[(at + n)..]])); // 가운데가 빠짐
        }

        Assert.True(lied <= (kind == "jpg" ? 2 : 0), $"거짓 통과 {lied}");
    }

    [Theory, MemberData(nameof(Kinds))]
    public void 이상한_내용을_넣어도_예외를_던지거나_오래_걸리지_않는다(string kind)
    {
        var (good, run) = Make(kind, 3);
        var r = new Random(11);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 1500; i++)
        {
            byte[] b = (byte[])good.Clone();
            for (int k = r.Next(1, 6); k > 0; k--)
                b[r.Next(b.Length)] = (byte)(r.Next(3) switch
                {
                    0 => 0xFF,
                    1 => 0,
                    _ => r.Next(256)
                });
            run(b);
        }

        for (int i = 0; i < 300; i++)
            run(Samples.Bytes(r.Next(1, 3000), i));
        run([]);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), clock.Elapsed.ToString());
    }

    [Fact]
    public void 압축_해제기는_표준_해제기와_같은_답을_낸다()
    {
        var r = new Random(3);
        for (int i = 0; i < 60; i++)
        {
            byte[] plain = i % 3 == 0 ? Samples.Bytes(r.Next(1, 200_000), i) : [.. Enumerable.Range(0, r.Next(1, 300_000)).Select(x => (byte)(x * i % 97 ^ x >> 9))];
            using var m = new MemoryStream();
            using (var z = new DeflateStream(m, (CompressionLevel)(i % 4), true))
                z.Write(plain);
            m.Write([1, 2, 3, 4, 5]);
            byte[] packed = m.ToArray();
            using var o = new MemoryStream();
            var src = new ByteSource(new MemoryStream(packed), 0, packed.Length);
            var inf = new Inflater(src, b => o.Write(b), plain.Length);
            Assert.Equal(InflateEnd.Ok, inf.Run());
            Assert.Equal(plain.Length, inf.Output);
            Assert.True(o.ToArray().AsSpan().SequenceEqual(plain));
            Assert.Equal(5, src.Remaining); // 끝난 자리를 바이트까지 안다
            if (plain.Length > 1)
                Assert.Equal(InflateEnd.TooBig, new Inflater(new ByteSource(packed, 0, packed.Length), _ =>
                {
                }, plain.Length - 1).Run());
        }

        Assert.Equal(0xCBF43926u, Crc32.Of("123456789"u8));
        var a = new Adler32();
        a.Add("Wikipedia"u8);
        Assert.Equal(0x11E60398u, a.Value);
    }

    [Fact]
    public void 부푸는_압축과_암호와_빈틈은_통과가_아니다()
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
        {
            using var s = z.CreateEntry("bomb.bin", CompressionLevel.SmallestSize).Open();
            var b = new byte[1 << 20];
            for (int i = 0; i < 400; i++)
                s.Write(b);
        }

        var bomb = Zip(m.ToArray());
        Assert.Equal(CheckState.CannotCheck, bomb.State);
        Assert.Contains("커지는", bomb.Reason);
        byte[] zip = Samples.Zip(("a.txt", Samples.Bytes(500, 1)));
        byte[] locked = (byte[])zip.Clone();
        locked[6] |= 1;
        int dir = zip.AsSpan().LastIndexOf("PK\x01\x02"u8);
        locked[dir + 8] |= 1;
        Assert.Equal(CheckState.CannotCheck, Zip(locked).State);
        Assert.Equal(Shown.Suspect, Of(Zip(Samples.Zip(("a.txt", [1])), ".docx")));
        Assert.Equal(Shown.Suspect, Of(Zip(Samples.Docx(), ".xlsx"))); // 이름과 속이 다른 Office 문서
        Assert.Equal(Shown.Suspect, Of(JpegCheck.Run(Samples.Png())));
        Assert.Equal(Shown.Suspect, Of(PngCheck.Run(Samples.Jpeg())));
        byte[] pdf = Samples.Pdf();
        string text = Encoding.Latin1.GetString(pdf);
        Assert.Equal(CheckState.CannotCheck, PdfCheck.Run(Encoding.Latin1.GetBytes(text.Replace("/Root 1 0 R >>", "/Root 1 0 R /Encrypt 9 0 R >>")), default).State);
        Assert.False(ZipCheck.Xml(Encoding.UTF8.GetBytes("<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///C:/Windows/win.ini\">]><a>&x;</a>"))); // 바깥 파일을 읽게 하는 XML
    }

    [Fact]
    public void 가운데가_비어_있는_사진은_끝까지_읽혀도_확인_못_함이다()
    {
        // 바탕이 한 가지 색인 사진은 0만 이어지는 자리가 원래 있을 수 있다. 진짜인지 지워진 것인지 알 수 없으므로 통과라고 하지 않는다.
        var blank = System.Windows.Media.Imaging.BitmapSource.Create(4000, 4000, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[16_000_000], 4000);
        var e = new System.Windows.Media.Imaging.JpegBitmapEncoder();
        e.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(blank));
        using var m = new MemoryStream();
        e.Save(m);
        Assert.NotEqual(Shown.Suspect, Of(JpegCheck.Run(m.ToArray())));
    }

    [Fact]
    public void 촬영_날짜와_카메라를_읽고_이상한_글자는_뺀다()
    {
        byte[] t = new byte[200];
        "II*\0"u8.CopyTo(t);
        t[4] = 8;
        t[8] = 3;
        void E(int i, int tag, int type, int count, int value)
        {
            int a = 10 + i * 12;
            BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(a), (ushort)tag);
            BinaryPrimitives.WriteUInt16LittleEndian(t.AsSpan(a + 2), (ushort)type);
            BinaryPrimitives.WriteInt32LittleEndian(t.AsSpan(a + 4), count);
            BinaryPrimitives.WriteInt32LittleEndian(t.AsSpan(a + 8), value);
        }

        E(0, 0x010F, 2, 6, 80);
        E(1, 0x0110, 2, 10, 90);
        E(2, 0x0132, 2, 20, 110);
        "Canon\0"u8.CopyTo(t.AsSpan(80));
        "EOS\u0007 R5\0\0"u8.CopyTo(t.AsSpan(90));
        "2026:12:24 18:30:05\0"u8.CopyTo(t.AsSpan(110));
        Assert.Equal((new DateTime(2026, 12, 24, 18, 30, 5), "Canon EOS R5"), Exif.Read(t));
        var r = new Random(1);
        for (int i = 0; i < 3000; i++)
        {
            byte[] b = (byte[])t.Clone();
            b[r.Next(b.Length)] = (byte)r.Next(256);
            b[r.Next(60)] = 0xFF;
            Exif.Read(b);
        }

        Exif.Read([]);
        Exif.Read("II"u8);
    }

    [EngineFact]
    public async Task 검색부터_검사까지_이어서_덮어쓴_파일에_통과가_붙지_않는다()
    {
        using var t = new Temp();
        byte[] a = Samples.Jpeg(1, 800, 600), b = Samples.Jpeg(2, 800, 600), c = Samples.Png(3, 400, 300), z = new byte[60000];
        using (var f = new ImageForge(t["c.img"], ForgeFs.ExFat))
        {
            f.Write("ok.jpg", a);
            f.Write("half.jpg", b);
            f.Write("ok.png", c);
            f.Write("empty.jpg", z);
            f.Write("wrong.pdf", a);
            f.Write("memo.txt", Encoding.UTF8.GetBytes("안녕"));
            foreach (string n in new[]
            {
                "ok.jpg",
                "half.jpg",
                "ok.png",
                "empty.jpg",
                "wrong.pdf",
                "memo.txt"
            }

            )
                f.Delete(n);
        }

        // half.jpg 가운데를 다른 사진 조각으로 바꾼다. 덮어쓴 파일도 다시 지워져 이름 기록이 남지 않은 상황이다.
        byte[] raw = File.ReadAllBytes(t["c.img"]);
        int at = raw.AsSpan().IndexOf(b.AsSpan(4096, 512));
        a.AsSpan(8192, 2048).CopyTo(raw.AsSpan(at));
        File.WriteAllBytes(t["c.img"], raw);
        using var ws = Lab.Workspace(t["c.img"], t["w"]);
        using var src = SourceReader.OpenImage(t["c.img"]);
        await QuickSearch.RunAsync(Lab.Engines, src, ws, null, default);
        var check = new Checker(Lab.Engines, new Extractor(Lab.Engines, src, ws), ws);
        foreach (var x in ws.Store.Many(ws.Store.Ids(new Filter())))
            await check.CheckAsync(x, true, null, default);
        var got = ws.Store.Many(ws.Store.Ids(new Filter())).ToDictionary(x => x.Name);
        Assert.Equal(Shown.Passed, got["ok.jpg"].Shown);
        Assert.Equal(Shown.Passed, got["ok.png"].Shown);
        Assert.True(got["ok.png"].Marks.HasFlag(Mark.ChecksumOk));
        Assert.Equal(Shown.Suspect, got["half.jpg"].Shown);
        Assert.Equal(Shown.Suspect, got["empty.jpg"].Shown);
        Assert.True(got["empty.jpg"].Marks.HasFlag(Mark.AllZero));
        Assert.Equal(Shown.Suspect, got["wrong.pdf"].Shown);
        Assert.Equal(Shown.Unknown, got["memo.txt"].Shown);
        Assert.Equal(800, got["ok.jpg"].Width);
        Assert.Equal(Lab.Sha(a), got["ok.jpg"].Sha256);
        Assert.Equal((2L, 3L, 1L), ws.Store.Counts());
    }
}
