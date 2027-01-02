using System.Buffers.Binary;

namespace HackNyang.Frc.Check;
/// <summary>
/// JPEG를 처음부터 끝까지 풀어 보는 검사. 화소까지 만들지는 않고, 압축된 숫자를 하나도 빠짐없이 읽어
/// 그림 크기에 꼭 맞는 수의 조각이 나오고 정확히 끝 표시에서 멈추는지 본다.
/// JPEG에는 확인 값이 없다. 그래서 가운데가 다른 사진 조각으로 바뀌면 아주 드물게 숫자가 맞아떨어질 수 있다.
/// 그 비율은 docs/VERIFICATION.md에 재어 적었다.
/// </summary>
public static class JpegCheck
{
    const string Tool = "복구냥 JPEG 검사";
    sealed class Bad(string m) : Exception(m);
    sealed class Odd(string m) : Exception(m);
    sealed class Huff
    {
        const int Fast = 9;
        readonly ushort[] _fast = new ushort[1 << Fast];
        readonly int[] _max = new int[18], _delta = new int[17];
        readonly byte[] _v;
        public Huff(ReadOnlySpan<byte> counts, byte[] values)
        {
            _v = values;
            int code = 0, k = 0;
            for (int l = 1; l <= 16; l++)
            {
                _delta[l] = k - code;
                int n = counts[l - 1];
                if (code + n > 1 << l)
                    throw new Bad("압축 표가 잘못됐습니다.");
                for (int i = 0; i < n; i++, k++, code++)
                    if (l <= Fast)
                    {
                        int f = code << (Fast - l);
                        for (int j = 0; j < 1 << (Fast - l); j++)
                            _fast[f + j] = (ushort)(l << 8 | values[k]);
                    }

                _max[l] = n > 0 ? code << (16 - l) : l > 1 ? _max[l - 1] : 0;
                code <<= 1;
            }

            _max[17] = int.MaxValue;
        }

        public int Decode(Bits b)
        {
            int look = b.Peek16();
            int f = _fast[look >> (16 - Fast)];
            if (f != 0)
            {
                b.Skip(f >> 8);
                return f & 0xFF;
            }

            for (int l = Fast + 1; l <= 16; l++)
                if (look < _max[l])
                {
                    b.Skip(l);
                    int i = (look >> (16 - l)) + _delta[l];
                    if ((uint)i >= (uint)_v.Length)
                        break;
                    return _v[i];
                }

            throw new Bad("압축된 숫자가 표에 없습니다.");
        }
    }

    sealed class Bits(byte[] d, int end)
    {
        ulong _b;
        int _n, _fake;
        public int At;
        public void Start(int at)
        {
            At = at;
            _b = 0;
            _n = _fake = 0;
        }

        void Fill()
        {
            while (_n <= 48)
            {
                int v = 0;
                bool real = false;
                if (At < end)
                {
                    v = d[At];
                    if (v != 0xFF)
                    {
                        At++;
                        real = true;
                    }
                    else if (At + 1 < end && d[At + 1] == 0)
                    {
                        At += 2;
                        real = true;
                    }
                }

                if (!real)
                {
                    v = 0;
                    _fake += 8;
                } // 표시를 만나면 더 읽지 않는다. 뒤는 가짜 0으로 채우고 쓴 만큼 센다.

                _b = _b << 8 | (uint)v;
                _n += 8;
            }
        }

        public int Peek16()
        {
            if (_n < 16)
                Fill();
            return (int)(_b >> (_n - 16)) & 0xFFFF;
        }

        public void Skip(int n)
        {
            _n -= n;
            if (_n < _fake)
                throw new Bad("사진 자료가 모자랍니다.");
        }

        public int Take(int n)
        {
            if (n == 0)
                return 0;
            if (_n < n)
                Fill();
            int v = (int)(_b >> (_n - n)) & ((1 << n) - 1);
            Skip(n);
            return v;
        }

