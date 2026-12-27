using System.Security.Cryptography;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Lab.Bench;

/// <summary>이미지에 넣은 파일 하나. 채점은 이 목록으로만 한다. 어떤 엔진의 결과도 여기에 들어오지 않는다.</summary>
/// <param name="Whole">다 만든 이미지에서 그 자리를 다시 읽었을 때 내용이 처음과 한 바이트도 다르지 않은지. 덮였거나 읽기 오류가 난 파일은 거짓이다.</param>
sealed record Truth(string Name, string Ext, string What, long Size, string Sha, List<Extent> Runs, bool Live, bool Whole, List<string> Inner)
{
    public long Start => Runs.Count > 0 ? Runs[0].Start : -1;
    public bool OnePiece => Runs.Count == 1;
    /// <summary>내용만 보고 찾을 수 있어야 하는 파일. 지워졌고, 이어져 있고, 덮이지 않았다.</summary>
    public bool Findable => !Live && Whole && OnePiece && Size > 0;
}

/// <param name="Unread">읽기 오류가 난 자리. 원본 보존 복구가 하는 대로 0으로 채우고 따로 적는다.</param>
sealed record Scene(string Image, string Kind, List<Truth> Files, List<Extent> Unread, bool HasFs);

static class Corpus
{
    /// <summary>이름과 비율. 실제로 많은 상황(지우기, 빠른 포맷)을 더 자주 만든다.</summary>
    static readonly string[] Kinds = ["FAT32 지우기", "FAT32 지우기", "exFAT 지우기", "exFAT 지우기", "FAT32 빠른 포맷", "exFAT 빠른 포맷", "일부가 덮임", "조각남", "읽기 오류", "목록 없음", "목록 없음", "목록 없음"];
    public static readonly string[] Names = [.. Kinds.Distinct()];

    static string Sha(ReadOnlySpan<byte> b) => Convert.ToHexStringLower(SHA256.HashData(b));

    sealed record Put(string Name, Made M, List<Extent> Runs, bool Live);

    public static Scene Make(int seed, string folder, IReadOnlyList<byte[]> clips, string? only = null)
    {
        string kind = only ?? Kinds[(int)((uint)seed % Kinds.Length)];
        var r = new Random(seed * 7919 + 17);
        var make = new Making(r, clips);
        string image = Path.Combine(folder, "disk.img");
        Directory.CreateDirectory(folder);
        File.Delete(image);
        var puts = kind == "큰 디스크" ? Big(r, make, image) : kind == "목록 없음" ? Raw(r, make, image) : Fs(r, make, image, kind);
        var bad = new List<Extent>();
        if (kind == "읽기 오류")
            bad = Break(r, image, puts);
        return new Scene(image, kind, Truths(image, puts.Select(p => (p.Name, p.M, p.Runs, p.Live))), bad, kind is not ("목록 없음" or "큰 디스크"));
    }

    /// <summary>다 만든 이미지에서 파일마다 제자리를 다시 읽어 정답을 적는다.</summary>
    public static List<Truth> Truths(string image, IEnumerable<(string Name, Made M, List<Extent> Runs, bool Live)> puts)
    {
        var files = new List<Truth>();
        using (var s = File.OpenRead(image))
            foreach (var p in puts)
            {
                var b = new byte[p.M.Data.Length];
                int at = 0;
                foreach (var x in p.Runs)
                {
                    s.Position = x.Start;
                    s.ReadExactly(b, at, (int)x.Length);
                    at += (int)x.Length;
                }

                if (at != b.Length)
                    throw new InvalidOperationException("정답의 자리가 크기와 맞지 않습니다: " + p.Name);
                files.Add(new Truth(p.Name, p.M.Ext, p.M.What, b.Length, Sha(p.M.Data), p.Runs, p.Live, b.AsSpan().SequenceEqual(p.M.Data), [.. p.M.Inner.Select(i => Sha(i))]));
            }

        return files;
    }

