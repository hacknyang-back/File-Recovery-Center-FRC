using System.Buffers.Binary;
using System.Text;
using System.Xml;

namespace HackNyang.Frc.Check;
/// <summary>
/// ZIP과 Office 문서 검사. 안에 든 파일마다 CRC-32를 다시 계산해 맞춰 보고, 항목 사이에 빈틈이 없는지 본다.
/// 압축은 메모리에 쌓지 않고 흘려보내며, 지나치게 부푸는 압축은 풀지 않는다.
/// </summary>
public static class ZipCheck
{
    const string Tool = "복구냥 ZIP 검사";
    const long MaxTotal = 64L << 30, BombFloor = 256 << 20;
    const int BombRatio = 200, MaxEntries = 1_000_000;
    sealed record Entry(string Name, byte[] RawName, int Flags, int Method, uint Crc, long Packed, long Size, long At);
    public static CheckResult Run(Stream s, string ext, CancellationToken cancel)
    {
        long len = s.Length;
        Span<byte> head = stackalloc byte[4];
        if (len < 22 || !At(s, 0, head) || !(head.SequenceEqual("PK\x03\x04"u8) || head.SequenceEqual("PK\x05\x06"u8)))
            return CheckResult.Broken(Tool, $"{What(ext)} 형식이 아닙니다.");
        if (!Directory(s, len, out var list, out long dirAt, out string? why, out bool odd))
            return odd ? CheckResult.CannotCheck(Tool, why!) : CheckResult.Damaged(Tool, why!);
        long at = 0, total = 0, unknown = 0;
        bool locked = false;
        int unsupported = 0;
        var keep = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        Span<byte> h = stackalloc byte[30];
        bool office = Office.ContainsKey(ext);
        foreach (var e in list.OrderBy(e => e.At))
        {
            cancel.ThrowIfCancellationRequested();
            if (e.At < at)
                return CheckResult.Damaged(Tool, "안에 든 파일의 자리가 서로 겹칩니다.");
            unknown += e.At - at;
            if (!At(s, e.At, h) || !h[..4].SequenceEqual("PK\x03\x04"u8))
                return Lost(e, dirAt);
            int nl = U16(h, 26), xl = U16(h, 28), flags = U16(h, 6);
            var name = new byte[nl];
            if (!At(s, e.At + 30, name) || !name.AsSpan().SequenceEqual(e.RawName) || U16(h, 8) != e.Method || (flags & 0x49) != (e.Flags & 0x49))
                return Lost(e, dirAt);
            bool later = (flags & 8) != 0;
            if (!later && (U32(h, 14) != e.Crc || U32(h, 18) != uint.MaxValue && U32(h, 18) != e.Packed || U32(h, 22) != uint.MaxValue && U32(h, 22) != e.Size))
                return Lost(e, dirAt);
            long data = e.At + 30 + nl + xl, end = data + e.Packed;
            if (end > dirAt)
                return Lost(e, dirAt);
            if ((e.Flags & 1) != 0)
                locked = true;
            else if (e.Method is not (0 or 8))
                unsupported++;
            else
            {
                if ((total += e.Size) > MaxTotal || e.Size > BombFloor && e.Size / Math.Max(1, e.Packed) > BombRatio)
                    return CheckResult.CannotCheck(Tool, "압축을 풀면 지나치게 커지는 파일이라 풀지 않았습니다. 열 때 조심해 주세요.");
                var crc = new Crc32();
                long seen = 0;
                MemoryStream? copy = office && e.Size <= 16 << 20 && (e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) || e.Name == "mimetype") ? new MemoryStream() : null;
                if (e.Method == 0)
                {
                    if (e.Packed != e.Size)
                        return Lost(e, dirAt);
                    var buf = new byte[1 << 16];
                    s.Position = data;
                    long left = e.Size;
                    while (left > 0)
                    {
                        int n = s.Read(buf, 0, (int)Math.Min(buf.Length, left));
                        if (n == 0)
                            return Lost(e, dirAt);
                        crc.Add(buf.AsSpan(0, n));
                        copy?.Write(buf, 0, n);
                        left -= n;
                        seen += n;
                        cancel.ThrowIfCancellationRequested();
                    }
                }
                else
                {
                    var src = new ByteSource(s, data, end);
                    var z = new Inflater(src, o =>
                    {
                        cancel.ThrowIfCancellationRequested();
                        crc.Add(o);
                        copy?.Write(o);
                    }, e.Size);
                    if (z.Run() != InflateEnd.Ok || src.Remaining != 0)
                        return Bad(e);
                    seen = z.Output;
                }

                if (seen != e.Size || crc.Value != e.Crc)
                    return Bad(e);
                if (copy is not null)
                    keep.TryAdd(e.Name, copy.ToArray());
            }

            at = end;
            if (later)
                at += Descriptor(s, end, dirAt, e);
        }