        /// <summary>한 덩어리의 끝. 남은 비트가 한 바이트보다 많으면 그림보다 자료가 많다는 뜻이다.</summary>
        public void Finish()
        {
            if (_n - _fake >= 8)
                throw new Bad("사진 자료가 그림 크기보다 많습니다.");
        }
    }

    sealed class Comp
    {
        public int Id, H, V, Q, Bw, Bh, Pw;
        public ulong[]? Mask;
        public int Pred, Td, Ta;
        public bool[] Seen = new bool[64];
    }

    sealed class State
    {
        public readonly Huff?[] Dc = new Huff?[4], Ac = new Huff?[4];
        public readonly int[] Q0 = new int[4];
        public readonly bool[] HasQ = new bool[4];
        public Comp[] C = [];
        public int W, H, Hm, Vm, Restart, Precision;
        public bool Progressive, Framed;
        public DateTime? Taken;
        public string? Camera;
        public List<(long At, long Size)> Mpf = [];
        /// <summary>그림은 끝까지 맞지만 통과라고 할 수 없는 까닭.</summary>
        public string? Doubt;
        public bool Inner, Thumbed, ThumbUnknown, BlankMetadata;
        /// <summary>사진과 상관없고 확인 값도 없어서 맞는지 볼 수 없는 내용의 길이.</summary>
        public long Unseen;
        public int Scans;
        public long BadAt = -1;
        public bool Hollow;
        public CancellationToken Cancel;
        public long Work;
    }

    /// <summary>나눠 그리기 JPEG은 작은 파일로도 끝없이 일을 시킬 수 있다. 1억 화소 사진을 열 번 나눠 그린 것보다 열 배쯤 많으면 그만둔다.</summary>
    const long MaxWork = 500_000_000;
    const int MaxScans = 500;

    public static CheckResult Run(byte[] d) => Run(d, default);
    public static CheckResult Run(byte[] d, CancellationToken cancel)
    {
        if (d.Length < 4 || d[0] != 0xFF || d[1] != 0xD8 || d[2] != 0xFF)
            return CheckResult.Broken(Tool, "JPEG 사진이 아닙니다.");
        var s = new State
        {
            Cancel = cancel
        };
        int end;
        try
        {
            end = Picture(d, 0, d.Length, s);
        }
        catch (Odd e)
        {
            return CheckResult.CannotCheck(Tool, e.Message, Info(s));
        }
        catch (Bad e)
        {
            if (!s.Framed || s.Scans == 0 && s.BadAt < 0)
                return CheckResult.Broken(Tool, "사진의 머리 부분을 읽을 수 없습니다.") with
                {
                    Raw = e.Message
                };
            string where = PngCheck.Percent(Math.Max(0, s.BadAt), d.Length);
            return CheckResult.Damaged(Tool, $"{where} 지점 뒤에서 오류가 발견됐습니다. 앞부분은 보일 수 있습니다.", Info(s)) with
            {
                Raw = $"{e.Message} (바이트 {s.BadAt})"
            };
        }

        string extra = (s.Thumbed ? (s.ThumbUnknown ? "작은 미리보기는 확인하지 못했습니다. " : s.Doubt == ThumbNote ? "작은 미리보기에 문제가 있습니다. " : "내장 미리보기도 읽었습니다. ") : "")
            + (s.Unseen > 0 ? $"제조사 자료 {Text.Size(s.Unseen)}는 내용이 맞는지 확인할 수 없습니다." : "");
        if (s.BlankMetadata)
            return CheckResult.Unsure(Tool, "큰 사진은 읽혔지만 제조사 자료에 비어 있는 구간이 있습니다. " + extra, Info(s));
        if (s.Hollow)
            return CheckResult.Unsure(Tool, "끝까지 읽히지만 가운데에 빈 자리(0)가 있습니다. 지워진 부분일 수 있으니 열어서 확인해 주세요.", Info(s));
        var r = end == d.Length ? CheckResult.Pass(Tool, false, Info(s)) : Trailer(d, end, s);
        if (r.State != Store.CheckState.FullPassed)
            return r;
        if (s.Mpf.Any(m => m.At >= end && m.At + m.Size > d.Length))
            return CheckResult.Unsure(Tool, "첫 사진은 끝까지 맞지만, 여러 장을 묶은 파일인데 뒤에 이어져야 할 사진이 없습니다. 뒤가 잘렸을 수 있습니다.", Info(s));
        if (s.Doubt is { } why)
            return CheckResult.Unsure(Tool, why + " " + extra, Info(s));
        return extra.Length == 0 ? r : r with { Reason = "큰 사진을 끝까지 읽었습니다. " + extra, OpaqueMetadata = s.Unseen > 0 };
    }

