namespace HackNyang.Frc.Check;
/// <summary>앞에서부터 읽는 자료. 지금까지 읽은 위치를 바이트 단위로 정확히 안다.</summary>
public sealed class ByteSource
{
    readonly Stream? _s;
    readonly byte[] _b;
    int _at, _len;
    long _base;
    readonly long _end;
    public ByteSource(byte[] data, int start, int end)
    {
        _b = data;
        _at = start;
        _len = end;
        _end = end;
    }

    public ByteSource(Stream s, long start, long end)
    {
        _s = s;
        _b = new byte[1 << 16];
        _base = start;
        _end = end;
        s.Position = start;
    }

    public long Position => _base + _at;
    public long Remaining => _end - Position;

    public int Next()
    {
        if (_at < _len)
            return _b[_at++];
        if (_s is null || !Fill())
            return -1;
        return _b[_at++];
    }

    bool Fill()
    {
        _base += _at;
        _at = _len = 0;
        long left = _end - _base;
        if (left <= 0)
            return false;
        _s!.Position = _base;
        _len = _s.Read(_b, 0, (int)Math.Min(_b.Length, left));
        return _len > 0;
    }

    public bool Read(Span<byte> into)
    {
        for (int i = 0; i < into.Length;)
        {
            if (_at == _len && (_s is null || !Fill()))
                return false;
            int n = Math.Min(into.Length - i, _len - _at);
            _b.AsSpan(_at, n).CopyTo(into[i..]);
            _at += n;
            i += n;
        }

        return true;
    }

    /// <summary>미리 읽은 몇 바이트를 되돌린다. 버퍼 경계를 넘으면 다시 읽을 자리로 옮긴다.</summary>
    public void Back(int n)
    {
        if (_at >= n)
            _at -= n;
        else
        {
            _base = Position - n;
            _at = _len = 0;
        }
    }
}

public enum InflateEnd
{
    Ok,
    Bad,
    Truncated,
    TooBig
}

