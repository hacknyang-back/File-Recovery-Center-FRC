using System.Buffers.Binary;
using System.Text;

namespace HackNyang.Frc.Learn;

public enum ForgeFs
{
    Fat32,
    ExFat
}

/// <summary>
/// 관리자 권한도 진짜 USB도 없이 시험용 디스크 이미지를 만든다. 파일을 쓰고, 조각내고, 지우고, 덮어쓰는 일을
/// 실제 파일시스템 모양 그대로 흉내 낸다. 배움터의 예제 이미지와 자동 시험이 같은 코드를 쓴다.
/// 쓰는 곳은 이미지 "파일"뿐이다. 장치 경로는 받지 않는다.
/// </summary>
public sealed class ImageForge : IDisposable
{
    sealed class Dir
    {
        public List<byte[]> Entries = [];
        public List<uint> Clusters = [];
        public Dictionary<string, Dir> Sub = new(StringComparer.OrdinalIgnoreCase);
        public int ShortNames;
    }

    sealed record Item(Dir Dir, int First, int Count, List<uint> Clusters);
    readonly FileStream _s;
    readonly ForgeFs _fs;
    readonly int _cluster;
    readonly long _vol, _fatAt, _heap;
    readonly uint _count;
    readonly long _fatBytes, _volSize;
    readonly uint[] _fat;
    readonly bool[] _used;
    readonly Dir _root = new();
    readonly Dictionary<string, Item> _files = new(StringComparer.OrdinalIgnoreCase);
    uint _next = 2, _bitmapAt;
    int _bitmapClusters;
    bool _saved;
    static readonly DateTime When = new(2026, 12, 12, 12, 0, 0);
    public ImageForge(string path, ForgeFs fs, long size = 48L << 20, int cluster = 512, bool partitioned = true)
    {
        string full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("이미지 파일만 만들 수 있습니다.");
        _fs = fs;
        _cluster = cluster;
        _vol = partitioned ? 65536 : 0;
        _volSize = size - _vol;
        long reserved = fs == ForgeFs.Fat32 ? 32 * 512 : 128 * 512;
        int copies = fs == ForgeFs.Fat32 ? 2 : 1;
        long clusters = (_volSize - reserved) / cluster;
        for (; ; clusters--)
        {
            _fatBytes = ((clusters + 2) * 4 + 511) / 512 * 512;
            long heap = reserved + copies * _fatBytes;
            heap = (heap + cluster - 1) / cluster * cluster;
            if (fs == ForgeFs.Fat32)
                heap = reserved + copies * _fatBytes;
            if (heap + clusters * cluster <= _volSize)
            {
                _heap = _vol + heap;
                break;
            }
        }

        if (fs == ForgeFs.Fat32 && clusters < 65525)
            throw new ArgumentException("FAT32로 만들기에는 너무 작습니다.");
        _count = (uint)clusters;
        _fatAt = _vol + reserved;
        _fat = new uint[_count + 2];
        _used = new bool[_count + 2];
        _fat[0] = fs == ForgeFs.Fat32 ? 0x0FFFFFF8 : 0xFFFFFFF8;
        _fat[1] = 0xFFFFFFFF;
        _used[0] = _used[1] = true;
        _s = new FileStream(full, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
        _s.SetLength(size);
        if (partitioned)
            Mbr();
        if (fs == ForgeFs.ExFat)
        {
            _bitmapClusters = (int)(((_count + 7) / 8 + cluster - 1) / cluster);
            var bm = Take(_bitmapClusters, 1, 0, true);
            _bitmapAt = bm[0];
            Chain(bm);
            byte[] up = Upcase();
            var uc = Take((up.Length + cluster - 1) / cluster, 1, 0, true);
            Chain(uc);
            Put(uc, up);
            byte[] e1 = new byte[32];
            e1[0] = 0x81;
            U32(e1, 20, _bitmapAt);
            U64(e1, 24, (_count + 7) / 8);
            byte[] e2 = new byte[32];
            e2[0] = 0x82;
            uint sum = 0;
            foreach (byte b in up)
                sum = (sum << 31 | sum >> 1) + b;
            U32(e2, 4, sum);
            U32(e2, 20, uc[0]);
            U64(e2, 24, (ulong)up.Length);
            byte[] label = new byte[32];
            label[0] = 0x83;
            label[1] = 3;
            Encoding.Unicode.GetBytes("FRC").CopyTo(label, 2);
            _root.Entries.AddRange([label, e1, e2]);
        }
        else
            _root.Entries.Add(ShortEntry("FRC        ", 0x08, 0, 0));
        Grow(_root);
    }

    static void U16(byte[] b, int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(at), (ushort)v);
    static void U32(byte[] b, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(at), v);
    static void U64(byte[] b, int at, ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(at), v);
    void At(long pos, ReadOnlySpan<byte> data)
    {
        _s.Position = pos;
        _s.Write(data);
    }

    long Where(uint cluster) => _heap + (long)(cluster - 2) * _cluster;
    void Mbr()
    {
        var b = new byte[512];
        b[446 + 4] = (byte)(_fs == ForgeFs.Fat32 ? 0x0C : 0x07);
        U32(b, 446 + 8, (uint)(_vol / 512));
        U32(b, 446 + 12, (uint)(_volSize / 512));
        b[446 + 1] = 0xFE;
        b[446 + 2] = b[446 + 3] = 0xFF;
        b[446 + 5] = 0xFE;
        b[446 + 6] = b[446 + 7] = 0xFF;
        b[510] = 0x55;
        b[511] = 0xAA;
        At(0, b);
    }

    /// <summary>빈 자리를 고른다. reuse면 앞에서부터(지운 자리를 다시 쓴다), 아니면 마지막으로 쓴 자리 뒤에서부터.</summary>
    List<uint> Take(int n, int fragments, int gap, bool reuse)
    {
        var r = new List<uint>();
        if (n == 0)
            return r;
        fragments = Math.Clamp(fragments, 1, n);
        uint at = reuse ? 2 : _next;
        for (int f = 0; f < fragments; f++)
        {
            int need = n * (f + 1) / fragments - n * f / fragments;
            for (; ; at++) // 이어진 빈 자리 찾기
            {
                if (at + need > _count + 2)
                    throw new IOException("이미지에 빈 자리가 없습니다.");
                int k = 0;
                while (k < need && !_used[at + k])
                    k++;
                if (k == need)
                    break;
                at += (uint)k;
            }

            for (int k = 0; k < need; k++)
            {
                _used[at] = true;
                r.Add(at++);
            }

            at += (uint)gap;
        }

        if (at > _next)
            _next = Math.Min(at, _count + 1);
        return r;
    }

    void Chain(List<uint> c)
    {
        for (int i = 0; i < c.Count; i++)
            _fat[c[i]] = i + 1 < c.Count ? c[i + 1] : _fs == ForgeFs.Fat32 ? 0x0FFFFFFF : 0xFFFFFFFF;
    }

    void Put(List<uint> c, ReadOnlySpan<byte> data)
    {
        for (int i = 0; i < c.Count; i++)
        {
            var part = data.Slice(i * _cluster, Math.Min(_cluster, data.Length - i * _cluster));
            At(Where(c[i]), part);
            if (part.Length < _cluster)
                At(Where(c[i]) + part.Length, new byte[_cluster - part.Length]);
        }
    }

    void Grow(Dir d)
    {
        int need = Math.Max(1, ((d.Entries.Count + 1) * 32 + _cluster - 1) / _cluster);
        while (d.Clusters.Count < need)
            d.Clusters.AddRange(Take(1, 1, 0, false));
        Chain(d.Clusters);
    }

    Dir Folder(string path)
    {
        Dir d = _root;
        foreach (string p in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!d.Sub.TryGetValue(p, out var n))
            {
                n = new Dir();
                n.Clusters.AddRange(Take(1, 1, 0, false));
                Chain(n.Clusters);
                if (_fs == ForgeFs.Fat32)
                {
                    n.Entries.Add(ShortEntry(".          ", 0x10, n.Clusters[0], 0));
                    n.Entries.Add(ShortEntry("..         ", 0x10, d == _root ? 0 : d.Clusters[0], 0));
                }

                Entry(d, p, 0x10, n.Clusters, _cluster, contiguous: true);
                d.Sub[p] = n;
            }

            d = n;
        }

        return d;
    }