    /// <summary>Exif 안의 작은 미리보기도 끝까지 풀어 본다. 큰 사진이 멀쩡해도 여기가 깨졌으면 파일의 일부가 다른 내용으로 바뀐 것이다.</summary>
    static void Thumb(ReadOnlySpan<byte> t, State s)
    {
        if (s.Thumbed || Exif.Thumb(t) is not { } x)
            return;
        s.Thumbed = true; // 하나만 본다. 미리보기를 수천 개 넣어 끝없이 일을 시키지 못한다
        var d = t.Slice(x.At, x.Size).ToArray();
        var one = new State { Cancel = s.Cancel, Inner = true, Work = s.Work };
        try
        {
            if (d.Length > 3 && d[0] == 0xFF && d[1] == 0xD8)
                Picture(d, 0, d.Length, one);
            else
                s.Doubt ??= ThumbNote;
        }
        catch (Bad)
        {
            s.Doubt ??= ThumbNote;
        }
        catch (Odd)
        {
            s.ThumbUnknown = true;
        }

        s.Work = one.Work;
    }

    const string ThumbNote = "사진은 끝까지 맞지만, 안에 든 작은 미리보기가 깨져 있습니다. 파일의 일부가 다른 내용으로 바뀌었을 수 있으니 열어서 확인해 주세요.";
    /// <summary>설명 글 자리에 글이 아닌 내용이 있는지. 끝에 붙는 0은 흔하므로 뺀다.</summary>
    internal static bool NotText(ReadOnlySpan<byte> b)
    {
        foreach (byte c in b.TrimEnd((byte)0))
            if (c < 32 && c is not (9 or 10 or 13))
                return true;
        return false;
    }

    static MediaInfo Info(State s) => new(s.W, s.H, s.Taken, s.Camera, 0, s.Progressive ? "JPEG(여러 번 나눠 그리기)" : "JPEG");
    /// <summary>끝 표시 뒤에 무언가 더 있을 때. 휴대폰과 카메라가 붙이는 것으로 알려진 모양만 받아 준다.</summary>
    static CheckResult Trailer(byte[] d, int end, State s)
    {
        var rest = d.AsSpan(end);
        if (rest.IndexOfAnyExcept((byte)0) < 0)
            return rest.Length <= 65536 ? CheckResult.Pass(Tool, false, Info(s)) : CheckResult.Unsure(Tool, $"사진은 끝까지 맞지만, 뒤에 빈 내용 {Text.Size(rest.Length)}가 더 붙어 있습니다.", Info(s));
        int at = end;
        // 여러 장 묶음(MPF): 앞 사진 안에 적힌 자리와 크기대로 뒤 사진도 모두 검사한다.
        foreach (var (start, size) in s.Mpf.OrderBy(m => m.At))
        {
            if (start < at || start + size > d.Length)
                continue;
            if (d.AsSpan(at, (int)(start - at)).IndexOfAnyExcept((byte)0) >= 0)
                break;
            try
            {
                var one = new State { Cancel = s.Cancel, Work = s.Work };
                int e = Picture(d, (int)start, (int)(start + size), one);
                s.Doubt ??= one.Doubt;
                s.Work = one.Work;
                if (d.AsSpan(e, (int)(start + size) - e).IndexOfAnyExcept((byte)0) >= 0)
                    break;
            }
            catch (Odd e)
            {
                return CheckResult.CannotCheck(Tool, "첫 사진은 끝까지 맞지만, 함께 들어 있는 다른 사진은 검사하지 못했습니다. " + e.Message, Info(s));
            }
            catch (Bad)
            {
                return CheckResult.Damaged(Tool, "첫 사진은 끝까지 맞지만, 함께 들어 있는 다른 크기의 사진이 깨졌습니다.", Info(s));
            }

            at = (int)(start + size);
        }

        if (at == d.Length || d.AsSpan(at).IndexOfAnyExcept((byte)0) < 0 && d.Length - at <= 65536)
            return CheckResult.Pass(Tool, false, Info(s));
        if (SamsungTail(d, at))
            return CheckResult.Pass(Tool, false, Info(s));
        return CheckResult.Unsure(Tool, $"사진은 끝까지 맞지만, 뒤에 복구냥이 모르는 내용 {Text.Size(d.Length - at)}가 더 붙어 있습니다.", Info(s));
    }

