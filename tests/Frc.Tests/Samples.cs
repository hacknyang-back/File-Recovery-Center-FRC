using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.Tests;
/// <summary>시험마다 새로 만드는 멀쩡한 파일들.</summary>
public static class Samples
{
    static BitmapSource Picture(int w, int h, int seed)
    {
        var px = new byte[w * h * 3];
        var r = new Random(seed);
        int a = r.Next(3, 40), b = r.Next(3, 40);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                px[i] = (byte)(x * a / 8 + r.Next(24));
                px[i + 1] = (byte)(y * b / 8 + r.Next(24));
                px[i + 2] = (byte)((x ^ y) + seed);
            }

        var s = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, px, w * 3);
        s.Freeze();
        return s;
    }

    static byte[] Encode(BitmapEncoder e, BitmapSource s)
    {
        e.Frames.Add(BitmapFrame.Create(s));
        using var m = new MemoryStream();
        e.Save(m);
        return m.ToArray();
    }

    public static byte[] Jpeg(int seed = 1, int w = 320, int h = 240, int quality = 90) => Encode(new JpegBitmapEncoder { QualityLevel = quality }, Picture(w, h, seed));
    public static byte[] Png(int seed = 1, int w = 200, int h = 150, bool interlace = false) => Encode(new PngBitmapEncoder { Interlace = interlace ? PngInterlaceOption.On : PngInterlaceOption.Off }, Picture(w, h, seed));
    public static byte[] Bytes(int n, int seed)
    {
        var b = new byte[n];
        new Random(seed).NextBytes(b);
        return b;
    }

    public static byte[] Zip(params (string Name, byte[] Data)[] files)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
            foreach (var (n, d) in files)
            {
                using var s = z.CreateEntry(n, CompressionLevel.Optimal).Open();
                s.Write(d);
            }

        return m.ToArray();
    }

    public static byte[] Docx(int seed = 1) => Zip(("[Content_Types].xml", Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>""")), ("_rels/.rels", Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>""")), ("word/document.xml", Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{string.Concat(Enumerable.Range(0, 200).Select(i => $"<w:p><w:r><w:t>복구냥 시험 문서 {seed}-{i * 7919 % 1009}</w:t></w:r></w:p>"))}</w:body></w:document>""")));
    /// <summary>쪽 하나짜리 PDF. 압축한 내용 흐름과 예전 방식 xref 표를 쓴다.</summary>
    public static byte[] Pdf(int seed = 1, int padding = 6000)
    {
        using var body = new MemoryStream();
        var at = new List<long>();
        void W(string s) => body.Write(Encoding.Latin1.GetBytes(s));
        byte[] text = Encoding.Latin1.GetBytes("BT /F1 24 Tf 72 700 Td (FRC " + seed + ") Tj ET\n% " + Convert.ToHexString(Bytes(padding, seed)));
        using var c = new MemoryStream();
        using (var z = new ZLibStream(c, CompressionLevel.Optimal, true))
            z.Write(text);
        W("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        void Obj(int n, string s)
        {
            at.Add(body.Position);
            W($"{n} 0 obj\n{s}\nendobj\n");
        }

        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Obj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>");
        at.Add(body.Position);
        W($"4 0 obj\n<< /Length {c.Length} /Filter /FlateDecode >>\nstream\n");
        body.Write(c.ToArray());
        W("\nendstream\nendobj\n");
        Obj(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        long xref = body.Position;
        W("xref\n0 6\n0000000000 65535 f \n");
        foreach (long p in at)
            W($"{p:D10} 00000 n \n");
        W($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return body.ToArray();
    }
}

/// <summary>엔진이 있을 때만 도는 시험. 엔진은 저장소에 없으므로 tools/get-engines.ps1로 받아 engines 폴더에 둔다.</summary>
public sealed class EngineFactAttribute : FactAttribute
{
    public EngineFactAttribute()
    {
        if (Lab.EngineRoot is null)
            Skip = "engines 폴더가 없습니다.";
    }
}

public sealed class EngineTheoryAttribute : TheoryAttribute
{
    public EngineTheoryAttribute()
    {
        if (!Directory.Exists(Lab.Engines.Root))
            Skip = "엔진이 없음";
    }
}

/// <summary>실제 파일시스템으로 만든 큰 이미지 묶음(FRC_IMAGES)이 있을 때만 도는 시험.</summary>
public sealed class ImageFactAttribute : FactAttribute
{
    public ImageFactAttribute()
    {
        if (Lab.EngineRoot is null || Lab.Images is null)
            Skip = "FRC_IMAGES 폴더가 없습니다.";
    }
}

public static class Lab
{
    public static string? Images { get; } = Environment.GetEnvironmentVariable("FRC_IMAGES") is { } i && Directory.Exists(i) ? i : null;
    public static string? EngineRoot { get; } = FindEngines();

    static string? FindEngines()
    {
        if (Environment.GetEnvironmentVariable("FRC_ENGINES") is { } e && Directory.Exists(e))
            return e;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Directory.Build.props")))
            {
                string p = Path.Combine(d.FullName, "engines");
                return Directory.Exists(p) ? p : null;
            }

        return null;
    }

    static readonly Lazy<EngineCatalog> Shared = new(() => new EngineCatalog(EngineRoot!));
    public static EngineCatalog Engines => Shared.Value;

    public static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    public static string ShaFile(string f)
    {
        using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexStringLower(SHA256.HashData(s));
    }

    public static Workspace Workspace(string image, string dir) => new(new WriteGuard(new DiskLocator(), new DeviceCatalog(), SourceRef.Image(image, null)), dir);
    public static async Task<byte[]> Read(Extractor x, Store.Candidate c)
    {
        using var m = new MemoryStream();
        await x.CopyAsync(c, m, null, default);
        return m.ToArray();
    }
}
