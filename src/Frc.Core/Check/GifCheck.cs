using System.Buffers.Binary;

namespace HackNyang.Frc.Check;

/// <summary>
/// GIF를 처음부터 끝까지 따라가는 검사. 장면마다 압축된 숫자를 모두 읽어 장면 크기에 꼭 맞는 수의 점이 나오는지 본다.
/// 점을 그리지 않고 길이만 세므로, 작은 파일로 큰 그림을 시켜도 읽은 만큼만 일한다. GIF에는 확인 값이 없다.
/// </summary>
public static class GifCheck
{
    const string Tool = "복구냥 GIF 검사";

    public static CheckResult Run(byte[] d, CancellationToken cancel = default)
    {
        if (d.Length < 13 || !(d.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || d.AsSpan(0, 6).SequenceEqual("GIF89a"u8)))
            return CheckResult.Broken(Tool, "GIF 그림이 아닙니다.");
        int w = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(6)), h = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(8));
        int table = (d[10] & 0x80) != 0 ? 2 << (d[10] & 7) : 0, at = 13 + table * 3, frames = 0;
        bool odd = false, control = false, blankUsed = false;
        Span<byte> used = stackalloc byte[256];
        long delay = 0;
        MediaInfo info = new(w, h, Codec: "GIF");
        CheckResult Cut(string why) => frames == 0 ? CheckResult.Broken(Tool, "그림의 첫 장면을 읽을 수 없습니다. " + why) : CheckResult.Damaged(Tool, $"{PngCheck.Percent(at, d.Length)} 지점에서 오류가 발견됐습니다. {why}", info);
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (at >= d.Length)
                return Cut("그림이 도중에 끊겼습니다.");
            byte kind = d[at++];
            if (kind == 0x3B)
                break;
            if (kind == 0x21)
            {
                if (at < d.Length && d[at] == 0xF9)
                {
                    if (control || d.Length - at < 7 || d[at + 1] != 4 || d[at + 6] != 0 || (d[at + 2] >> 2) > 3)
                        return Cut("재생 순서와 지연 시간 정보가 잘못됐습니다.");
                    control = true;
                    delay += BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at + 3));
                }
                if (at >= d.Length || d[at++] is not (0x01 or 0xF9 or 0xFE or 0xFF) || !Skip(d, ref at))
                    return Cut("알 수 없는 조각이 있거나 도중에 끊겼습니다.");
                continue;
            }

            if (kind != 0x2C || at + 10 > d.Length)
                return Cut("장면이 시작돼야 할 자리에 다른 내용이 있습니다.");
            control = false;
            if (BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at)) + BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at + 4)) > w ||
                BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at + 2)) + BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at + 6)) > h)
                return Cut("장면이 그림 영역을 벗어납니다.");
            long points = (long)BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at + 4)) * BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at + 6));
            int flags = d[at + 8], colors = (flags & 0x80) != 0 ? 2 << (flags & 7) : table;
            int palette = (flags & 0x80) != 0 ? at + 9 : 13;
            at += 9 + ((flags & 0x80) != 0 ? colors * 3 : 0);
            if (at >= d.Length || points == 0)
                return Cut("장면의 크기가 잘못됐거나 도중에 끊겼습니다.");
            int bits = d[at++];
            if (bits is < 2 or > 8)
                return Cut("장면의 압축 정보가 잘못됐습니다.");
            used.Clear();
            var (ok, max) = Scene(d, ref at, bits, points, cancel, used);
            if (!ok)
                return Cut("장면 자료가 그림 크기와 맞지 않습니다.");
            odd |= max >= colors;
            // Unused palette entries are often padded with black. Only flag an entire
            // aligned sector inside a populated palette if this frame references it.
            int blank = (palette + 511) & ~511;
            int last = palette + colors * 3;
            if (blank >= palette + 12 && last - blank >= 524 &&
                d.AsSpan(blank, 512).IndexOfAnyExcept((byte)0) < 0 &&
                d.AsSpan(blank - 12, 12).IndexOfAnyExcept((byte)0) >= 0)
            {
                int references = 0;
                for (int k = (blank - palette + 2) / 3; k < (blank + 512 - palette) / 3; k++)
                    if (used[k] != 0) references++;
                // A zero run reaching unused padding has no right-hand boundary.
                // Require a cut inside a colour and several distinct references to black.
                bool bounded = d.AsSpan(blank + 512, 12).IndexOfAnyExcept((byte)0) >= 0;
                bool padded = (blank - palette) % 3 != 0 && d[blank - 1] != 0 &&
                    d.AsSpan(blank + 512, last - blank - 512).IndexOfAnyExcept((byte)0) < 0;
                blankUsed |= (bounded && references > 0) || (padded && references >= 8);
            }
            frames++;
        }

        info = info with { Duration = delay / 100.0, Codec = $"GIF · {frames}장" };
        if (control) return Cut("재생 정보 뒤에 장면이 없습니다.");
        if (frames == 0)
            return CheckResult.Broken(Tool, "그림이 하나도 들어 있지 않습니다.");
        if (blankUsed)
            return CheckResult.Unsure(Tool, "장면에서 쓰는 색표 중간에 한 섹터 전체가 0입니다. 색이 달라졌을 수 있어 움직이는 장면을 직접 확인해 주세요.", info);
        if (odd)
            return CheckResult.Unsure(Tool, "끝까지 읽히지만 색표에 없는 색이 있습니다. 가운데가 다른 내용일 수 있으니 열어서 확인해 주세요.", info);
        if (at != d.Length)
            return CheckResult.Unsure(Tool, $"그림은 끝까지 맞지만, 뒤에 모르는 내용 {Text.Size(d.Length - at)}가 더 붙어 있습니다.", info);
        return CheckResult.Pass(Tool, false, info) with
        {
            Reason = $"전체 {frames}장의 압축 자료와 종료 표시를 읽었습니다. 기록된 지연 합계는 {delay/100.0:0.##}초입니다. 색이나 장면이 다른 내용으로 바뀌어도 구조가 맞으면 구별할 수 없습니다."
        };
    }

    static bool Skip(byte[] d, ref int at)
    {
        while (at < d.Length)
        {
            int n = d[at++];
            if (n == 0)
                return true;
            at += n;
        }

        return false;
    }

    /// <summary>LZW. 낱말마다 길이, 첫 색, 가장 큰 색만 들고 있으면 점의 수를 셀 수 있다.</summary>
    static (bool Ok, int Max) Scene(byte[] d, ref int at, int bits, long points, CancellationToken cancel, Span<byte> used)
    {
        int clear = 1 << bits, end = clear + 1, next = end + 1, size = bits + 1, prev = -1, top = 0, buffer = 0, have = 0, left = 0;
        Span<ushort> len = stackalloc ushort[4097];
        Span<byte> first = stackalloc byte[4097], max = stackalloc byte[4097];
        for (int i = 0; i < clear; i++)
        {
            len[i] = 1;
            first[i] = max[i] = (byte)i;
        }

        long seen = 0;
        bool closed = false, stopped = false;
        int spin = 0;
        while (!closed)
        {
            if (left == 0)
            {
                if (at >= d.Length)
                    return (false, 0);
                left = d[at++];
                if (left == 0)
                {
                    closed = true;
                    break;
                }

                if (at + left > d.Length)
                    return (false, 0);
                if ((++spin & 0xFFF) == 0)
                    cancel.ThrowIfCancellationRequested();
            }

            int b = d[at++];
            left--;
            if (stopped)
                continue; // 끝 표시 뒤에 남은 채움 바이트
            buffer |= b << have;
            have += 8;
            while (have >= size && !stopped)
            {
                int code = buffer & ((1 << size) - 1);
                buffer >>= size;
                have -= size;
                if (code == clear)
                {
                    next = end + 1;
                    size = bits + 1;
                    prev = -1;
                    continue;
                }

                if (code == end)
                {
                    stopped = true;
                    break;
                }

                if (prev < 0)
                {
                    if (code >= clear)
                        return (false, 0);
                }
                else
                {
                    if (code > next || code == next && next > 4095)
                        return (false, 0);
                    if (next <= 4095)
                    {
                        byte lead = first[code == next ? prev : code];
                        len[next] = (ushort)(len[prev] + 1);
                        first[next] = first[prev];
                        max[next] = Math.Max(max[prev], lead);
                        next++;
                        if (next == 1 << size && size < 12)
                            size++;
                    }
                }

                // Dictionary entries can only reuse previously emitted literals.
                if (code < clear) used[code] = 1;
                seen += len[code];
                if (seen > points)
                    return (false, 0);
                top = Math.Max(top, max[code]);
                prev = code;
            }
        }

        return (stopped && seen == points, top);
    }
}