        unknown += dirAt - at;
        if (locked)
            return CheckResult.CannotCheck(Tool, "암호가 걸려 있어 내용을 검사할 수 없습니다. 구조는 맞습니다.");
        if (unsupported > 0)
            return CheckResult.CannotCheck(Tool, $"복구냥이 풀지 못하는 압축 방식으로 담긴 파일이 {unsupported}개 있어 전체를 검사하지 못했습니다.");
        if (list.Count == 0)
            return CheckResult.Unsure(Tool, "압축 파일의 모양은 맞지만 안이 비어 있습니다.");
        if (office && Parts(ext, list, keep) is { } missing)
            return CheckResult.Damaged("복구냥 Office 문서 검사", missing);
        if (unknown > 0)
            return CheckResult.Unsure(Tool, $"안에 든 파일은 모두 맞지만, 사이에 모르는 내용 {Text.Size(unknown)}가 있습니다.");
        if (OddNote(s, len))
            return CheckResult.Unsure(Tool, "안에 든 파일은 모두 맞지만, 맨 뒤의 설명 글 자리에 글이 아닌 내용이 있습니다. 그 부분이 다른 내용으로 바뀌었을 수 있습니다.");
        return CheckResult.Pass(office ? "복구냥 Office 문서 검사" : Tool, true, new MediaInfo(Codec: $"파일 {Text.Count(list.Count)}개"));
        static CheckResult Lost(Entry e, long all) => CheckResult.Damaged(Tool, $"{PngCheck.Percent(e.At, all)} 지점에서 안에 든 파일의 머리 부분이 맞지 않습니다.") with
        {
            Raw = e.Name
        };
        static CheckResult Bad(Entry e) => CheckResult.Damaged(Tool, "안에 든 파일의 확인 값이 맞지 않습니다. 그 부분이 다른 내용으로 바뀌었습니다.") with
        {
            Raw = e.Name
        };
    }

    static int U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);
    static uint U32(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
    static long I64(ReadOnlySpan<byte> b, int at)
    {
        ulong v = BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
        return v > long.MaxValue / 2 ? -1 : (long)v;
    }

    static bool At(Stream s, long at, Span<byte> into)
    {
        if (at < 0 || at + into.Length > s.Length)
            return false;
        s.Position = at;
        s.ReadExactly(into);
        return true;
    }

    static long Descriptor(Stream s, long at, long limit, Entry e)
    {
        Span<byte> b = stackalloc byte[24];
        b.Clear();
        int n = (int)Math.Min(24, limit - at);
        if (n < 12)
            return 0;
        At(s, at, b[..n]);
        int sig = b[..4].SequenceEqual("PK\x07\x08"u8) ? 4 : 0;
        if (U32(b, sig) != e.Crc)
            return 0;
        if (n >= sig + 20 && I64(b, sig + 4) == e.Packed && I64(b, sig + 12) == e.Size)
            return sig + 20;
        return n >= sig + 12 && U32(b, sig + 4) == (uint)e.Packed && U32(b, sig + 8) == (uint)e.Size ? sig + 12 : 0;
    }

    static int Eocd(byte[] tail)
    {
        for (int i = tail.Length - 22; i >= 0; i--)
            if (tail[i] == 'P' && tail.AsSpan(i, 4).SequenceEqual("PK\x05\x06"u8) && i + 22 + U16(tail, i + 20) == tail.Length)
                return i;
        return -1;
    }

    /// <summary>파일 맨 뒤의 설명 글. 확인 값이 없는 자리라서 글이 맞는지만 본다.</summary>
    static bool OddNote(Stream s, long len)
    {
        var tail = new byte[(int)Math.Min(len, 65557)];
        At(s, len - tail.Length, tail);
        return Eocd(tail) is >= 0 and int e && JpegCheck.NotText(tail.AsSpan(e + 22));
    }

    static bool Directory(Stream s, long len, out List<Entry> list, out long dirAt, out string? why, out bool odd)
    {
        list = [];
        dirAt = 0;
        odd = false;
        why = "압축 파일의 목록이 없습니다. 뒷부분이 잘렸거나 다른 내용으로 바뀌었습니다.";
        int n = (int)Math.Min(len, 65557);
        var tail = new byte[n];
        At(s, len - n, tail);
        int e = Eocd(tail);
        if (e < 0)
            return false;
        var t = tail.AsSpan(e);
        long count = U16(t, 10), size = U32(t, 12), at = U32(t, 16), end = len - n + e;
        if (U16(t, 4) == 0xFFFF || U16(t, 4) == 0 && (count == 0xFFFF || size == uint.MaxValue || at == uint.MaxValue))
        {
            Span<byte> loc = stackalloc byte[20], big = stackalloc byte[56];
            if (At(s, end - 20, loc) && loc[..4].SequenceEqual("PK\x06\x07"u8))
            {
                long z = I64(loc, 8);
                if (!At(s, z, big) || !big[..4].SequenceEqual("PK\x06\x06"u8))
                    return false;
                count = I64(big, 32);
                size = I64(big, 40);
                at = I64(big, 48);
                if (z + 12 + I64(big, 4) != end - 20)
                    return false;
                end = z;
            }
        }
        else if (U16(t, 4) != 0 || U16(t, 6) != 0)
        {
            odd = true;
            why = "여러 조각으로 나눈 압축 파일이라 검사할 수 없습니다.";
            return false;
        }

        if (count < 0 || size < 0 || at < 0 || at + size != end)
            return false;
        if (count > MaxEntries || size > 512 << 20)
        {
            odd = true;
            why = "안에 든 파일이 너무 많아 검사하지 않았습니다.";
            return false;
        }

        dirAt = at;
        var d = new byte[size];
        if (!At(s, at, d))
            return false;
        int p = 0;
        for (long i = 0; i < count; i++)
        {
            why = "압축 파일의 목록이 깨졌습니다.";
            if (p + 46 > d.Length || !d.AsSpan(p, 4).SequenceEqual("PK\x01\x02"u8))
                return false;
            var h = d.AsSpan(p);
            int nl = U16(h, 28), xl = U16(h, 30), cl = U16(h, 32);
            if (p + 46 + nl + xl + cl > d.Length)
                return false;
            long packed = U32(h, 20), full = U32(h, 24), local = U32(h, 42);
            var raw = h.Slice(46, nl).ToArray();
            var x = h.Slice(46 + nl, xl);
            while (x.Length >= 4)
            {
                int id = U16(x, 0), sz = U16(x, 2);
                if (4 + sz > x.Length)
                    break;
                if (id == 1)
                {
                    var v = x.Slice(4, sz);
                    int q = 0;
                    if (full == uint.MaxValue && q + 8 <= sz)
                    {
                        full = I64(v, q);
                        q += 8;
                    }

                    if (packed == uint.MaxValue && q + 8 <= sz)
                    {
                        packed = I64(v, q);
                        q += 8;
                    }

                    if (local == uint.MaxValue && q + 8 <= sz)
                        local = I64(v, q);
                }

                x = x[(4 + sz)..];
            }

            if (packed < 0 || full < 0 || local < 0 || local >= at)
                return false;
            list.Add(new Entry(Encoding.UTF8.GetString(raw), raw, U16(h, 8), U16(h, 10), U32(h, 16), packed, full, local));
            p += 46 + nl + xl + cl;
        }

        return p == d.Length;
    }

    static readonly Dictionary<string, (string What, string Main, string? Mime)> Office = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = ("Word 문서", "word/document.xml", null),
        [".docm"] = ("Word 문서", "word/document.xml", null),
        [".xlsx"] = ("Excel 문서", "xl/workbook.xml", null),
        [".xlsm"] = ("Excel 문서", "xl/workbook.xml", null),
        [".pptx"] = ("PowerPoint 문서", "ppt/presentation.xml", null),
        [".pptm"] = ("PowerPoint 문서", "ppt/presentation.xml", null),
        [".hwpx"] = ("한글 문서", "Contents/section0.xml", "application/hwp+zip"),
        [".odt"] = ("ODF 문서", "content.xml", "application/vnd.oasis.opendocument.text"),
        [".ods"] = ("ODF 문서", "content.xml", "application/vnd.oasis.opendocument.spreadsheet"),
        [".odp"] = ("ODF 문서", "content.xml", "application/vnd.oasis.opendocument.presentation"),
        [".epub"] = ("전자책", "META-INF/container.xml", "application/epub+zip"),
    };
    public static bool IsOffice(string ext) => Office.ContainsKey(ext);
    static string What(string ext) => Office.TryGetValue(ext, out var o) ? o.What : "ZIP";
    static string? Parts(string ext, List<Entry> list, Dictionary<string, byte[]> keep)
    {
        var (what, main, mime) = Office[ext];
        var names = list.Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (mime is not null)
        {
            if (!keep.TryGetValue("mimetype", out var m) || Encoding.ASCII.GetString(m).Trim() != mime)
                return $"{what}에 있어야 할 표시가 없거나 다릅니다.";
        }
        else if (!names.Contains("[Content_Types].xml"))
            return $"{what}에 있어야 할 목록이 없습니다.";
        if (!names.Contains(main))
            return $"{what}에 있어야 할 본문이 없습니다. 다른 종류의 파일일 수 있습니다.";
        foreach (string n in new[]
        {
            "[Content_Types].xml",
            main
        }

        )
            if (keep.TryGetValue(n, out var x) && !Xml(x))
                return $"{what}의 본문이나 목록을 읽을 수 없습니다.";
        return null;
    }

    /// <summary>XML이 끝까지 올바른지 본다. 바깥 파일이나 DTD는 읽지 않는다.</summary>
    public static bool Xml(byte[] x)
    {
        try
        {
            using var r = XmlReader.Create(new MemoryStream(x), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 << 20, CheckCharacters = false });
            int depth = 0;
            while (r.Read())
                if ((depth = r.Depth) > 1000)
                    return false;
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
