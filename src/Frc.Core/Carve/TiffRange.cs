using System.Buffers.Binary;

namespace HackNyang.Frc.Carve;

/// <summary>Classic TIFF의 참조가 닿는 마지막 위치. 패딩과 알 수 없는 제조사 데이터의 끝을 추측하지 않는다.</summary>
internal sealed class TiffRange(ReadAt read, long length, Action<long> spend, CancellationToken cancel)
{
    readonly Queue<(uint At, bool Page)> _queue = new();
    readonly HashSet<uint> _seen = [];
    bool _little;
    long _end, _pixels;
    int _entries = 32768, _values = 262144;
    public int Pages { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }

    static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException();
    }

    void Include(long at, long size)
    {
        Require(at >= 0 && size > 0 && at <= length - size);
        _end = Math.Max(_end, at + size);
    }

    void Get(long at, Span<byte> b)
    {
        Include(at, b.Length);
        spend(b.Length + 32);
        Require(read(at, b) == b.Length);
    }

    ushort Short(ReadOnlySpan<byte> b) => _little ? BinaryPrimitives.ReadUInt16LittleEndian(b) : BinaryPrimitives.ReadUInt16BigEndian(b);
    uint Long(ReadOnlySpan<byte> b) => _little ? BinaryPrimitives.ReadUInt32LittleEndian(b) : BinaryPrimitives.ReadUInt32BigEndian(b);
    void Enqueue(uint at, bool page)
    {
        Require(at >= 8 && _seen.Count < 256 && _seen.Add(at));
        _queue.Enqueue((at, page));
    }

    public long Measure()
    {
        try
        {
            Span<byte> h = stackalloc byte[8];
            Get(0, h);
            _little = h[..2].SequenceEqual("II"u8);
            Require((_little || h[..2].SequenceEqual("MM"u8)) && Short(h[2..]) == 42);
            Enqueue(Long(h[4..]), true);
            while (_queue.TryDequeue(out var d))
                Directory(d.At, d.Page);
            return Pages > 0 ? _end : 0;
        }
        catch (InvalidDataException) { return 0; }
    }

    void Directory(long at, bool page)
    {
        Span<byte> e = stackalloc byte[12];
        Get(at, e[..2]);
        int n = Short(e);
        Require(n is > 0 and <= 4096 && (_entries -= n) >= 0);
        at += 2;
        Dictionary<int, uint[]> fields = [];
        for (int i = 0; i < n; i++, at += 12)
        {
            cancel.ThrowIfCancellationRequested();
            Get(at, e);
            int tag = Short(e), type = Short(e[2..]);
            long count = Long(e[4..]);
            int unit = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 => 8, _ => 0 };
            Require(unit > 0 && count > 0);
            long bytes = count * unit;
            long value = bytes > 4 ? Long(e[8..]) : at + 8;
            Require(value >= 8);
            Include(value, bytes);
            bool pointer = type == 13 || tag is 330 or 34665 or 34853 or 40965;
            if (!pointer && tag is not (256 or 257 or 273 or 279 or 324 or 325 or 513 or 514)) continue;
            Require(type is 3 or 4 or 13 && count <= _values && !fields.ContainsKey(tag));
            _values -= (int)count;
            var a = fields[tag] = new uint[count];
            for (int j = 0; j < a.Length; j++)
            {
                if ((j & 255) == 0) cancel.ThrowIfCancellationRequested();
                Get(value + j * unit, e[..unit]);
                a[j] = unit == 2 ? Short(e) : Long(e);
                if (pointer) Enqueue(a[j], false);
            }
        }
        Get(at, e[..4]);
        if (Long(e) is > 0 and var next) Enqueue(next, page);
        bool data = false;
        foreach (var (offset, size) in new[] { (273,279), (324,325), (513,514) })
        {
            var a = fields.GetValueOrDefault(offset);
            var b = fields.GetValueOrDefault(size);
            if (a is null && b is null) continue;
            if (a is null || b is null || a.Length != b.Length) throw new InvalidDataException();
            for (int j = 0; j < a.Length; j++)
            {
                Require(a[j] >= 8);
                Include(a[j], b[j]);
            }
            data = true;
        }
        if (page || fields.ContainsKey(256) || fields.ContainsKey(257))
        {
            uint Dim(int tag) => fields.GetValueOrDefault(tag) is [> 0 and <= 100000 and var dim] ? dim : throw new InvalidDataException();
            uint w = Dim(256), h = Dim(257);
            Require(data && (_pixels += (long)w * h) <= 100_000_000);
            if (page && Pages++ == 0) (Width, Height) = ((int)w, (int)h);
        }
    }

    internal static Check.CheckResult Inspect(byte[] bytes, CancellationToken cancel)
    {
        const string tool = "Classic TIFF 참조 검사";
        if (bytes.AsSpan().StartsWith("II+\0"u8) || bytes.AsSpan().StartsWith("MM\0+"u8))
            return Check.CheckResult.CannotCheck(tool, "BigTIFF의 64비트 참조는 지원하지 않습니다.");
        var t = new TiffRange((at, dst) => { bytes.AsSpan((int)at, dst.Length).CopyTo(dst); return dst.Length; }, bytes.Length, _ => { }, cancel);
        long end = t.Measure();
        if (end == 0) return Check.CheckResult.CannotCheck(tool, "참조가 잘못됐거나 지원 범위를 벗어납니다. 원래 후보를 유지했습니다.");
        return Check.CheckResult.Unsure(tool, $"{t.Pages}쪽의 참조 범위는 {end:N0}바이트까지입니다. 뒤에 {bytes.Length-end:N0}바이트가 있습니다. 실제 끝과 모든 픽셀은 확인하지 못했습니다.",
            new(t.Width, t.Height, Codec: $"TIFF · {t.Pages}쪽"));
    }
}