    /// <summary>파일을 쓴다. fragments가 2 이상이면 gap 클러스터씩 띄워 조각낸다.</summary>
    public void Write(string path, ReadOnlySpan<byte> data, int fragments = 1, int gap = 1, bool reuse = false)
    {
        int cut = path.LastIndexOf('\\');
        Dir d = Folder(cut < 0 ? "" : path[..cut]);
        string name = path[(cut + 1)..];
        var c = Take((data.Length + _cluster - 1) / _cluster, fragments, gap, reuse);
        bool one = true;
        for (int i = 1; i < c.Count; i++)
            one &= c[i] == c[i - 1] + 1;
        if (_fs == ForgeFs.Fat32 || !one)
            Chain(c);
        Put(c, data);
        int first = d.Entries.Count;
        Entry(d, name, 0x20, c, data.Length, one);
        _files[path] = new Item(d, first, d.Entries.Count - first, c);
    }

    /// <summary>Windows처럼 지운다. 내용은 그대로 두고 이름 칸에 지운 표시를 하고 자리를 비운다.</summary>
    public void Delete(string path)
    {
        var f = _files[path];
        _files.Remove(path);
        _gone[path] = f;
        for (int i = f.First; i < f.First + f.Count; i++)
            if (_fs == ForgeFs.Fat32)
                f.Dir.Entries[i][0] = 0xE5;
            else
                f.Dir.Entries[i][0] &= 0x7F;
        foreach (uint c in f.Clusters)
        {
            _used[c] = false;
            if (_fs == ForgeFs.Fat32)
                _fat[c] = 0;
        }
    }

