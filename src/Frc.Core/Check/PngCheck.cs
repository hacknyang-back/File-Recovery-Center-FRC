using System.Buffers.Binary;

namespace HackNyang.Frc.Check;

public static class PngCheck
{
    const string Tool = "복구냥 PNG 검사";
    public static ReadOnlySpan<byte> Magic => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static CheckResult Run(byte[] d) => Run(d, default);
    public static CheckResult Run(byte[] d, CancellationToken cancel)
    {
        if (d.Length < 8 || !d.AsSpan(0, 8).SequenceEqual(Magic))
            return CheckResult.Broken(Tool, "PNG 그림이 아닙니다.");
        int at = 8, w = 0, h = 0, bits = 0;
        bool inter = false, ended = false, palette = false;
        int color = -1;
        var idat = new MemoryStream();
        DateTime? taken = null;
        string? camera = null;
        bool idatDone = false;
        while (at < d.Length && !ended)
        {
            if (d.Length - at < 12)
                return CheckResult.Damaged(Tool, "그림이 도중에 끊겼습니다.", Info());
            uint len = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
            if (len > int.MaxValue || len > d.Length - at - 12)
                return CheckResult.Damaged(Tool, "그림이 도중에 끊겼거나 조각의 길이가 잘못됐습니다.", Info());
            int n = (int)len;
            var type = d.AsSpan(at + 4, 4);
            var data = d.AsSpan(at + 8, n);
            if (Crc32.Of(d.AsSpan(at + 4, n + 4)) != BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at + 8 + n)))
                return CheckResult.Damaged(Tool, $"{Percent(at, d.Length)} 지점에서 확인 값이 맞지 않습니다. 그 부분이 다른 내용으로 바뀌었습니다.", Info());
            bool isIdat = type.SequenceEqual("IDAT"u8);
            if (color < 0 && !type.SequenceEqual("IHDR"u8))
                return CheckResult.Broken(Tool, "그림의 머리 부분이 없습니다.");
            if (idat.Length > 0 && !isIdat)
                idatDone = true;
            if (type.SequenceEqual("IHDR"u8))
            {
                if (n != 13 || color >= 0)
                    return CheckResult.Broken(Tool, "그림의 머리 부분이 잘못됐습니다.");
                w = BinaryPrimitives.ReadInt32BigEndian(data);
                h = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
                bits = data[8];
                color = data[9];
                inter = data[12] == 1;
                bool ok = color switch
                {
                    0 => bits is 1 or 2 or 4 or 8 or 16,
                    3 => bits is 1 or 2 or 4 or 8,
                    2 or 4 or 6 => bits is 8 or 16,
                    _ => false
                };
                if (!ok || w <= 0 || h <= 0 || data[10] != 0 || data[11] != 0 || data[12] > 1)
                    return CheckResult.Broken(Tool, "그림의 크기나 색 정보가 잘못됐습니다.");
            }
            else if (isIdat)
            {
                if (idatDone)
                    return CheckResult.Damaged(Tool, "그림 자료가 나뉘어 있습니다.", Info());
                idat.Write(data);
            }
            else if (type.SequenceEqual("PLTE"u8))
                palette = true;
            else if (type.SequenceEqual("eXIf"u8))
                (taken, camera) = Exif.Read(data);
            else if (type.SequenceEqual("IEND"u8))
                ended = true;
            else if ((type[0] & 0x20) == 0)
                return CheckResult.CannotCheck(Tool, "복구냥이 모르는 방식의 PNG 그림입니다.", Info());
            at += n + 12;
        }

        if (!ended)
            return CheckResult.Damaged(Tool, "그림의 끝 표시가 없습니다. 뒷부분이 잘렸습니다.", Info());
        if (color == 3 && !palette)
            return CheckResult.Damaged(Tool, "그림의 색표가 없습니다.", Info());
        // 풀어 낸 크기가 가로세로에서 계산한 크기와 꼭 맞고, 줄마다 필터 번호가 올바르고, 확인 값이 맞아야 한다.
        int per = bits * color switch
        {
            0 or 3 => 1,
            2 => 3,
            4 => 2,
            _ => 4
        };
        var rows = new List<(long Row, int Count)>();
        if (!inter)
            rows.Add((((long)w * per + 7) / 8 + 1, h));
        else
            foreach (var (x0, y0, dx, dy) in new[]
            {
                (0, 0, 8, 8),
                (4, 0, 8, 8),
                (0, 4, 4, 8),
                (2, 0, 4, 4),
                (0, 2, 2, 4),
                (1, 0, 2, 2),
                (0, 1, 1, 2)
            }

            )
            {
                int pw = (w - x0 + dx - 1) / dx, ph = (h - y0 + dy - 1) / dy;
                if (pw > 0 && ph > 0)
                    rows.Add((((long)pw * per + 7) / 8 + 1, ph));
            }

        long want = rows.Sum(r => r.Row * r.Count);
        if (want > 8L << 30)
            return CheckResult.CannotCheck(Tool, "그림이 너무 커서 검사하지 않았습니다.", Info());
        var z = idat.GetBuffer();
        int zl = (int)idat.Length;
        if (zl < 6 || (z[0] & 0x0F) != 8 || (z[0] << 8 | z[1]) % 31 != 0 || (z[1] & 0x20) != 0)
            return CheckResult.Damaged(Tool, "그림 자료의 시작이 잘못됐습니다.", Info());
        var src = new ByteSource(z, 2, zl);
        var adler = new Adler32();
        int pass = 0;
        long left = rows[0].Row, count = rows[0].Count;
        bool badFilter = false, atRow = true;
        var end = new Inflater(src, o =>
        {
            cancel.ThrowIfCancellationRequested();
            adler.Add(o);
            while (o.Length > 0 && pass < rows.Count)
            {
                if (atRow)
                {
                    if (o[0] > 4)
                        badFilter = true;
                    atRow = false;
                }

                int n = (int)Math.Min(o.Length, left);
                left -= n;
                o = o[n..];
                if (left == 0)
                {
                    atRow = true;
                    if (--count == 0 && ++pass < rows.Count)
                        count = rows[pass].Count;
                    if (pass < rows.Count)
                        left = rows[pass].Row;
                }
            }
        }, want + 1);
        var e = end.Run();
        Span<byte> tail = stackalloc byte[4];
        if (e != InflateEnd.Ok || end.Output != want || badFilter || !src.Read(tail) || BinaryPrimitives.ReadUInt32BigEndian(tail) != adler.Value)
            return CheckResult.Damaged(Tool, "그림 자료를 끝까지 풀 수 없습니다.", Info());
        if (src.Remaining > 0)
            return CheckResult.Damaged(Tool, "그림 자료 뒤에 맞지 않는 내용이 있습니다.", Info());
        if (at != d.Length)
            return CheckResult.Unsure(Tool, $"그림은 끝까지 맞지만, 뒤에 모르는 내용 {Text.Size(d.Length - at)}가 더 붙어 있습니다.", Info());
        return CheckResult.Pass(Tool, true, Info());
        MediaInfo Info() => new(w, h, taken, camera, 0, "PNG");
    }

    internal static string Percent(long at, long all) => $"앞에서 {(all == 0 ? 0 : Math.Min(99, at * 100 / all))}%";
}
