using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using HackNyang.Frc.Check;

namespace HackNyang.Frc.Lab.Bench;

/// <param name="Inner">이 파일 속에 통째로 들어 있는 다른 파일(미리보기 사진, ZIP 안의 ZIP). 따로 나와도 "없는 것을 지어냈다"고 하지 않는다.</param>
sealed record Made(string Ext, string What, byte[] Data, byte[][] Inner);

/// <summary>씨앗(seed) 하나로 늘 같은 시험 파일을 만든다. 사진과 문서는 실제로 열리는 것만 만든다.</summary>
sealed class Making(Random r, IReadOnlyList<byte[]> clips)
{
    byte[] Noise(int n)
    {
        var b = new byte[n];
        r.NextBytes(b);
        return b;
    }

    T Pick<T>(params T[] a) => a[r.Next(a.Length)];

    // ── 그림 ──
    byte[] Pixels(int w, int h)
    {
        var px = new byte[w * h * 3];
        int a = r.Next(3, 40), b = r.Next(3, 40), grain = r.Next(2, 30), s = r.Next(256);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                px[i] = (byte)(x * a / 8 + r.Next(grain));
                px[i + 1] = (byte)(y * b / 8 + r.Next(grain));
                px[i + 2] = (byte)((x ^ y) + s);
            }

