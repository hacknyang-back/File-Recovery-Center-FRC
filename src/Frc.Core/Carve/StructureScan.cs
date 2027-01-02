using System.Buffers.Binary;
using System.Text;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Carve;

/// <summary>구조를 끝까지 따라가 찾은 파일. 끝이 될 수 있는 자리가 여럿이면 더 그럴듯한 것부터 적는다. 내용이 온전한지는 아직 모른다.</summary>
/// <param name="Doubt">구조가 맞는 가장 뒤의 끝을 골랐지만, 그 뒤에도 이 파일의 것일 수 있는 끝 표시가 더 있다. 통과라고 하지 않는다.</param>
public sealed record Shape(string Ext, long Start, IReadOnlyList<long> Ends, bool Doubt = false, bool RepeatingTail = false);

/// <summary>한 번에 하는 일의 한도에 걸려 다 따라가지 못했으면 Limited가 참이다. 그러면 "다 봤다"고 말하지 않는다.</summary>
public sealed record ScanResult(IReadOnlyList<Shape> Shapes, IReadOnlyList<Extent> Unread, bool Limited);

/// <summary>
/// 파일의 구조를 따라가 진짜 끝을 찾는다. 처음 만난 "끝 표시"에서 자르지 않으므로, 사진 속 미리보기나 ZIP 안의 ZIP에 속지 않는다.
/// 방법은 루페(DFC v0.6.0)의 카빙에서 배웠고 코드는 새로 썼다.
/// - 파일은 섹터의 처음에서 시작한다. 그래서 512바이트마다 첫머리만 본다.
/// - JPEG은 조각의 길이를 따라가고 그림 자료 안에서만 끝 표시를 찾는다. PNG와 GIF는 조각의 길이를 따라간다.
/// - ZIP은 맨 뒤의 목록이 말하는 크기로 시작을 거꾸로 셈한다. PDF는 끝 표시 앞에 적힌 목차 자리가 맞는 것만 받는다.
/// 이미지는 누가 일부러 만들었을 수도 있다. 따라간 바이트와 기억하는 표시의 수에 한도를 둔다.
/// </summary>
public sealed class StructureScan(ReadAt read, long length)
{
    public const int Sector = 512;
    const long MaxPicture = 256L << 20, MaxPdf = 256L << 20, MaxZip = 4L << 30;
    const int MaxMarks = 2_000_000, MaxShapes = 2_000_000, MaxRevisions = 1024, MaxSameStart = 8, Step = 64;
    readonly Window _w = new(read, length);
    readonly List<Shape> _found = [];
    readonly List<long> _pdf = [], _eof = [], _eocd = [];
    long _left = Math.Max(1L << 30, length > long.MaxValue / 8 ? long.MaxValue / 2 : length * 6), _seen;
    bool _limited;

    sealed class TooMuch : Exception;

    /// <summary>한 일을 센다. 따라간 바이트와, 그러느라 원본에서 새로 읽은 바이트를 함께 뺀다.</summary>
    void Spend(long n)
    {
        _left -= n + _w.Loaded - _seen;
        _seen = _w.Loaded;
        if (_left < 0)
            throw new TooMuch();
    }