/// <summary>
/// 압축(deflate)을 풀며 검사하는 작은 해제기. .NET의 것을 쓰지 않은 까닭은 둘이다.
/// 압축이 정확히 어느 바이트에서 끝나는지 알아야 하고, 얼마나 부풀어도 되는지 우리가 정해야 한다.
/// </summary>
public sealed class Inflater(ByteSource src, Action<ReadOnlySpan<byte>> sink, long maxOut)
{
    static readonly int[] LenBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258], LenExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    static readonly int[] DistBase = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577], DistExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    static readonly byte[] Order = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];
    sealed class Table
    {
        const int Fast = 10;
        readonly ushort[] _fast = new ushort[1 << Fast];
        readonly int[] _count = new int[16];
        readonly ushort[] _symbol;
        public readonly bool Valid;
        public Table(ReadOnlySpan<byte> len, bool allowIncomplete)
        {
            _symbol = new ushort[len.Length];
            foreach (byte l in len)
                _count[l]++;
            int left = 1, used = len.Length - _count[0];
            for (int i = 1; i < 16; i++)
            {
                left = left * 2 - _count[i];
                if (left < 0)
                    return;
            }

            if (left > 0 && !(allowIncomplete && used <= 1))
                return;
            Span<int> offs = stackalloc int[16], code = stackalloc int[16];
            int c = 0;
            for (int i = 1; i < 16; i++)
            {
                offs[i] = i == 1 ? 0 : offs[i - 1] + _count[i - 1];
                c = i == 1 ? 0 : (c + _count[i - 1]) << 1;
                code[i] = c;
            }

            for (int s = 0; s < len.Length; s++)
            {
                int l = len[s];
                if (l == 0)
                    continue;
                _symbol[offs[l]++] = (ushort)s;
                int k = code[l]++;
                if (l > Fast)
                    continue;
                int r = 0;
                for (int i = 0; i < l; i++)
                    r |= ((k >> i) & 1) << (l - 1 - i);
                for (int i = r; i < 1 << Fast; i += 1 << l)
                    _fast[i] = (ushort)(s << 4 | l);
            }

            _count[0] = 0;
            Valid = true;
        }

        public int Decode(Inflater f)
        {
            f.Need(15);
            int e = _fast[(int)f._bits & ((1 << Fast) - 1)];
            if (e != 0)
            {
                int l = e & 15;
                if (l > f._n)
                    return -2;
                f._bits >>= l;
                f._n -= l;
                return e >> 4;
            }

            int code = 0, first = 0, index = 0;
            ulong b = f._bits;
            for (int l = 1; l < 16; l++)
            {
                if (l > f._n)
                    return -2;
                code |= (int)(b & 1);
                b >>= 1;
                int n = _count[l];
                if (code - n < first)
                {
                    f._bits >>= l;
                    f._n -= l;
                    return _symbol[index + (code - first)];
                }

                index += n;
                first = (first + n) << 1;
                code <<= 1;
            }

            return -1;
        }
    }

    ulong _bits;
    int _n;
    readonly byte[] _w = new byte[1 << 16];
    int _p;
    long _total;
    bool _tooBig;
    static readonly Lazy<(Table, Table)> FixedTables = new(() =>
    {
        var l = new byte[288];
        for (int i = 0; i < 288; i++)
            l[i] = (byte)(i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8);
        var d = new byte[32];
        Array.Fill(d, (byte)5);
        return (new Table(l, false), new Table(d, false));
    });
    void Need(int n)
    {
        while (_n < n)
        {
            int b = src.Next();
            if (b < 0)
                return;
            _bits |= (ulong)(uint)b << _n;
            _n += 8;
        }
    }

    int Take(int n)
    {
        if (n == 0)
            return 0;
        Need(n);
        if (_n < n)
            return -1;
        int v = (int)(_bits & ((1UL << n) - 1));
        _bits >>= n;
        _n -= n;
        return v;
    }

    // 창은 64KB이고 앞 절반이나 뒤 절반이 찰 때마다 내보낸다. 되돌아보는 거리는 32KB까지다.
    void Emit(byte b)
    {
        _w[_p++] = b;
        if (_p == 1 << 15)
            Send(0);
        else if (_p == 1 << 16)
        {
            Send(1 << 15);
            _p = 0;
        }
    }

    void Send(int from)
    {
        _total += 1 << 15;
        if (_total > maxOut)
        {
            _tooBig = true;
            return;
        }

        sink(_w.AsSpan(from, 1 << 15));
    }

    long Written => _total + (_p & 0x7FFF);
    public long Output { get; private set; }

    public InflateEnd Run()
    {
        var end = Blocks();
        if (_tooBig || end == InflateEnd.Ok && Written > maxOut)
            return InflateEnd.TooBig;
        int rest = _p & 0x7FFF;
        if (rest > 0)
            sink(_w.AsSpan(_p - rest, rest));
        Output = _total + rest;
        if (_n >= 8)
        {
            src.Back(_n / 8);
            _n = 0;
        }

        return end;
    }

    InflateEnd Blocks()
    {
        for (; ; )
        {
            int last = Take(1), type = Take(2);
            if (last < 0 || type < 0)
                return InflateEnd.Truncated;
            if (type == 3)
                return InflateEnd.Bad;
            if (type == 0)
            {
                int drop = _n & 7;
                _bits >>= drop;
                _n -= drop;
                int len = Take(16), inv = Take(16);
                if (len < 0 || inv < 0)
                    return InflateEnd.Truncated;
                if ((len ^ 0xFFFF) != inv)
                    return InflateEnd.Bad;
                for (; len > 0; len--)
                {
                    int b = _n >= 8 ? Take(8) : src.Next();
                    if (b < 0)
                        return InflateEnd.Truncated;
                    Emit((byte)b);
                    if (_tooBig)
                        return InflateEnd.TooBig;
                }
            }
            else
            {
                Table lit, dist;
                if (type == 1)
                    (lit, dist) = FixedTables.Value;
                else
                {
                    int nl = Take(5), nd = Take(5), nc = Take(4);
                    if (nl < 0 || nd < 0 || nc < 0)
                        return InflateEnd.Truncated;
                    nl += 257;
                    nd++;
                    nc += 4;
                    if (nl > 286 || nd > 30)
                        return InflateEnd.Bad;
                    var cl = new byte[19];
                    for (int i = 0; i < nc; i++)
                    {
                        int v = Take(3);
                        if (v < 0)
                            return InflateEnd.Truncated;
                        cl[Order[i]] = (byte)v;
                    }

                    var ct = new Table(cl, false);
                    if (!ct.Valid)
                        return InflateEnd.Bad;
                    var all = new byte[nl + nd];
                    for (int i = 0; i < all.Length;)
                    {
                        int s = ct.Decode(this);
                        if (s < 0)
                            return s == -2 ? InflateEnd.Truncated : InflateEnd.Bad;
                        if (s < 16)
                        {
                            all[i++] = (byte)s;
                            continue;
                        }

                        byte prev = 0;
                        if (s == 16)
                        {
                            if (i == 0)
                                return InflateEnd.Bad;
                            prev = all[i - 1];
                        }

                        int rep = Take(s == 16 ? 2 : s == 17 ? 3 : 7);
                        if (rep < 0)
                            return InflateEnd.Truncated;
                        rep += s == 18 ? 11 : 3;
                        if (i + rep > all.Length)
                            return InflateEnd.Bad;
                        while (rep-- > 0)
                            all[i++] = prev;
                    }

                    if (all[256] == 0)
                        return InflateEnd.Bad;
                    lit = new Table(all.AsSpan(0, nl), true);
                    dist = new Table(all.AsSpan(nl), true);
                    if (!lit.Valid || !dist.Valid)
                        return InflateEnd.Bad;
                }

                for (; ; )
                {
                    int s = lit.Decode(this);
                    if (s < 0)
                        return s == -2 ? InflateEnd.Truncated : InflateEnd.Bad;
                    if (s < 256)
                    {
                        Emit((byte)s);
                        if (_tooBig)
                            return InflateEnd.TooBig;
                        continue;
                    }

                    if (s == 256)
                        break;
                    s -= 257;
                    if (s >= 29)
                        return InflateEnd.Bad;
                    int x = Take(LenExtra[s]);
                    if (x < 0)
                        return InflateEnd.Truncated;
                    int len = LenBase[s] + x;
                    int d = dist.Decode(this);
                    if (d < 0)
                        return d == -2 ? InflateEnd.Truncated : InflateEnd.Bad;
                    if (d >= 30)
                        return InflateEnd.Bad;
                    x = Take(DistExtra[d]);
                    if (x < 0)
                        return InflateEnd.Truncated;
                    int back = DistBase[d] + x;
                    if (back > Written)
                        return InflateEnd.Bad;
                    for (; len > 0; len--)
                        Emit(_w[(_p - back) & 0xFFFF]);
                    if (_tooBig)
                        return InflateEnd.TooBig;
                }
            }

            if (last == 1)
                return InflateEnd.Ok;
        }
    }
}