        return px;
    }

    BitmapSource Picture(int w, int h)
    {
        var s = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, Pixels(w, h), w * 3);
        s.Freeze();
        return s;
    }

    static byte[] Encode(BitmapEncoder e, params BitmapSource[] all)
    {
        foreach (var s in all)
            e.Frames.Add(BitmapFrame.Create(s));
        using var m = new MemoryStream();
        e.Save(m);
        return m.ToArray();
    }

    byte[] Wic(int w, int h) => Encode(new JpegBitmapEncoder { QualityLevel = r.Next(50, 97) }, Picture(w, h));

    /// <summary>Windows의 인코더가 만든 사진, 여러 번 나눠 그리는 사진, 다시 시작 표시가 든 사진을 섞는다.</summary>
    byte[] Plain(int w, int h) => r.Next(4) switch
    {
        0 => JpegMaker.Make(Pixels(w, h), w, h, progressive: true),
        1 => JpegMaker.Make(Pixels(w, h), w, h, restart: r.Next(1, 20)),
        _ => Wic(w, h)
    };

    (int W, int H) Size() => r.Next(5) switch
    {
        0 => (r.Next(8, 40), r.Next(8, 40)),
        4 => (r.Next(400, 900), r.Next(300, 700)),
        _ => (r.Next(60, 400), r.Next(60, 300))
    };

    static byte[] Segment(byte marker, params byte[][] parts)
    {
        int n = parts.Sum(p => p.Length) + 2;
        return [0xFF, marker, (byte)(n >> 8), (byte)n, .. parts.SelectMany(p => p)];
    }

    static byte[] After(byte[] jpeg, params byte[][] segments) => [0xFF, 0xD8, .. segments.SelectMany(s => s), .. jpeg.AsSpan(2)];

    /// <summary>
    /// 카메라처럼 SOI 바로 뒤의 Exif 안에 작은 미리보기 JPEG을 넣는다. 미리보기에도 끝 표시(FFD9)가 있다.
    /// 0x8769(찍은 정보 목록)는 꼭 넣는다. 처음에는 빠뜨렸는데, 그런 사진은 카메라가 만들지 않고 PhotoRec이 깨진 것으로 봐서 채점이 ②에 유리해졌다.
    /// </summary>
    static byte[] WithThumb(byte[] jpeg, byte[] thumb)
    {
        var t = new List<byte>();
        void U16(int v) => t.AddRange([(byte)v, (byte)(v >> 8)]);
        void U32(int v) => t.AddRange([(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24)]);
        void Tag(int id, int type, int count, int value)
        {
            U16(id);
            U16(type);
            U32(count);
            U32(value);
        }

        byte[] make = "HackNyang Lab\0"u8.ToArray(), date = "2026:12:12 12:00:00\0"u8.ToArray();
        int text = 8 + 2 + 24 + 4, exif = text + make.Length, taken = exif + 2 + 12 + 4, second = taken + date.Length, pic = second + 2 + 36 + 4;
        t.AddRange("II*\0"u8);
        U32(8);
        U16(2);
        Tag(0x010F, 2, make.Length, text);
        Tag(0x8769, 4, 1, exif);
        U32(second);
        t.AddRange(make);
        U16(1);
        Tag(0x9003, 2, date.Length, taken);
        U32(0);
        t.AddRange(date);
        U16(3);
        Tag(0x0103, 3, 1, 6);
        Tag(0x0201, 4, 1, pic);
        Tag(0x0202, 4, 1, thumb.Length);
        U32(0);
        t.AddRange(thumb);
        int skip = jpeg[3] == 0xE0 ? 4 + (jpeg[4] << 8 | jpeg[5]) : 2; // 카메라는 JFIF 조각 대신 Exif를 쓴다
        return [0xFF, 0xD8, .. Segment(0xE1, "Exif\0\0"u8.ToArray(), [.. t]), .. jpeg.AsSpan(skip)];
    }

    Made Jpeg()
    {
        var (w, h) = Size();
        byte[] pic = Plain(w, h);
        switch (r.Next(7))
        {
            case 0 or 1:
                byte[] thumb = Wic(r.Next(40, 161), r.Next(30, 121));
                return new("jpg", "미리보기가 든 사진", WithThumb(pic, thumb), [thumb]);
            case 2:
                // 설명 글은 글이다. 제조사 자료(APP4)는 아무 바이트나 들 수 있어 그 안에 끝 표시와 똑같은 두 바이트도 나온다.
                return r.Next(2) == 0 ? new("jpg", "긴 주석이 든 사진", After(pic, Segment(0xFE, Words(r.Next(1, 40_000)))), []) : new("jpg", "제조사 자료가 든 사진", After(pic, Segment(0xE4, Noise(r.Next(1, 60_000)))), []);
            case 3:
                // 휴대폰과 카메라가 쓰는 여러 장 묶음(MPF). 첫 사진 바로 뒤에 두 번째 사진이 붙고, 자리와 크기는 첫 사진의 APP2에 적힌다.
                byte[] second = Wic(Math.Max(16, w / 2), Math.Max(16, h / 2));
                byte[] mpf = new byte[4 + 8 + 2 + 36 + 4 + 32];
                "MPF\0II*\0"u8.CopyTo(mpf);
                var m = mpf.AsSpan(4);
                BinaryPrimitives.WriteInt32LittleEndian(m[4..], 8);
                BinaryPrimitives.WriteInt16LittleEndian(m[8..], 3);
                void Tag(Span<byte> t, int id, int type, int count, int value)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(t, (ushort)id);
                    BinaryPrimitives.WriteInt16LittleEndian(t[2..], (short)type);
                    BinaryPrimitives.WriteInt32LittleEndian(t[4..], count);
                    BinaryPrimitives.WriteInt32LittleEndian(t[8..], value);
                }

                Tag(m[10..], 0xB000, 7, 4, 0x30303130);
                Tag(m[22..], 0xB001, 4, 1, 2);
                Tag(m[34..], 0xB002, 7, 32, 50);
                int first = pic.Length + mpf.Length + 4;
                BinaryPrimitives.WriteInt32LittleEndian(m[50..], 0x030000);
                BinaryPrimitives.WriteInt32LittleEndian(m[54..], first);
                BinaryPrimitives.WriteInt32LittleEndian(m[70..], second.Length);
                BinaryPrimitives.WriteInt32LittleEndian(m[74..], first - 10); // 자리는 APP2 안의 "II"부터 센다: SOI 2 + 표시와 길이 4 + "MPF\0" 4
                byte[] head = After(pic, Segment(0xE2, mpf));
                return new("jpg", "두 장 묶음 사진", [.. head, .. second], [second]);
            default:
                return new("jpg", "보통 사진", pic, []);
        }
    }

    Made Png()
    {
        var (w, h) = Size();
        byte[] p = Encode(new PngBitmapEncoder { Interlace = Pick(PngInterlaceOption.Off, PngInterlaceOption.On) }, Picture(w, h));
        return new("png", "PNG", p, []);
    }

    Made Gif()
    {
        var (w, h) = Size();
        int n = r.Next(3) == 0 ? r.Next(2, 6) : 1;
        byte[] g = Encode(new GifBitmapEncoder(), [.. Enumerable.Range(0, n).Select(_ => Picture(w, h))]);
        return new("gif", n > 1 ? "움직이는 GIF" : "GIF", g, []);
    }

    Made Bmp()
    {
        var (w, h) = Size();
        return new("bmp", "BMP", Encode(new BmpBitmapEncoder(), Picture(w, h)), []);
    }

    Made Tif()
    {
        var (w, h) = Size();
        return new("tif", "TIFF", Encode(new TiffBitmapEncoder { Compression = TiffCompressOption.Lzw }, Picture(w, h)), []);
    }

    Made Wav()
    {
        byte[] body = Noise(r.Next(500, 60_000) * 2), h = new byte[44];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(4), body.Length + 36);
        "WAVEfmt "u8.CopyTo(h.AsSpan(8));
        h[16] = 16;
        h[20] = h[22] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(24), 22050);
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(28), 44100);
        h[32] = 2;
        h[34] = 16;
        "data"u8.CopyTo(h.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(h.AsSpan(40), body.Length);
        return new("wav", "WAV", [.. h, .. body], []);
    }

    // ── 문서 ──
    Made Pdf()
    {
        using var body = new MemoryStream();
        var at = new Dictionary<int, long>();
        void W(string s) => body.Write(Encoding.Latin1.GetBytes(s));
        void Obj(int n, string s, byte[]? stream = null)
        {
            at[n] = body.Position;
            W($"{n} 0 obj\n{s}\n");
            if (stream is not null)
            {
                W("stream\n");
                body.Write(stream);
                W("\nendstream\n");
            }

            W("endobj\n");
        }

        byte[] Flate(string s)
        {
            using var c = new MemoryStream();
            using (var z = new ZLibStream(c, CompressionLevel.Optimal, true))
                z.Write(Encoding.Latin1.GetBytes(s));
            return c.ToArray();
        }

        string Text() => "BT /F1 24 Tf 72 700 Td (FRC " + r.Next(100000) + ") Tj ET\n% " + Convert.ToHexString(Noise(r.Next(200, 20_000)));
        var inner = new List<byte[]>();
        W("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
        Obj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Obj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        bool photo = r.Next(3) == 0;
        Obj(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> {(photo ? "/XObject << /P 6 0 R >> " : "")}>> >>");
        byte[] flat = Flate(Text());
        Obj(4, $"<< /Length {flat.Length} /Filter /FlateDecode >>", flat);
        Obj(5, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        if (photo)
        {
            int w = r.Next(40, 300), h = r.Next(40, 200);
            byte[] j = Plain(w, h);
            inner.Add(j);
            Obj(6, $"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {j.Length} >>", j);
        }

        long prev = -1;
        string end = Pick("\n", "\n", "\r\n", "");
        void Tail(int[] which, bool last)
        {
            long xref = body.Position;
            W("xref\n");
            if (prev < 0)
            {
                W($"0 {which.Length + 1}\n0000000000 65535 f \n");
                foreach (int n in which)
                    W($"{at[n]:D10} 00000 n \n");
            }
            else
                foreach (int n in which)
                    W($"{n} 1\n{at[n]:D10} 00000 n \n");
            W($"trailer\n<< /Size {(photo ? 7 : 6)} /Root 1 0 R {(prev >= 0 ? $"/Prev {prev} " : "")}>>\nstartxref\n{xref}\n%%EOF{(last ? end : "\n")}");
            prev = xref;
        }

        bool twice = r.Next(3) == 0;
        Tail([.. at.Keys.Order()], !twice);
        if (twice)
        {
            flat = Flate(Text()); // 고쳐 저장한 문서. 끝 표시(%%EOF)가 둘이다.
            Obj(4, $"<< /Length {flat.Length} /Filter /FlateDecode >>", flat);
            Tail([4], true);
        }

        return new("pdf", twice ? "고쳐 저장한 PDF" : photo ? "사진이 든 PDF" : "PDF", body.ToArray(), [.. inner]);
    }

    /// <summary>찾기를 흘려보내기만 하는 스트림. ZipArchive는 되돌아갈 수 없는 곳에 쓸 때 크기를 뒤에 적는다(data descriptor).</summary>
    sealed class OneWay(Stream s) : Stream
    {
        long _n;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _n; set => throw new NotSupportedException(); }
        public override void Flush() => s.Flush();
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin w) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException();
        public override void Write(byte[] b, int o, int c)
        {
            s.Write(b, o, c);
            _n += c;
        }
    }

    byte[] Zip(IEnumerable<(string Name, byte[] Data, bool Stored)> files, bool later = false, string comment = "")
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(later ? new OneWay(m) : m, ZipArchiveMode.Create, true))
        {
            foreach (var (n, d, stored) in files)
            {
                var e = z.CreateEntry(n, stored ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                e.LastWriteTime = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
                using var s = e.Open();
                s.Write(d);
            }

            if (comment.Length > 0)
                z.Comment = comment;
        }

        return m.ToArray();
    }

    byte[] Words(int n) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, n / 12 + 1).Select(_ => $"복구냥 {r.Next(1000)} ")));

    Made Archive()
    {
        var files = Enumerable.Range(0, r.Next(1, 6)).Select(i => ($"폴더/{i}.{Pick("txt", "bin")}", r.Next(2) == 0 ? Words(r.Next(10, 20_000)) : Noise(r.Next(1, 30_000)), r.Next(2) == 0)).ToList();
        switch (r.Next(5))
        {
            case 0 or 1:
                byte[] inner = Zip([("안쪽.txt", Words(r.Next(100, 9000)), false), ("안쪽.bin", Noise(r.Next(100, 20_000)), true)]);
                files.Insert(r.Next(files.Count + 1), ("속.zip", inner, true));
                return new("zip", "ZIP 안의 ZIP", Zip(files), [inner]);
            case 2:
                return new("zip", "설명이 붙은 ZIP", Zip(files, comment: "comment " + new string('x', r.Next(1, 3000))), []);
            case 3:
                return new("zip", "크기를 뒤에 적은 ZIP", Zip(files, later: true), []);
            default:
                return new("zip", "ZIP", Zip(files), []);
        }
    }

    /// <summary>메모리에 한꺼번에 올리지 않는 크기의 ZIP.</summary>
    public Made Large(int size) => new("zip", "큰 ZIP", Zip([("영상.bin", Noise(size), true), ("글.txt", Words(3000), false)]), []);

    Made Office()
    {
        const string head = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";
        byte[] X(string s) => Encoding.UTF8.GetBytes(head + s);
        string text = string.Concat(Enumerable.Range(0, r.Next(5, 400)).Select(_ => $"<w:p><w:r><w:t>복구냥 시험 {r.Next()}</w:t></w:r></w:p>"));
        var parts = new List<(string, byte[], bool)>();
        var inner = new List<byte[]>();
        string ext = Pick("docx", "docx", "xlsx", "pptx");
        string main = ext switch { "docx" => "word/document.xml", "xlsx" => "xl/workbook.xml", _ => "ppt/presentation.xml" };
        parts.Add(("[Content_Types].xml", X("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>"), false));
        parts.Add(("_rels/.rels", X($"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"{main}\"/></Relationships>"), false));
        parts.Add((main, X($"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>{text}</w:body></w:document>"), false));
        if (r.Next(2) == 0)
        {
            byte[] j = Wic(r.Next(60, 500), r.Next(60, 400)); // Word는 사진을 압축하지 않고 넣는다
            inner.Add(j);
            parts.Add((main.Split('/')[0] + "/media/image1.jpeg", j, true));
        }

        return new(ext, inner.Count > 0 ? "사진이 든 Office" : "Office", Zip(parts, later: r.Next(3) == 0), [.. inner]);
    }

    Made Text() => new("txt", "글", Words(r.Next(1, 8000)), []);
    Made Clip() => new("mp4", "MP4", [.. clips[r.Next(clips.Count)], .. Free()], []);
    /// <summary>같은 영상이라도 내용이 겹치지 않게 규격이 허락하는 빈 상자(free)를 붙인다.</summary>
    byte[] Free()
    {
        int n = r.Next(9, 200);
        var b = new byte[n];
        r.NextBytes(b);
        BinaryPrimitives.WriteInt32BigEndian(b, n);
        "free"u8.CopyTo(b.AsSpan(4));
        return b;
    }

    public Made Tiny() => r.Next(3) switch
    {
        0 => new("txt", "빈 파일", [], []),
        1 => new("txt", "아주 작은 파일", Words(1)[..r.Next(1, 12)], []),
        _ => new("bin", "아주 작은 파일", Noise(r.Next(1, 400)), [])
    };

    public Made Any() => r.Next(100) switch
    {
        < 30 => Jpeg(),
        < 42 => Png(),
        < 52 => Gif(),
        < 64 => Pdf(),
        < 76 => Archive(),
        < 86 => Office(),
        < 90 => clips.Count > 0 ? Clip() : Png(),
        < 93 => Bmp(),
        < 95 => Tif(),
        < 97 => Wav(),
        _ => Text()
    };

    /// <summary>영상 몇 개는 함께 받은 FFmpeg로 미리 만든다. 화면 무늬와 소리를 스스로 만들므로 받아 오는 자료가 없다.</summary>
    public static List<byte[]> Clips(string ffmpeg, string folder)
    {
        var all = new List<byte[]>();
        Directory.CreateDirectory(folder);
        int n = 0;
        foreach (string codec in new[] { "mpeg4", "libopenh264" })
            foreach (bool front in new[] { false, true })
                foreach (var (size, sec) in new[] { ("160x120", 1), ("320x240", 2) })
                {
                    string f = Path.Combine(folder, $"clip{n++}.mp4");
                    if (!File.Exists(f))
                    {
                        var p = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
                        foreach (string a in $"-hide_banner -loglevel error -nostdin -fflags +bitexact -f lavfi -i testsrc2=size={size}:rate=10:duration={sec} -f lavfi -i sine=frequency=440:duration={sec} -flags:v +bitexact -flags:a +bitexact -c:v {codec} -b:v 200k -c:a aac {(front ? "-movflags +faststart " : "")}-y".Split(' ', StringSplitOptions.RemoveEmptyEntries))
                            p.ArgumentList.Add(a);
                        p.ArgumentList.Add(f);
                        using var x = Process.Start(p)!;
                        string err = x.StandardError.ReadToEnd();
                        x.WaitForExit();
                        if (x.ExitCode != 0)
                            throw new IOException("시험 영상을 만들지 못했습니다: " + err);
                    }

                    all.Add(File.ReadAllBytes(f));
                }

        return all;
    }
}

