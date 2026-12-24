using System.Buffers.Binary;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;
/// <summary>
/// exFAT 지운 파일의 두 번째 후보. Windows는 exFAT 파일을 지울 때 쓰는 자리 표(비트맵)만 고치고 FAT 사슬은 그대로 둔다.
/// TSK는 지운 파일이 한 덩어리였다고 보고 읽지만, 조각나 있던 파일은 남은 사슬을 따라가야 맞다.
/// 사슬이 파일 크기에 꼭 맞게 끝날 때만 후보로 올리고, TSK 후보는 지우지도 합치지도 않는다.
/// </summary>
public static class ExFatChain
{
    sealed record Volume(long FatStart, long HeapStart, int Cluster, uint Clusters);
    public static int AddCandidates(SourceReader src, JobStore store, Partition p, CancellationToken cancel)
    {
        if (Open(src, p.Offset) is not { } v)
            return 0;
        var add = new List<(Candidate, IReadOnlyList<Extent>)>();
        var marks = new List<(long, Mark)>();
        foreach (var c in store.DeletedOf(Engine.Tsk, p.Offset))
        {
            cancel.ThrowIfCancellationRequested();
            if (c.Size <= v.Cluster || c.Start < v.HeapStart || (c.Start - v.HeapStart) % v.Cluster != 0)
                continue;
            if (Follow(src, v, (uint)((c.Start - v.HeapStart) / v.Cluster + 2), c.Size, cancel) is not { } chain)
                continue;
            if (Same(chain, store.Extents(c.Id), c.Size))
                continue;
            add.Add((new Candidate { Engine = Engine.ExFatChain, Name = c.Name, Folder = c.Folder, Kind = c.Kind, Deleted = true, Size = c.Size, NameState = NameState.Guessed, Modified = c.Modified, Start = c.Start, FsOffset = c.FsOffset, Marks = c.Marks & Mark.Risky, }, chain));
            marks.Add((c.Id, Mark.ChainFound));
        }

        store.Add(add);
        store.AddMarks(marks);
        return add.Count;
    }

    static Volume? Open(SourceReader src, long offset)
    {
        Span<byte> b = stackalloc byte[512];
        if (src.Read(offset, b) != 512 || !b.Slice(3, 8).SequenceEqual("EXFAT   "u8))
            return null;
        int sector = b[108], per = b[109];
        if (sector is < 9 or > 12 || per > 25 - sector)
            return null;
        uint fatAt = BinaryPrimitives.ReadUInt32LittleEndian(b[80..]), fatLen = BinaryPrimitives.ReadUInt32LittleEndian(b[84..]), heap = BinaryPrimitives.ReadUInt32LittleEndian(b[88..]), count = BinaryPrimitives.ReadUInt32LittleEndian(b[92..]);
        if (((long)fatLen << sector) / 4 < (long)count + 2)
            return null;
        long active = (b[106] & 1) != 0 && b[110] == 2 ? fatLen : 0;
        return new Volume(offset + ((fatAt + active) << sector), offset + ((long)heap << sector), 1 << (sector + per), count);
    }

    const int MaxPieces = 1_000_000;
    static List<Extent>? Follow(SourceReader src, Volume v, uint first, long size, CancellationToken cancel)
    {
        long need = (size - 1) / v.Cluster + 1;
        if (need > v.Clusters)
            return null; // 디스크보다 큰 파일은 없다. 크기와 사슬은 믿을 수 없는 값이라, 빙글빙글 도는 사슬을 끝없이 따라갈 수 있다
        var list = new List<Extent>();
        uint at = first;
        byte[] page = new byte[65536];
        long pageAt = -1;
        for (long i = 0; i < need; i++)
        {
            if (at < 2 || at - 2 >= v.Clusters || list.Count > MaxPieces)
                return null;
            if ((i & 0xFFFF) == 0)
                cancel.ThrowIfCancellationRequested();
            long start = v.HeapStart + (long)(at - 2) * v.Cluster;
            if (list.Count > 0 && list[^1].Start + list[^1].Length == start)
                list[^1] = list[^1] with
                {
                    Length = list[^1].Length + v.Cluster
                };
            else
                list.Add(new Extent(start, v.Cluster));
            long pos = v.FatStart + at * 4L, pg = pos / page.Length * page.Length;
            if (pg != pageAt)
            {
                Array.Clear(page);
                src.Read(pg, page);
                pageAt = pg;
            }

            at = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan((int)(pos - pg)));
        }

        // 크기만큼 따라간 바로 그 자리에서 사슬이 끝나야 한다. 더 이어지거나 도중에 끊기면 다른 파일의 사슬이다.
        return at == 0xFFFFFFFF ? list : null;
    }

    static bool Same(List<Extent> a, List<Extent> b, long size)
    {
        static List<Extent> Trim(List<Extent> e, long size)
        {
            var r = new List<Extent>();
            long left = size;
            foreach (var x in e)
            {
                if (left <= 0)
                    break;
                long n = Math.Min(left, x.Length);
                r.Add(x with { Length = n });
                left -= n;
            }

            return r;
        }

        return Trim(a, size).SequenceEqual(Trim(b, size));
    }
}