    /// <summary>삼성 휴대폰이 사진 뒤에 붙이는 표. 모든 칸이 빈틈없이 이어질 때만 인정한다.</summary>
    static bool SamsungTail(byte[] d, int from)
    {
        if (d.Length - from < 24 || !d.AsSpan(d.Length - 4).SequenceEqual("SEFT"u8))
            return false;
        long len = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(d.Length - 8)), head = d.Length - 8 - len;
        if (head < from || len < 12 || !d.AsSpan((int)head, 4).SequenceEqual("SEFH"u8))
            return false;
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan((int)head + 8));
        if (n is 0 or > 200 || 12 + n * 12L != len)
            return false;
        var blocks = new List<(long At, long Size)>();
        for (int i = 0; i < n; i++)
        {
            var e = d.AsSpan((int)head + 12 + i * 12);
            long back = BinaryPrimitives.ReadUInt32LittleEndian(e[4..]), size = BinaryPrimitives.ReadUInt32LittleEndian(e[8..]);
            if (head - back < from || size > back)
                return false;
            if (!d.AsSpan((int)(head - back) + 2, 2).SequenceEqual(e.Slice(2, 2)))
                return false;
            blocks.Add((head - back, size));
        }

        long at = from;
        foreach (var (a, z) in blocks.OrderBy(b => b.At))
        {
            if (a != at)
                return false;
            at += z;
        }

        return at == head;
    }

    static int Picture(byte[] d, int start, int limit, State s)
    {
        int at = start + 2;
        for (; ; )
        {
            if (at >= limit)
            {
                s.BadAt = at;
                throw new Bad("끝 표시가 없습니다.");
            }

            if (d[at] != 0xFF)
            {
                s.BadAt = at;
                throw new Bad("표시가 있어야 할 자리에 다른 내용이 있습니다.");
            }

            while (at < limit && d[at] == 0xFF)
                at++;
            if (at >= limit)
            {
                s.BadAt = at;
                throw new Bad("끝 표시가 없습니다.");
            }

            int m = d[at++];
            if (m == 0xD9)
            {
                if (s.Scans == 0)
                    throw new Bad("그림 자료가 없습니다.");
                if (s.C.Any(c => !c.Seen[0]))
                {
                    s.BadAt = at;
                    throw new Bad("색 자료가 빠져 있습니다.");
                }

                return at;
            }

            if (m is 0x00 or 0x01 or (>= 0xD0 and <= 0xD8))
            {
                s.BadAt = at;
                throw new Bad("있을 수 없는 표시입니다.");
            }

            if (at + 2 > limit)
            {
                s.BadAt = at;
                throw new Bad("도중에 끊겼습니다.");
            }

            int len = d[at] << 8 | d[at + 1];
            if (len < 2 || at + len > limit)
            {
                s.BadAt = at;
                throw new Bad("조각 길이가 잘못됐습니다.");
            }

            var seg = d.AsSpan(at + 2, len - 2);
            int segAt = at + 2;
            at += len;
            if (!s.Inner && m is >= 0xE3 and <= 0xEF)
            {
                s.Unseen += seg.Length;
                for (int p = (512 - segAt % 512) % 512; p + 512 <= seg.Length; p += 512)
                    if (seg.Slice(p, 512).IndexOfAnyExcept((byte)0) < 0) s.BlankMetadata = true;
            }
            try
            {
                switch (m)
                {
                    case 0xDB:
                        Quant(seg, s);
                        break;
                    case 0xC4:
                        Tables(seg, s);
                        break;
                    case 0xDD:
                        if (seg.Length != 2)
                            throw new Bad("다시 시작 간격이 잘못됐습니다.");
                        s.Restart = seg[0] << 8 | seg[1];
                        break;
                    case 0xC0 or 0xC1 or 0xC2:
                        Frame(seg, s, m == 0xC2);
                        break;
                    case 0xC3 or (>= 0xC5 and <= 0xC7) or (>= 0xC9 and <= 0xCF) or 0xDC or 0xDE or 0xDF:
                        throw new Odd("복구냥이 아직 검사하지 못하는 방식의 JPEG 사진입니다.");
                    case 0xE1 when seg.StartsWith("Exif\0\0"u8) && s.Taken is null:
                        (s.Taken, s.Camera) = Exif.Read(seg[6..]);
                        if (!s.Inner)
                            Thumb(seg[6..], s);
                        break;
                    case 0xFE when seg.Length >= 256 && NotText(seg):
                        s.Doubt ??= "사진은 끝까지 맞지만, 설명 글이 있어야 할 자리에 글이 아닌 내용이 있습니다. 파일의 일부가 다른 내용으로 바뀌었을 수 있으니 열어서 확인해 주세요.";
                        break;
                    case 0xE2 when seg.StartsWith("MPF\0"u8):
                        ReadMpf(seg[4..], segAt + 4, s);
                        break;
                    case 0xDA:
                        at = Scan(d, seg, at, limit, s);
                        s.Scans++;
                        break;
                }
            }
            catch (Exception e) when (e is Bad && s.BadAt < 0)
            {
                s.BadAt = segAt;
                throw;
            }
        }
    }

    static void ReadMpf(ReadOnlySpan<byte> t, long origin, State s)
    {
        if (t.Length < 8)
            return;
        bool le = t[0] == 'I';
        long U32(ReadOnlySpan<byte> x, long at) => at + 4 > x.Length ? 0 : le ? BinaryPrimitives.ReadUInt32LittleEndian(x[(int)at..]) : BinaryPrimitives.ReadUInt32BigEndian(x[(int)at..]);
        int U16(ReadOnlySpan<byte> x, long at) => at + 2 > x.Length ? 0 : le ? BinaryPrimitives.ReadUInt16LittleEndian(x[(int)at..]) : BinaryPrimitives.ReadUInt16BigEndian(x[(int)at..]);
        long ifd = U32(t, 4);
        int n = U16(t, ifd);
        for (int i = 0; i < n && i < 32; i++)
        {
            long e = ifd + 2 + i * 12;
            if (U16(t, e) != 0xB002)
                continue;
            long count = U32(t, e + 4) / 16, at = U32(t, e + 8);
            for (int k = 1; k < count && k < 64; k++)
            {
                long size = U32(t, at + k * 16 + 4), off = U32(t, at + k * 16 + 8);
                if (size > 0 && off > 0)
                    s.Mpf.Add((origin + off, size));
            }
        }
    }

    static void Quant(ReadOnlySpan<byte> g, State s)
    {
        while (g.Length > 0)
        {
            int p = g[0] >> 4, t = g[0] & 15, n = p == 0 ? 64 : 128;
            if (p > 1 || t > 3 || g.Length < 1 + n)
                throw new Bad("양자화 표가 잘못됐습니다.");
            for (int i = 0; i < 64; i++)
                if ((p == 0 ? g[1 + i] : g[1 + i * 2] << 8 | g[2 + i * 2]) == 0)
                    throw new Bad("양자화 표가 잘못됐습니다.");
            s.Q0[t] = p == 0 ? g[1] : g[1] << 8 | g[2];
            s.HasQ[t] = true;
            g = g[(1 + n)..];
        }
    }

    static void Tables(ReadOnlySpan<byte> g, State s)
    {
        while (g.Length > 0)
        {
            if (g.Length < 17)
                throw new Bad("압축 표가 잘못됐습니다.");
            int c = g[0] >> 4, t = g[0] & 15, n = 0;
            for (int i = 1; i <= 16; i++)
                n += g[i];
            if (c > 1 || t > 3 || n > 256 || g.Length < 17 + n)
                throw new Bad("압축 표가 잘못됐습니다.");
            var h = new Huff(g.Slice(1, 16), g.Slice(17, n).ToArray());
            if (c == 0)
                s.Dc[t] = h;
            else
                s.Ac[t] = h;
            g = g[(17 + n)..];
        }
    }

    static void Frame(ReadOnlySpan<byte> g, State s, bool progressive)
    {
        if (s.Framed)
            throw new Bad("그림 정보가 두 번 나옵니다.");
        if (g.Length < 6)
            throw new Bad("그림 정보가 잘못됐습니다.");
        s.Precision = g[0];
        s.H = g[1] << 8 | g[2];
        s.W = g[3] << 8 | g[4];
        int n = g[5];
        s.Progressive = progressive;
        if (s.H == 0)
            throw new Odd("복구냥이 아직 검사하지 못하는 방식의 JPEG 사진입니다.");
        if (s.Precision is not (8 or 12) || s.W == 0 || n is 0 or > 4 || g.Length != 6 + n * 3)
            throw new Bad("그림 정보가 잘못됐습니다.");
        s.C = new Comp[n];
        for (int i = 0; i < n; i++)
        {
            var c = new Comp
            {
                Id = g[6 + i * 3],
                H = g[7 + i * 3] >> 4,
                V = g[7 + i * 3] & 15,
                Q = g[8 + i * 3]
            };
            if (c.H is 0 or > 4 || c.V is 0 or > 4 || c.Q > 3)
                throw new Bad("그림 정보가 잘못됐습니다.");
            s.C[i] = c;
        }

        s.Hm = s.C.Max(c => c.H);
        s.Vm = s.C.Max(c => c.V);
        int mx = (s.W + 8 * s.Hm - 1) / (8 * s.Hm), my = (s.H + 8 * s.Vm - 1) / (8 * s.Vm);
        if ((long)mx * my * s.C.Sum(c => c.H * c.V) > 1L << 26)
            throw new Odd("사진이 너무 커서 검사하지 않았습니다.");
        foreach (var c in s.C)
        {
            c.Bw = ((s.W * c.H + s.Hm - 1) / s.Hm + 7) / 8;
            c.Bh = ((s.H * c.V + s.Vm - 1) / s.Vm + 7) / 8;
            c.Pw = mx * c.H;
            if (progressive)
                c.Mask = new ulong[(long)c.Pw * my * c.V];
        }

        s.Framed = true;
    }

    static int Scan(byte[] d, ReadOnlySpan<byte> g, int at, int limit, State s)
    {
        if (!s.Framed || g.Length < 1)
            throw new Bad("그림 정보보다 자료가 먼저 나옵니다.");
        int n = g[0];
        if (n is 0 or > 4 || g.Length != 4 + n * 2)
            throw new Bad("자료의 머리가 잘못됐습니다.");
        var cs = new Comp[n];
        for (int i = 0; i < n; i++)
        {
            int id = g[1 + i * 2];
            cs[i] = s.C.FirstOrDefault(c => c.Id == id) ?? throw new Bad("없는 색을 가리킵니다.");
            cs[i].Td = g[2 + i * 2] >> 4;
            cs[i].Ta = g[2 + i * 2] & 15;
            if (cs[i].Td > 3 || cs[i].Ta > 3 || !s.HasQ[cs[i].Q])
                throw new Bad("없는 표를 가리킵니다.");
        }

        if (cs.Distinct().Count() != n)
            throw new Bad("같은 색이 두 번 나옵니다.");
        int ss = g[1 + n * 2], se = g[2 + n * 2], ah = g[3 + n * 2] >> 4, al = g[3 + n * 2] & 15;
        if (s.Progressive ? ss > se || se > 63 || ss == 0 && se != 0 || ss > 0 && n > 1 || al > 13 || ah > 0 && ah != al + 1 : ss != 0 || se != 63 || ah != 0 || al != 0)
            throw new Bad("자료의 머리가 잘못됐습니다.");
        bool needDc = ss == 0 && ah == 0, needAc = se > 0;
        foreach (var c in cs)
        {
            if (needDc && s.Dc[c.Td] is null || needAc && s.Ac[c.Ta] is null)
                throw new Bad("없는 표를 가리킵니다.");
            if (s.Progressive)
            {
                if (ss > 0 && !c.Seen[0] || (ah > 0) != c.Seen[ss])
                    throw new Bad("자료의 순서가 잘못됐습니다.");
            }
            else if (c.Seen[0])
                throw new Bad("같은 색 자료가 두 번 나옵니다.");
            for (int k = ss; k <= se; k++)
                c.Seen[k] = true;
        }

        var b = new Bits(d, limit);
        b.Start(at);
        int mx = (s.W + 8 * s.Hm - 1) / (8 * s.Hm), my = (s.H + 8 * s.Vm - 1) / (8 * s.Vm);
        int cols = n == 1 ? cs[0].Bw : mx, rows = n == 1 ? cs[0].Bh : my, eob = 0, rst = 0;
        long total = (long)cols * rows, left = s.Restart;
        if (s.Scans >= MaxScans || (s.Work += total) > MaxWork)
            throw new Odd("지나치게 여러 번 나눠 그린 사진이라 검사하지 않았습니다.");
        foreach (var c in cs)
            c.Pred = 0;
        try
        {
            for (long i = 0; i < total; i++)
            {
                if ((i & 0xFFF) == 0)
                    s.Cancel.ThrowIfCancellationRequested();
                if (s.Restart > 0 && left-- == 0)
                {
                    if (eob != 0)
                        throw new Bad("자료의 끝이 맞지 않습니다.");
                    b.Finish();
                    int p = b.At;
                    while (p + 1 < limit && d[p] == 0xFF && d[p + 1] == 0xFF)
                        p++;
                    if (p + 1 >= limit || d[p] != 0xFF || d[p + 1] != 0xD0 + rst)
                        throw new Bad("다시 시작 표시가 순서대로 나오지 않습니다.");
                    rst = (rst + 1) & 7;
                    b.Start(p + 2);
                    foreach (var c in cs)
                        c.Pred = 0;
                    left = s.Restart - 1;
                }

                int x = (int)(i % cols), y = (int)(i / cols);
                if (n == 1)
                    Block(b, s, cs[0], x, y, ss, se, ah, al, ref eob);
                else
                    foreach (var c in cs)
                        for (int v = 0; v < c.V; v++)
                            for (int h = 0; h < c.H; h++)
                                Block(b, s, c, x * c.H + h, y * c.V + v, ss, se, ah, al, ref eob);
            }

            if (eob != 0)
                throw new Bad("자료의 끝이 맞지 않습니다.");
            b.Finish();
        }
        catch (Bad)
        {
            s.BadAt = b.At;
            throw;
        }

        // 압축된 사진 자료 안에서 512바이트 칸 하나가 통째로 0이면, 지워진 자리가 우연히 맞아떨어졌을 수 있다. (2026-12-25 망가뜨리기 시험에서 찾음)
        for (int p = (at + 511) / 512 * 512; p + 512 <= b.At; p += 512)
            if (d.AsSpan(p, 512).IndexOfAnyExcept((byte)0) < 0)
            {
                s.Hollow = true;
                break;
            }

        return b.At;
    }

    static int Extend(int v, int n) => n == 0 ? 0 : v < 1 << (n - 1) ? v - (1 << n) + 1 : v;
    static void Block(Bits b, State s, Comp c, int x, int y, int ss, int se, int ah, int al, ref int eob)
    {
        if (!s.Progressive)
        {
            Dc(b, s, c, 0);
            var h = s.Ac[c.Ta]!;
            int top = s.Precision == 8 ? 10 : 14;
            for (int k = 1; k < 64;)
            {
                int rs = h.Decode(b), r = rs >> 4, z = rs & 15;
                if (z == 0)
                {
                    if (r == 15)
                    {
                        k += 16;
                        if (k > 64)
                            throw new Bad("조각 안의 숫자가 너무 많습니다.");
                        continue;
                    }

                    if (r != 0)
                        throw new Bad("있을 수 없는 숫자입니다.");
                    break;
                }

                k += r;
                if (k > 63 || z > top)
                    throw new Bad("조각 안의 숫자가 너무 많습니다.");
                b.Take(z);
                k++;
            }

            return;
        }

        ref ulong mask = ref c.Mask![(long)y * c.Pw + x];
        if (ss == 0)
        {
            if (ah == 0)
                Dc(b, s, c, al);
            else
                b.Take(1);
            return;
        }

        var t = s.Ac[c.Ta]!;
        if (ah == 0)
        {
            if (eob > 0)
            {
                eob--;
                return;
            }

            for (int k = ss; k <= se;)
            {
                int rs = t.Decode(b), r = rs >> 4, z = rs & 15;
                if (z == 0)
                {
                    if (r == 15)
                    {
                        k += 16;
                        if (k > 64)
                            throw new Bad("조각 안의 숫자가 너무 많습니다.");
                        continue;
                    }

                    eob = (1 << r) + b.Take(r) - 1;
                    break;
                }

                k += r;
                if (k > se || z > 14)
                    throw new Bad("조각 안의 숫자가 너무 많습니다.");
                b.Take(z);
                mask |= 1UL << k;
                k++;
            }

            return;
        }

        int q = ss;
        if (eob == 0)
            for (; q <= se; q++)
            {
                int rs = t.Decode(b), r = rs >> 4, z = rs & 15;
                if (z == 0)
                {
                    if (r < 15)
                    {
                        eob = (1 << r) + b.Take(r);
                        break;
                    }
                }
                else
                {
                    if (z != 1)
                        throw new Bad("있을 수 없는 숫자입니다.");
                    b.Take(1);
                }

                while (q <= se)
                {
                    if ((mask >> q & 1) != 0)
                        b.Take(1);
                    else if (--r < 0)
                        break;
                    q++;
                }

                if (z != 0)
                {
                    if (q > se)
                        throw new Bad("조각 안의 숫자가 너무 많습니다.");
                    mask |= 1UL << q;
                }
            }

        if (eob > 0)
        {
            for (; q <= se; q++)
                if ((mask >> q & 1) != 0)
                    b.Take(1);
            eob--;
        }
    }

    static void Dc(Bits b, State s, Comp c, int al)
    {
        int t = s.Dc[c.Td]!.Decode(b);
        if (t > (s.Precision == 8 ? 11 : 15))
            throw new Bad("있을 수 없는 숫자입니다.");
        c.Pred += Extend(b.Take(t), t);
        long value = (long)(c.Pred << al) * s.Q0[c.Q], limit = (s.Precision == 8 ? 1024 : 16384) * 5 / 4 + 2 * s.Q0[c.Q];
        if (value > limit || value < -limit)
            throw new Bad("밝기가 있을 수 없는 값입니다.");
    }
}