/// <summary>작은 JPEG 인코더. Windows의 인코더가 만들지 않는 "나눠 그리기"와 "다시 시작 표시" 사진을 만들려고 쓴다. 표는 JPEG 규격(T.81) 부록 K의 보기 그대로다.</summary>
static class JpegMaker
{
    static readonly byte[] Zig = [0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28, 35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63];
    static readonly byte[] DcN = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0], DcV = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    static readonly byte[] AcN = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
    static readonly byte[] AcV = Convert.FromHexString("01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A434445464748494A535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FA");
    static readonly double[,] Cos = Table();
    static double[,] Table()
    {
        var c = new double[8, 8];
        for (int u = 0; u < 8; u++)
            for (int x = 0; x < 8; x++)
                c[u, x] = Math.Cos((2 * x + 1) * u * Math.PI / 16) * (u == 0 ? Math.Sqrt(0.125) : 0.5);
        return c;
    }

    static (int Code, int Len)[] Codes(byte[] n, byte[] v)
    {
        var t = new (int, int)[256];
        int code = 0, k = 0;
        for (int l = 1; l <= 16; l++, code <<= 1)
            for (int i = 0; i < n[l - 1]; i++)
                t[v[k++]] = (code++, l);
        return t;
    }

    static readonly (int Code, int Len)[] Dc = Codes(DcN, DcV), Ac = Codes(AcN, AcV);

    sealed class Bits(MemoryStream o)
    {
        int _b, _n;
        public void Put(int v, int n)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                _b = _b << 1 | (v >> i & 1);
                if (++_n == 8)
                {
                    o.WriteByte((byte)_b);
                    if (_b == 0xFF)
                        o.WriteByte(0);
                    _b = _n = 0;
                }
            }
        }

        public void Flush()
        {
            while (_n != 0)
                Put(1, 1);
        }
    }

    static int Width(int v) => v == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)Math.Abs(v));

    public static byte[] Make(byte[] rgb, int w, int h, bool progressive = false, int restart = 0)
    {
        int bw = (w + 7) / 8, bh = (h + 7) / 8;
        var co = new int[3][][];
        for (int c = 0; c < 3; c++)
        {
            co[c] = new int[bw * bh][];
            for (int b = 0; b < bw * bh; b++)
                co[c][b] = Block(rgb, w, h, b % bw * 8, b / bw * 8, c);
        }

        var o = new MemoryStream();
        void Seg(byte m, params byte[] d)
        {
            o.Write([0xFF, m, (byte)((d.Length + 2) >> 8), (byte)(d.Length + 2)]);
            o.Write(d);
        }

        o.Write([0xFF, 0xD8]);
        Seg(0xE0, [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        Seg(0xDB, [0, .. Enumerable.Repeat((byte)16, 64)]);
        Seg(progressive ? (byte)0xC2 : (byte)0xC0, 8, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, 3, 1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0);
        Seg(0xC4, [0, .. DcN, .. DcV]);
        if (!progressive)
            Seg(0xC4, [0x10, .. AcN, .. AcV]);
        if (restart > 0)
            Seg(0xDD, (byte)(restart >> 8), (byte)restart);
        void Scan(int[] comps, int from, int to)
        {
            Seg(0xDA, [(byte)comps.Length, .. comps.SelectMany(c => new byte[] { (byte)(c + 1), 0 }), (byte)from, (byte)to, 0]);
            var bits = new Bits(o);
            var pred = new int[3];
            for (int b = 0; b < bw * bh; b++)
            {
                if (restart > 0 && b > 0 && b % restart == 0)
                {
                    bits.Flush();
                    o.Write([0xFF, (byte)(0xD0 + (b / restart - 1) % 8)]);
                    pred = new int[3];
                }

                foreach (int c in comps)
                {
                    int[] z = co[c][b];
                    if (from == 0)
                    {
                        int d = z[0] - pred[c], n = Width(d);
                        pred[c] = z[0];
                        bits.Put(Dc[n].Code, Dc[n].Len);
                        bits.Put(d < 0 ? d + (1 << n) - 1 : d, n);
                    }

                    int run = 0;
                    for (int k = Math.Max(1, from); k <= to; k++)
                    {
                        if (z[k] == 0)
                        {
                            run++;
                            continue;
                        }

                        for (; run > 15; run -= 16)
                            bits.Put(Ac[0xF0].Code, Ac[0xF0].Len);
                        int n = Width(z[k]);
                        bits.Put(Ac[run << 4 | n].Code, Ac[run << 4 | n].Len);
                        bits.Put(z[k] < 0 ? z[k] + (1 << n) - 1 : z[k], n);
                        run = 0;
                    }

                    if (run > 0 && to > 0)
                        bits.Put(Ac[0].Code, Ac[0].Len);
                }
            }

            bits.Flush();
        }

        if (progressive)
        {
            Scan([0, 1, 2], 0, 0);
            Seg(0xC4, [0x10, .. AcN, .. AcV]);
            for (int c = 0; c < 3; c++)
                Scan([c], 1, 5);
            for (int c = 0; c < 3; c++)
                Scan([c], 6, 63);
        }
        else
            Scan([0, 1, 2], 0, 63);
        o.Write([0xFF, 0xD9]);
        return o.ToArray();
    }

    static int[] Block(byte[] rgb, int w, int h, int x0, int y0, int c)
    {
        var s = new double[64];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                int i = (Math.Min(h - 1, y0 + y) * w + Math.Min(w - 1, x0 + x)) * 3;
                double R = rgb[i], G = rgb[i + 1], B = rgb[i + 2];
                s[y * 8 + x] = c switch { 0 => 0.299 * R + 0.587 * G + 0.114 * B - 128, 1 => -0.1687 * R - 0.3313 * G + 0.5 * B, _ => 0.5 * R - 0.4187 * G - 0.0813 * B };
            }

        var t = new double[64];
        for (int v = 0; v < 8; v++)
            for (int x = 0; x < 8; x++)
                for (int y = 0; y < 8; y++)
                    t[v * 8 + x] += s[y * 8 + x] * Cos[v, y];
        var z = new int[64];
        for (int k = 0; k < 64; k++)
        {
            int u = Zig[k] % 8, v = Zig[k] / 8;
            double f = 0;
            for (int x = 0; x < 8; x++)
                f += t[v * 8 + x] * Cos[u, x];
            z[k] = Math.Clamp((int)Math.Round(f / 16), -1023, 1023);
        }

        return z;
    }
}