    /// <param name="kinds">찾을 확장자. jpg, png, gif, pdf, zip.</param>
    /// <param name="progress">읽은 비율(0~1).</param>
    public ScanResult Run(IReadOnlySet<string> kinds, Action<double>? progress, CancellationToken cancel)
    {
        bool pictures = kinds.Overlaps(["jpg", "png", "gif", "tif"]), pdf = kinds.Contains("pdf"), zip = kinds.Contains("zip");
        Span<byte> seam = stackalloc byte[8];
        for (long at = 0; at < length; at += Window.Block)
        {
            cancel.ThrowIfCancellationRequested();
            int size = (int)Math.Min(Window.Block, length - at);
            for (int i = 0; i + 16 <= size; i += Sector)
            {
                var h = _w.At(at + i); // 따라가는 동안 창의 덩어리가 바뀔 수 있어 매번 다시 얻는다
                if (h[0] is not (0xFF or 0x89 or (byte)'G' or (byte)'I' or (byte)'M' or (byte)'%'))
                    continue;
                string? ext = pictures ? Head(h) : null;
                if (ext is not null && kinds.Contains(ext))
                    Picture(ext, at + i, cancel);
                else if (pdf && h.StartsWith("%PDF-"u8))
                    Keep(_pdf, at + i);
            }

            var b = _w.At(at);
            if (pdf)
                Marks(b, at, "%%EOF"u8, _eof);
            if (zip)
                Marks(b, at, "PK\x05\x06"u8, _eocd);
            if (at > 0) // 두 덩어리에 걸친 표시
            {
                int n = Math.Min(4, size);
                if (_w.Get(at - 4, seam[..(4 + n)]))
                {
                    int e = seam[..(4 + n)].IndexOf("%%EOF"u8), z = seam[1..(1 + 3 + Math.Min(3, n))].IndexOf("PK\x05\x06"u8);
                    if (pdf && e >= 0)
                        Keep(_eof, at - 4 + e);
                    if (zip && z >= 0)
                        Keep(_eocd, at - 3 + z);
                }
            }

            progress?.Invoke((double)(at + size) / length);
        }

        _eof.Sort(); // 덩어리 사이에 걸친 것은 뒤늦게 들어간다
        _eocd.Sort();
        _seen = _w.Loaded;
        Guarded(() => Pdfs(cancel));
        Guarded(() => Zips(cancel));
        _found.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.Ends[0].CompareTo(a.Ends[0])); // 같은 자리면 큰 것부터
        return new ScanResult(_found, _w.Unread, _limited);
    }

    void Guarded(Action a)
    {
        try
        {
            a();
        }
        catch (TooMuch)
        {
            _limited = true;
        }
    }

    void Keep(List<long> into, long at)
    {
        if (into.Count < MaxMarks)
            into.Add(at);
        else
            _limited = true;
    }

    void Marks(ReadOnlySpan<byte> b, long at, ReadOnlySpan<byte> sign, List<long> into)
    {
        for (int p = 0; b[p..].IndexOf(sign) is >= 0 and int i; p += i + sign.Length)
            Keep(into, at + p + i);
    }

    void Add(string ext, long start, params IReadOnlyList<long> ends)
    {
        if (_found.Count < MaxShapes)
            _found.Add(new Shape(ext, start, ends));
        else
            _limited = true;
    }

    static string? Head(ReadOnlySpan<byte> h) => h[0] switch
    {
        0xFF when h[1] == 0xD8 && h[2] == 0xFF && h[3] is 0xC0 or 0xC2 or 0xC4 or 0xDB or 0xDD or 0xEE or 0xFE or (>= 0xE0 and <= 0xEF) => "jpg",
        0x89 when h[..8].SequenceEqual(Check.PngCheck.Magic) && h[12..16].SequenceEqual("IHDR"u8) => "png",
        (byte)'I' when h.StartsWith("II*\0"u8) => "tif",
        (byte)'M' when h.StartsWith("MM\0*"u8) => "tif",
        (byte)'G' when h[..6].SequenceEqual("GIF87a"u8) || h[..6].SequenceEqual("GIF89a"u8) => "gif",
        _ => null
    };

    void Picture(string ext, long start, CancellationToken cancel)
    {
        if (_left <= 0)
        {
            _limited = true;
            return;
        }

        _seen = _w.Loaded; // 앞으로 훑으며 읽은 것은 따라간 일로 치지 않는다
        try
        {
            long limit = Math.Min(length, start + MaxPicture);
            if (ext == "tif")
            {
                var t = new TiffRange((at, dst) => _w.Get(start + at, dst) ? dst.Length : 0, limit - start, Spend, cancel);
                if (t.Measure() is > 0 and var size) Add(ext, start, start + size);
            }
            else if (ext == "jpg")
            {
                if (Jpeg(start, limit, cancel) is { Count: > 0 } ends)
                    Add(ext, start, ends);
            }
            else if ((ext == "png" ? Png(start, limit, cancel) : Gif(start, limit, cancel)) is >= 0 and long end)
                Add(ext, start, end);
        }
        catch (TooMuch)
        {
            _limited = true;
        }
    }

    // A line break after %%EOF can equally be the start of recurring slack.
    // A period is evidence of ambiguity only. It never establishes the true length.
    bool RepeatsAcrossLine(long end, long limit)
    {
        const int count = 192;
        if (limit - end < count) return false;
        Spend(count);
        Span<byte> data = stackalloc byte[count];
        for (int i = 0; i < count; i++) data[i] = (byte)_w.Byte(end + i);
        if (data.IndexOfAnyExcept((byte)10, (byte)13, (byte)0) < 0) return false;
        for (int p = 2; p <= count / 4; p++)
            if (data[p..].SequenceEqual(data[..^p])) return true;
        return false;
    }

    /// <summary>JPEG. 조각을 건너뛰며 가고, 그림 자료(SOS 뒤)에서는 진짜 표시가 나올 때까지 읽는다.</summary>
    List<long>? Jpeg(long start, long limit, CancellationToken cancel)
    {
        long at = start + 2;
        bool scanned = false;
        List<(long At, long Size)> more = [];
        Span<byte> h = stackalloc byte[4];
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            Spend(Step);
            if (at + 2 > limit || _w.Byte(at) != 0xFF)
                return null;
            int m;
            while ((m = _w.Byte(++at)) == 0xFF && at < limit)
                Spend(1);
            at++;
            if (m == 0xD9)
                return scanned ? Tail(start, at, limit, more) : null;
            if (m is < 0xC0 or (>= 0xD0 and <= 0xD8) || !_w.Get(at, h[..2]))
                return null;
            int len = h[0] << 8 | h[1];
            if (len < 2 || at + len > limit)
                return null;
            if (m == 0xE2 && len > 12 && _w.Get(at + 2, h) && h.SequenceEqual("MPF\0"u8))
                Mpf(at + 6, len - 6, more);
            at += len;
            if (m != 0xDA)
                continue;
            scanned = true;
            while (true)
            {
                long ff = _w.FindFF(at, limit);
                Spend((ff < 0 ? limit : ff) - at + 1);
                if (ff < 0 || _w.Byte(ff + 1) is not (>= 0 and int n))
                    return null;
                if (n is 0 or (>= 0xD0 and <= 0xD7))
                {
                    at = ff + 2;
                    continue;
                }

                at = ff;
                break;
            }
        }
    }

    /// <summary>휴대폰과 카메라의 여러 장 묶음(MPF). 첫 사진 안에 뒤 사진의 자리와 크기가 적혀 있다. 적힌 자리에 정말 사진이 있을 때만 거기까지를 끝으로 본다.</summary>
    List<long> Tail(long start, long end, long limit, List<(long At, long Size)> more)
    {
        long last = end;
        Span<byte> h = stackalloc byte[3];
        foreach (var (at, size) in more.OrderBy(x => x.At))
        {
            if (at < last || at - last > Window.Block || at + size > limit || !_w.Get(at, h) || !(h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF))
                break;
            last = at + size;
        }

        return last > end ? [last, end] : [end];
    }

    void Mpf(long at, int len, List<(long At, long Size)> into)
    {
        Spend(len);
        var t = new byte[len];
        if (len < 8 || !_w.Get(at, t))
            return;
        bool le = t[0] == 'I';
        long U32(long i) => i < 0 || i + 4 > len ? 0 : le ? BinaryPrimitives.ReadUInt32LittleEndian(t.AsSpan((int)i)) : BinaryPrimitives.ReadUInt32BigEndian(t.AsSpan((int)i));
        int U16(long i) => i < 0 || i + 2 > len ? 0 : le ? BinaryPrimitives.ReadUInt16LittleEndian(t.AsSpan((int)i)) : BinaryPrimitives.ReadUInt16BigEndian(t.AsSpan((int)i));
        long ifd = U32(4);
        for (int i = 0; i < Math.Min(U16(ifd), 32); i++)
        {
            long e = ifd + 2 + i * 12;
            if (U16(e) != 0xB002)
                continue;
            long count = U32(e + 4) / 16, list = U32(e + 8);
            for (int k = 1; k < count && k < 64; k++)
                if ((U32(list + k * 16 + 4), U32(list + k * 16 + 8)) is ( > 0, > 0) and var (size, off))
                    into.Add((at + off, size));
        }
    }

    long Png(long start, long limit, CancellationToken cancel)
    {
        Span<byte> h = stackalloc byte[8];
        for (long at = start + 8; ;)
        {
            cancel.ThrowIfCancellationRequested();
            Spend(Step);
            if (at + 12 > limit || !_w.Get(at, h))
                return -1;
            uint n = BinaryPrimitives.ReadUInt32BigEndian(h);
            foreach (byte c in h[4..])
                if (!char.IsAsciiLetter((char)c))
                    return -1;
            if (n > int.MaxValue || at + 12 + n > limit)
                return -1;
            at += 12 + n;
            if (h[4..].SequenceEqual("IEND"u8))
                return n == 0 ? at : -1;
        }
    }

    long Gif(long start, long limit, CancellationToken cancel)
    {
        long at = start + 13;
        bool scene = false;
        int Colors(int flags) => (flags & 0x80) != 0 ? 3 * (2 << (flags & 7)) : 0;
        bool Blocks()
        {
            while (at < limit)
            {
                Spend(Step);
                int n = _w.Byte(at++);
                if (n <= 0)
                    return n == 0;
                at += n;
            }

            return false;
        }

        if (at > limit)
            return -1;
        at += Colors(_w.Byte(start + 10));
        while (at < limit)
        {
            cancel.ThrowIfCancellationRequested();
            Spend(Step);
            switch (_w.Byte(at++))
            {
                case 0x3B:
                    return scene ? at : -1;
                case 0x21:
                    at++;
                    if (!Blocks())
                        return -1;
                    break;
                case 0x2C when at + 10 < limit:
                    at += 9 + Colors(_w.Byte(at + 8)) + 1; // 자리와 크기, 색표, 첫 압축 크기
                    if (!Blocks())
                        return -1;
                    scene = true;
                    break;
                default:
                    return -1;
            }
        }

        return -1;
    }

    /// <summary>
    /// PDF. 다음 PDF가 시작하기 전까지의 끝 표시(%%EOF) 가운데, 바로 앞에 적힌 목차 자리(startxref)가 이 파일 안에서 맞는 마지막 것이 끝이다.
    /// 고쳐 저장한 문서에는 끝 표시가 여럿이다. 끝 표시 뒤의 줄바꿈은 파일의 것인지 빈 곳의 우연인지 바이트만으로는 가릴 수 없다.
    /// </summary>
    void Pdfs(CancellationToken cancel)
    {
        for (int i = 0; i < _pdf.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            long start = _pdf[i], next = i + 1 < _pdf.Count ? _pdf[i + 1] : length, limit = Math.Min(start + MaxPdf, next), end = -1;
            bool more = false;
            int k = _eof.BinarySearch(start);
            k = k < 0 ? ~k : k;
            for (int n = 0; k < _eof.Count && _eof[k] + 5 <= limit; k++)
            {
                if (++n > MaxRevisions)
                {
                    more = _limited = true; // 뒤를 다 보지 못했다. 마지막 판이라고 할 수 없다
                    break;
                }

                Spend(Step * 2);
                more = !Xref(start, _eof[k]);
                if (!more)
                    end = _eof[k] + 5;
            }

            if (end < 0)
                continue;
            for (; !more && k < _eof.Count && _eof[k] + 5 <= next; k++) // 크기의 한도 밖에 이 문서의 것이 맞는 끝이 또 있는지
            {
                Spend(Step * 2);
                if (Xref(start, _eof[k]))
                    more = _limited = true;
            }

            int a = end < limit ? _w.Byte(end) : -1, b = end + 1 < limit ? _w.Byte(end + 1) : -1;
            long line = a == 13 && b == 10 ? 2 : a is 13 or 10 ? 1 : 0;
            if (_found.Count < MaxShapes)
                _found.Add(new Shape("pdf", start, line > 0 ? [end + line, end] : [end], more, line > 0 && RepeatsAcrossLine(end, limit)));
            else
                _limited = true;
        }
    }

    bool Xref(long start, long eof)
    {
        Span<byte> b = stackalloc byte[48];
        long from = Math.Max(start, eof - b.Length);
        b = b[..(int)(eof - from)];
        if (!_w.Get(from, b))
            return false;
        int i = b.LastIndexOf("startxref"u8);
        if (i < 0)
            return false;
        long n = 0;
        int digits = 0;
        foreach (byte c in b[(i + 9)..])
            if (c is >= (byte)'0' and <= (byte)'9' && digits++ < 15)
                n = n * 10 + c - '0';
            else if (c is not (9 or 10 or 13 or 32))
                return false;
        Span<byte> t = stackalloc byte[24];
        if (digits == 0 || n <= 0 || start + n + t.Length > eof || !_w.Get(start + n, t))
            return false;
        var s = t.TrimStart(" \r\n\t"u8);
        return s.StartsWith("xref"u8) || s.Length > 0 && char.IsAsciiDigit((char)s[0]) && s.IndexOf(" obj"u8) > 0;
    }

    /// <summary>ZIP. 맨 뒤의 목록이 적어 둔 크기와 자리로 시작을 거꾸로 셈한다. 셈한 자리에 정말 첫 항목이 있을 때만 받는다.</summary>
    void Zips(CancellationToken cancel)
    {
        Span<byte> e = stackalloc byte[22], big = stackalloc byte[56], loc = stackalloc byte[20], sign = stackalloc byte[4];
        var same = new Dictionary<long, int>();
        foreach (long at in _eocd)
        {
            cancel.ThrowIfCancellationRequested();
            Spend(Step * 4);
            if (!_w.Get(at, e))
                continue;
            long size = BinaryPrimitives.ReadUInt32LittleEndian(e[12..]), off = BinaryPrimitives.ReadUInt32LittleEndian(e[16..]), dirEnd = at;
            int count = BinaryPrimitives.ReadUInt16LittleEndian(e[10..]);
            if (_w.Get(at - 20, loc) && loc[..4].SequenceEqual("PK\x06\x07"u8) && _w.Get(at - 76, big) && big[..4].SequenceEqual("PK\x06\x06"u8))
            {
                size = BinaryPrimitives.ReadInt64LittleEndian(big[40..]);
                off = BinaryPrimitives.ReadInt64LittleEndian(big[48..]);
                dirEnd = at - 76;
            }
            else if (count == 0 || e[4] != 0 || e[5] != 0)
                continue;
            long end = at + 22 + BinaryPrimitives.ReadUInt16LittleEndian(e[20..]);
            if (size < 46 || off < 30 || size > MaxZip || off > MaxZip || end > length)
                continue;
            long start = dirEnd - size - off;
            if (start < 0 || start % Sector != 0 || end - start > MaxZip)
                continue;
            if (!_w.Get(start, sign) || !sign.SequenceEqual("PK\x03\x04"u8) || !_w.Get(start + off, sign) || !sign.SequenceEqual("PK\x01\x02"u8))
                continue;
            // 한 자리에서 시작한다고 말하는 목록이 줄줄이 이어지게 만들 수 있다. 몇 개까지만 본다.
            if ((same[start] = same.GetValueOrDefault(start) + 1) > MaxSameStart)
            {
                _limited = true;
                continue;
            }

            Add(Family(start, start + off, size), start, end);
        }
    }

    /// <summary>ZIP 모양을 쓰는 문서들. 목록에 적힌 이름으로 가린다.</summary>
    string Family(long start, long dir, long size)
    {
        Span<byte> h = stackalloc byte[46], first = stackalloc byte[90];
        if (_w.Get(start, first) && first[30..].StartsWith("mimetypeapplication/"u8))
        {
            string kind = Encoding.Latin1.GetString(first[50..]);
            if (kind.StartsWith("epub+zip"))
                return "epub";
            if (kind.StartsWith("hwp+zip"))
                return "hwpx";
            if (kind.StartsWith("vnd.oasis.opendocument."))
                return kind[23..] is var k && k.StartsWith("text") ? "odt" : k.StartsWith("spreadsheet") ? "ods" : k.StartsWith("presentation") ? "odp" : "zip";
        }

        bool types = false, jar = false, apk = false;
        string? office = null;
        for (long at = dir; at + 46 <= dir + size && at - dir < 1 << 20;)
        {
            Spend(Step);
            if (!_w.Get(at, h) || !h[..4].SequenceEqual("PK\x01\x02"u8))
                break;
            int nl = BinaryPrimitives.ReadUInt16LittleEndian(h[28..]);
            var name = new byte[Math.Min(nl, 64)];
            if (!_w.Get(at + 46, name))
                break;
            string n = Encoding.Latin1.GetString(name);
            types |= n == "[Content_Types].xml";
            jar |= n == "META-INF/MANIFEST.MF";
            apk |= n == "AndroidManifest.xml";
            office ??= n switch { "word/document.xml" => "docx", "xl/workbook.xml" => "xlsx", "ppt/presentation.xml" => "pptx", _ => null };
            at += 46 + nl + BinaryPrimitives.ReadUInt16LittleEndian(h[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(h[32..]);
        }

        return types && office is not null ? office : apk ? "apk" : jar ? "jar" : "zip";
    }
}
