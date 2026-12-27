using HackNyang.Frc.Jobs;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Carve;

/// <summary>원본에서 [자리, 자리+길이)를 읽는 손. 읽지 못하면 IOException, 장치가 사라졌으면 SourceLostException을 낸다.</summary>
public delegate int ReadAt(long offset, Span<byte> into);

/// <summary>
/// 원본을 큰 덩어리로 읽어 잠깐 들고 있는 창. 앞으로 훑으면서 파일 하나를 끝까지 따라가도 같은 자리를 두 번 읽지 않게 한다.
/// 읽지 못한 칸은 0으로 보고 어디인지 적는다. 그런 칸이 너무 많으면 원본이 고장 나고 있는 것이므로 그만둔다.
/// </summary>
sealed class Window(ReadAt read, long length)
{
    public const int Block = 1 << 20, Cell = 65536;
    const int Slots = 32, MaxBad = 256;
    readonly byte[]?[] _data = new byte[Slots][];
    readonly long[] _at = Enumerable.Repeat(-1L, Slots).ToArray();
    readonly long[] _used = new long[Slots];
    long _clock;
    public List<Extent> Unread { get; } = [];
    public long Length => length;
    /// <summary>원본에서 실제로 읽은 바이트. 한 바이트를 보려 해도 덩어리 하나를 읽으므로, 따라간 길이만 세면 일의 양을 알 수 없다.</summary>
    public long Loaded { get; private set; }

    /// <summary>at에서 시작하는, 같은 덩어리 안에 있는 만큼의 내용. 끝이면 비어 있다.</summary>
    public ReadOnlySpan<byte> At(long at)
    {
        if (at < 0 || at >= length)
            return default;
        long no = at / Block;
        int size = (int)Math.Min(Block, length - no * Block);
        return Load(no, size).AsSpan(0, size)[(int)(at - no * Block)..];
    }

    byte[] Load(long no, int size)
    {
        int old = 0;
        for (int i = 0; i < Slots; i++)
        {
            if (_at[i] == no)
            {
                _used[i] = ++_clock;
                return _data[i]!;
            }

            if (_used[i] < _used[old])
                old = i;
        }

        var b = _data[old] ??= new byte[Block];
        _at[old] = -1;
        Loaded += size;
        long from = no * Block;
        if (!Fill(from, b.AsSpan(0, size)))
            for (int c = 0; c < size; c += Cell)
            {
                var cell = b.AsSpan(c, Math.Min(Cell, size - c));
                if (Fill(from + c, cell))
                    continue;
                cell.Clear();
                if (Unread.Count > 0 && Unread[^1].Start + Unread[^1].Length == from + c)
                    Unread[^1] = Unread[^1] with { Length = Unread[^1].Length + cell.Length };
                else if (!Unread.Any(x => x.Start <= from + c && from + c < x.Start + x.Length))
                    Unread.Add(new Extent(from + c, cell.Length));
                if (Unread.Sum(x => x.Length) > (long)MaxBad * Cell)
                    throw new IOException("읽지 못한 곳이 너무 많아 멈췄습니다.");
            }

        _at[old] = no;
        _used[old] = ++_clock;
        return b;
    }

    bool Fill(long at, Span<byte> into)
    {
        try
        {
            for (int done = 0; done < into.Length;)
            {
                int n = read(at + done, into[done..]);
                if (n <= 0)
                    return false;
                done += n;
            }

            return true;
        }
        catch (IOException e) when (e is not SourceLostException)
        {
            return false;
        }
    }

    /// <summary>덩어리 경계에 걸쳐도 되는 짧은 읽기. 다 읽지 못하면 거짓.</summary>
    public bool Get(long at, Span<byte> into)
    {
        if (at < 0 || at + into.Length > length)
            return false;
        while (into.Length > 0)
        {
            var s = At(at);
            int n = Math.Min(s.Length, into.Length);
            s[..n].CopyTo(into);
            into = into[n..];
            at += n;
        }

        return true;
    }

    public int Byte(long at)
    {
        var s = At(at);
        return s.Length == 0 ? -1 : s[0];
    }

    /// <summary>[at, end)에서 처음 나오는 FF의 자리. 없으면 -1.</summary>
    public long FindFF(long at, long end)
    {
        while (at < end)
        {
            var s = At(at);
            if (s.Length > end - at)
                s = s[..(int)(end - at)];
            int i = s.IndexOf((byte)0xFF);
            if (i >= 0)
                return at + i;
            at += s.Length;
        }

        return -1;
    }
}