    readonly Dictionary<string, Item> _gone = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>파일의 내용이 이미지의 어느 바이트에 놓였는지. 채점의 정답은 결과가 아니라 이 자리에서 나온다.</summary>
    public List<(long Start, long Length)> Where(string path, long size)
    {
        var runs = new List<(long Start, long Length)>();
        foreach (uint c in (_files.GetValueOrDefault(path) ?? _gone[path]).Clusters)
        {
            long n = Math.Min(_cluster, size);
            size -= n;
            if (runs.Count > 0 && runs[^1].Start + runs[^1].Length == Where(c))
                runs[^1] = (runs[^1].Start, runs[^1].Length + n);
            else
                runs.Add((Where(c), n));
        }

        return runs;
    }

    /// <summary>지운 파일이 있던 자리의 앞부분을 다른 내용으로 덮는다. 새 파일이 그 자리를 다시 쓴 상황이다. 새 파일의 이름은 남기지 않는다.</summary>
    public void Overwrite(string deleted, ReadOnlySpan<byte> data) => Put(_gone[deleted].Clusters.Take((data.Length + _cluster - 1) / _cluster).ToList(), data);
    void Entry(Dir d, string name, byte attr, List<uint> c, long size, bool contiguous)
    {
        if (_fs == ForgeFs.ExFat)
        {
            byte[] utf = Encoding.Unicode.GetBytes(name);
            int parts = (utf.Length + 29) / 30;
            var set = new List<byte[]>();
            var e = new byte[32];
            e[0] = 0x85;
            e[1] = (byte)(1 + parts);
            U16(e, 4, attr);
            foreach (int at in new[]
            {
                8,
                12,
                16
            }

            )
                U32(e, at, Dos(When));
            e[22] = e[23] = e[24] = 0x80 | 36;
            set.Add(e);
            var s = new byte[32];
            s[0] = 0xC0;
            s[1] = (byte)(c.Count == 0 ? 1 : contiguous ? 3 : 1);
            s[3] = (byte)(utf.Length / 2);
            U16(s, 4, Hash(name));
            U64(s, 8, (ulong)size);
            U32(s, 20, c.Count > 0 ? c[0] : 0);
            U64(s, 24, (ulong)size);
            set.Add(s);
            for (int i = 0; i < parts; i++)
            {
                var n = new byte[32];
                n[0] = 0xC1;
                utf.AsSpan(i * 30, Math.Min(30, utf.Length - i * 30)).CopyTo(n.AsSpan(2));
                set.Add(n);
            }

            ushort sum = 0;
            for (int i = 0; i < set.Count; i++)
                for (int j = 0; j < 32; j++)
                    if (i > 0 || j is not (2 or 3))
                        sum = (ushort)((ushort)(sum << 15 | sum >> 1) + set[i][j]);
            U16(e, 2, sum);
            d.Entries.AddRange(set);
        }
        else
        {
            string shortName = Short(name, d, out bool needLong);
            if (needLong)
            {
                byte sum = 0;
                foreach (char ch in shortName)
                    sum = (byte)((sum << 7 | sum >> 1) + (byte)ch);
                int parts = (name.Length + 12) / 13;
                int[] at = [1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30];
                for (int p = parts; p >= 1; p--)
                {
                    var l = new byte[32];
                    l[0] = (byte)(p | (p == parts ? 0x40 : 0));
                    l[11] = 0x0F;
                    l[13] = sum;
                    for (int i = 0; i < 13; i++)
                    {
                        int k = (p - 1) * 13 + i;
                        U16(l, at[i], k < name.Length ? name[k] : k == name.Length ? 0 : 0xFFFF);
                    }

                    d.Entries.Add(l);
                }
            }

            d.Entries.Add(ShortEntry(shortName, attr, c.Count > 0 ? c[0] : 0, attr == 0x10 ? 0 : (uint)size));
        }

        Grow(d);
    }