    static List<Put> Fs(Random r, Making make, string image, string kind)
    {
        var fs = kind.StartsWith("FAT32") ? ForgeFs.Fat32 : kind.StartsWith("exFAT") ? ForgeFs.ExFat : r.Next(3) == 0 ? ForgeFs.Fat32 : ForgeFs.ExFat;
        long size = fs == ForgeFs.Fat32 ? 35L << 20 : r.Next(8, 17) * (1L << 20);
        int cluster = fs == ForgeFs.Fat32 ? 512 : 512 << r.Next(0, 7);
        bool parted = r.Next(4) != 0;
        var puts = new List<(string Name, Made M, bool Live)>();
        var where = new Dictionary<string, List<Extent>>();
        using (var f = new ImageForge(image, fs, size, cluster, parted))
        {
            bool dirty = r.Next(3) == 0; // 전에 쓰던 카드. 빈 자리에 옛 내용이 남아 있다.
            if (dirty)
            {
                var old = new byte[r.Next(1 << 20, 4 << 20)];
                r.NextBytes(old);
                f.Write("old.bin", old);
                f.Delete("old.bin");
            }

            int n = r.Next(5, 22);
            string[] dirs = ["", @"DCIM\100CANON\", @"문서\", @"사진\2026 여름\"];
            for (int i = 0; i < n; i++)
            {
                var m = r.Next(12) == 0 ? make.Tiny() : make.Any();
                // 폴더만 다르고 이름이 같은 파일도 나온다. 내용은 늘 다르다.
                string name = dirs[r.Next(dirs.Length)] + (r.Next(3) == 0 ? "IMG_" + r.Next(3) : "파일 " + i) + "." + m.Ext;
                if (where.ContainsKey(name))
                    continue;
                bool pieces = kind == "조각남" && r.Next(3) != 0;
                f.Write(name, m.Data, pieces ? r.Next(2, 6) : 1, r.Next(1, 6), dirty || kind == "조각남" && r.Next(2) == 0);
                where[name] = [.. f.Where(name, m.Data.Length).Select(x => new Extent(x.Start, x.Length))];
                puts.Add((name, m, false));
            }

            bool format = kind.EndsWith("포맷");
            for (int i = 0; i < puts.Count; i++)
                if (!format && r.Next(6) == 0)
                    puts[i] = puts[i] with { Live = true };
                else if (!format)
                    f.Delete(puts[i].Name);
            if (kind == "일부가 덮임")
                for (int i = r.Next(1, 6); i > 0; i--)
                {
                    var m = make.Any();
                    string name = $"새 파일 {i}.{m.Ext}";
                    f.Write(name, m.Data, reuse: true);
                    where[name] = [.. f.Where(name, m.Data.Length).Select(x => new Extent(x.Start, x.Length))];
                    puts.Add((name, m, true));
                }

            f.Save();
        }

        if (kind.EndsWith("포맷"))
            Format(image, fs, size, cluster, parted);
        return [.. puts.Select(p => new Put(p.Name, p.M, where[p.Name], p.Live))];
    }

    /// <summary>Windows의 빠른 포맷처럼 목록만 새로 쓰고 내용은 그대로 둔다. 같은 크기의 빈 디스크를 만들어, 값이 있는 데까지만 옮겨 쓴다.</summary>
    static void Format(string image, ForgeFs fs, long size, int cluster, bool parted)
    {
        string empty = image + ".empty";
        File.Delete(empty);
        using (var f = new ImageForge(empty, fs, size, cluster, parted))
            f.Save();
        byte[] e = File.ReadAllBytes(empty);
        File.Delete(empty);
        int end = e.Length;
        while (end > 0 && e[end - 1] == 0)
            end--;
        end = (end + cluster - 1) / cluster * cluster;
        using var s = new FileStream(image, FileMode.Open, FileAccess.Write);
        s.Write(e, 0, Math.Min(end, e.Length));
    }

    /// <summary>파일시스템이 없는 디스크. 파일은 섹터에 맞춰 놓고, 사이에는 0이나 옛 내용이 있다.</summary>
    static List<Put> Raw(Random r, Making make, string image)
    {
        var b = new byte[r.Next(3, 9) << 20];
        int dirt = r.Next(3);
        if (dirt == 1)
            r.NextBytes(b);
        else if (dirt == 2)
            for (int i = 0; i < b.Length; i++)
                b[i] = "옛 글 0123456789\r\n"u8[i % 20];
        var puts = new List<Put>();
        int at = r.Next(0, 64) * 512, step = 512 << r.Next(0, 4);
        for (int i = 0; ; i++)
        {
            var m = make.Any();
            if (r.Next(6) == 0 && m.Data.Length > 1024)
            {
                int edge = ((at >> 20) + 1) << 20; // 1MiB 경계가 파일 한가운데에 오게 한다. 한 번에 읽는 덩어리의 끝에서 실수가 나온다.
                int back = edge - r.Next(1, m.Data.Length / 512 + 1) * 512;
                if (back > at)
                    at = back;
            }

            at = (at + step - 1) / step * step;
            if (at + m.Data.Length > b.Length)
                break;
            if (at == 0 && m.Data.AsSpan().StartsWith("PK"u8))
                at = 512; // 맨 앞이 ZIP인 파일은 디스크 이미지로 받지 않는다
            if (at + m.Data.Length > b.Length)
                break;
            m.Data.CopyTo(b, at);
            if (r.Next(2) == 0) // 마지막 섹터의 남는 곳을 0으로 채우는 경우와 옛 내용이 그대로인 경우
            {
                int end = at + m.Data.Length, up = Math.Min(b.Length, (end + 511) / 512 * 512);
                b.AsSpan(end, up - end).Clear();
            }

            puts.Add(new Put($"{i}.{m.Ext}", m, m.Data.Length == 0 ? [] : [new Extent(at, m.Data.Length)], false));
            at += m.Data.Length + r.Next(0, 3) * r.Next(0, 40) * 512;
        }

        // 몇 개는 가운데를 덮는다.
        foreach (var p in puts.Where(p => p.M.Data.Length > 3000 && r.Next(10) == 0))
        {
            int n = r.Next(1, 5) * 512, from = (int)p.Runs[0].Start + r.Next(1, Math.Max(2, p.M.Data.Length / 512 - 4)) * 512;
            if (r.Next(2) == 0)
                b.AsSpan(from, Math.Min(n, b.Length - from)).Clear();
            else
                r.NextBytes(b.AsSpan(from, Math.Min(n, b.Length - from)));
        }

        File.WriteAllBytes(image, b);
        return puts;
    }

    /// <summary>시간과 메모리를 재는 큰 이미지 하나(FRC_BIG_GB, 기본 4GB). 파일 사이에는 옛 내용과 빈 자리가 섞여 있고, 메모리보다 큰 ZIP도 몇 개 든다.</summary>
    static List<Put> Big(Random r, Making make, string image)
    {
        long size = long.Parse(Environment.GetEnvironmentVariable("FRC_BIG_GB") ?? "4") << 30;
        var puts = new List<Put>();
        var noise = new byte[8 << 20];
        r.NextBytes(noise);
        using var s = new FileStream(image, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        s.Write(noise, 0, 1 << 20);
        for (int i = 0; ; i++)
        {
            var m = i % 400 == 399 ? make.Large(r.Next(40, 200) << 20) : make.Any();
            if (s.Position + m.Data.Length + (3 << 20) > size)
                break;
            long at = s.Position;
            s.Write(m.Data);
            puts.Add(new Put($"{i}.{m.Ext}", m, m.Data.Length == 0 ? [] : [new Extent(at, m.Data.Length)], false));
            long gap = (512 - s.Position % 512) % 512 + r.Next(0, 4) * r.Next(0, 1024) * 512L; // 파일 사이의 빈틈. 평균 0.4MB
            if (r.Next(2) == 0)
                s.Write(noise, 0, (int)gap);
            else
                s.Write(new byte[gap]);
        }

        s.Write(new byte[size - s.Position]);
        return puts;
    }

    static List<Extent> Break(Random r, string image, List<Put> puts)
    {
        var bad = new SortedDictionary<long, Extent>();
        int unit = r.Next(2) == 0 ? 4096 : 65536;
        using var s = new FileStream(image, FileMode.Open, FileAccess.Write);
        foreach (var p in puts.Where(p => p.Runs.Count > 0))
            if (r.Next(4) == 0)
            {
                var x = p.Runs[r.Next(p.Runs.Count)];
                long at = (x.Start + r.NextInt64(x.Length)) / unit * unit;
                long n = Math.Min(unit, s.Length - at);
                s.Position = at;
                s.Write(new byte[n]);
                bad[at] = new Extent(at, n);
            }

        return [.. bad.Values];
    }
}