    static string Short(string name, Dir d, out bool needLong)
    {
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name).TrimStart('.');
        bool ok(string s) => s.All(ch => ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');
        needLong = !(stem.Length is > 0 and <= 8 && ext.Length <= 3 && ok(stem) && ok(ext));
        if (!needLong)
            return stem.PadRight(8) + ext.PadRight(3);
        string clean(string s, int n) => new([.. s.ToUpperInvariant().Where(ch => ch is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_').Take(n)]);
        string tail = "~" + ++d.ShortNames, head = clean(stem, 8 - tail.Length);
        if (head.Length == 0)
            head = "F";
        return (head + tail).PadRight(8) + clean(ext, 3).PadRight(3);
    }

    static byte[] ShortEntry(string name11, byte attr, uint cluster, uint size)
    {
        var b = new byte[32];
        Encoding.ASCII.GetBytes(name11).CopyTo(b, 0);
        b[11] = attr;
        uint dos = Dos(When);
        U32(b, 14, dos);
        U16(b, 18, (int)(dos >> 16));
        U32(b, 22, dos);
        U16(b, 20, (int)(cluster >> 16));
        U16(b, 26, (int)(cluster & 0xFFFF));
        U32(b, 28, size);
        return b;
    }

    static uint Dos(DateTime t) => (uint)((t.Year - 1980) << 25 | t.Month << 21 | t.Day << 16 | t.Hour << 11 | t.Minute << 5 | t.Second / 2);
    static ushort Hash(string name)
    {
        ushort h = 0;
        foreach (byte b in Encoding.Unicode.GetBytes(name.ToUpperInvariant()))
            h = (ushort)((ushort)(h << 15 | h >> 1) + b);
        return h;
    }

    /// <summary>앞 128글자만 적고 나머지는 "그대로"라고 줄여 적은 대문자 표.</summary>
    static byte[] Upcase()
    {
        var b = new byte[132 * 2];
        for (int i = 0; i < 128; i++)
            U16(b, i * 2, i is >= 'a' and <= 'z' ? i - 32 : i);
        U16(b, 256, 0xFFFF);
        U16(b, 258, 0x8000 - 128);
        U16(b, 260, 0xFFFF);
        U16(b, 262, 0x8000);
        return b;
    }

    void Flush(Dir d)
    {
        var all = new byte[d.Clusters.Count * _cluster];
        for (int i = 0; i < d.Entries.Count; i++)
            d.Entries[i].CopyTo(all, i * 32);
        Put(d.Clusters, all);
        foreach (var s in d.Sub.Values)
            Flush(s);
    }

    public void Save()
    {
        Flush(_root);
        var fat = new byte[_fatBytes];
        for (int i = 0; i < _fat.Length; i++)
            U32(fat, i * 4, _fat[i]);
        At(_fatAt, fat);
        if (_fs == ForgeFs.Fat32)
            At(_fatAt + _fatBytes, fat);
        if (_fs == ForgeFs.Fat32)
            Fat32Boot();
        else
            ExFatBoot();
        _s.Flush(true);
        _saved = true;
    }

    void Fat32Boot()
    {
        var b = new byte[512];
        b[0] = 0xEB;
        b[1] = 0x58;
        b[2] = 0x90;
        Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(b, 3);
        U16(b, 11, 512);
        b[13] = (byte)(_cluster / 512);
        U16(b, 14, 32);
        b[16] = 2;
        b[21] = 0xF8;
        U16(b, 24, 63);
        U16(b, 26, 255);
        U32(b, 28, (uint)(_vol / 512));
        U32(b, 32, (uint)(_volSize / 512));
        U32(b, 36, (uint)(_fatBytes / 512));
        U32(b, 44, _root.Clusters[0]);
        U16(b, 48, 1);
        U16(b, 50, 6);
        b[64] = 0x80;
        b[66] = 0x29;
        U32(b, 67, 0x20261225);
        Encoding.ASCII.GetBytes("FRC        FAT32   ").CopyTo(b, 71);
        b[510] = 0x55;
        b[511] = 0xAA;
        var i = new byte[512];
        U32(i, 0, 0x41615252);
        U32(i, 484, 0x61417272);
        U32(i, 488, (uint)_used.Count(u => !u));
        U32(i, 492, _next);
        U32(i, 508, 0xAA550000);
        At(_vol, b);
        At(_vol + 512, i);
        At(_vol + 6 * 512, b);
        At(_vol + 7 * 512, i);
    }

    void ExFatBoot()
    {
        var bits = new byte[_bitmapClusters * _cluster];
        for (uint c = 0; c < _count; c++)
            if (_used[c + 2])
                bits[c / 8] |= (byte)(1 << (int)(c % 8));
        for (int i = 0; i < _bitmapClusters; i++)
            At(Where(_bitmapAt + (uint)i), bits.AsSpan(i * _cluster, _cluster));
        var r = new byte[12 * 512];
        r[0] = 0xEB;
        r[1] = 0x76;
        r[2] = 0x90;
        Encoding.ASCII.GetBytes("EXFAT   ").CopyTo(r, 3);
        U64(r, 64, (ulong)(_vol / 512));
        U64(r, 72, (ulong)(_volSize / 512));
        U32(r, 80, (uint)((_fatAt - _vol) / 512));
        U32(r, 84, (uint)(_fatBytes / 512));
        U32(r, 88, (uint)((_heap - _vol) / 512));
        U32(r, 92, _count);
        U32(r, 96, _root.Clusters[0]);
        U32(r, 100, 0x20261225);
        U16(r, 104, 0x0100);
        r[108] = 9;
        r[109] = (byte)int.Log2(_cluster / 512);
        r[110] = 1;
        r[111] = 0x80;
        r[112] = 0xFF;
        r[510] = 0x55;
        r[511] = 0xAA;
        for (int s = 1; s <= 8; s++)
        {
            r[s * 512 + 510] = 0x55;
            r[s * 512 + 511] = 0xAA;
        }

        uint sum = 0;
        for (int i = 0; i < 11 * 512; i++)
            if (i is not (106 or 107 or 112))
                sum = (sum << 31 | sum >> 1) + r[i];
        for (int i = 0; i < 128; i++)
            U32(r, 11 * 512 + i * 4, sum);
        At(_vol, r);
        At(_vol + 12 * 512, r);
    }

    public void Dispose()
    {
        if (!_saved && _s.CanWrite)
            Save();
        _s.Dispose();
    }
}
