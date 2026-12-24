using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;

namespace HackNyang.Frc.Check;
/// <summary>MP4와 MOV. 먼저 상자 구조와 표를 우리 코드로 보고, 전체 검사에서는 FFmpeg로 모든 장면과 소리를 끝까지 풀어 본다.</summary>
public static class Mp4Check
{
    const string Tool = "복구냥 MP4 구조 검사", Decoder = "FFmpeg 전체 디코딩";
    sealed class Bad(string m) : Exception(m);
    public sealed class Track
    {
        public string Kind = "", Codec = "";
        public long Samples;
        public int Nal;
        public double Seconds;
        public uint[]? Sizes;
        public uint Fixed;
        public long[] Chunks = [];
        public (uint First, uint Per)[] Map = [];
        public int W, H;
    }

    public sealed record Layout(List<Track> Tracks, MediaInfo Info, bool Fragmented);
    static readonly HashSet<string> TopLevel = ["ftyp", "moov", "mdat", "free", "skip", "wide", "uuid", "pdin", "moof", "mfra", "sidx", "ssix", "styp", "meta", "udta", "pnot", "PICT", "junk", "prfl", "emsg"];
    static readonly HashSet<string> Containers = ["moov", "trak", "mdia", "minf", "stbl"];
    static readonly HashSet<string> Raw = ["raw ", "twos", "sowt", "lpcm", "in24", "in32", "fl32", "fl64", "ulaw", "alaw", "NONE", "ipcm", "fpcm", "sawb", "samr"];
    static long BE(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b[at..]);
    static bool At(Stream s, long at, Span<byte> into)
    {
        if (at < 0 || at + into.Length > s.Length)
            return false;
        s.Position = at;
        s.ReadExactly(into);
        return true;
    }

    static string Four(ReadOnlySpan<byte> b) => Encoding.Latin1.GetString(b[..4]);
    /// <summary>구조 검사. 실패하면 결과를, 통과하면 배치 정보를 돌려준다.</summary>
    public static (CheckResult? Fail, Layout? Layout) Structure(Stream s, CancellationToken cancel)
    {
        long len = s.Length, at = 0;
        Span<byte> h = stackalloc byte[16];
        var data = new List<(long, long)>();
        byte[]? moov = null;
        bool frag = false, any = false;
        while (at < len)
        {
            int n = (int)Math.Min(16, len - at);
            h.Clear();
            if (n < 8 || !At(s, at, h[..n]))
            {
                if (!any)
                    break;
                return (Cut(at, len), null);
            }

            long size = BE(h, 0);
            string type = Four(h[4..]);
            int head = 8;
            if (size == 1)
            {
                ulong v = BinaryPrimitives.ReadUInt64BigEndian(h[8..]);
                size = v > long.MaxValue / 2 ? -1 : (long)v;
                head = 16;
            }
            else if (size == 0)
                size = len - at;
            if (!TopLevel.Contains(type) || size < head)
                return (any ? CheckResult.Damaged(Tool, $"{PngCheck.Percent(at, len)} 지점부터 영상 구조가 아닌 내용이 있습니다.") : CheckResult.Broken(Tool, "MP4나 MOV 영상이 아닙니다."), null);
            any = true;
            if (at + size > len)
                return (moov is null && type != "moov" ? CheckResult.Broken(Tool, "영상이 도중에 잘렸고, 재생에 꼭 필요한 목차가 없습니다.") : Cut(at, len), null);
            if (type == "mdat")
                data.Add((at + head, at + size));
            else if (type == "moof")
                frag = true;
            else if (type == "moov")
            {
                if (moov is not null || size > 256 << 20)
                    return (CheckResult.CannotCheck(Tool, "영상의 목차가 너무 크거나 둘이라 검사하지 못했습니다."), null);
                moov = new byte[size - head];
                At(s, at + head, moov);
            }

            at += size;
        }

        if (!any)
            return (CheckResult.Broken(Tool, "MP4나 MOV 영상이 아닙니다."), null);
        if (moov is null)
            return (CheckResult.Broken(Tool, "재생에 꼭 필요한 영상 목차(moov)가 없습니다."), null);
        var tracks = new List<Track>();
        double seconds = 0;
        DateTime? when = null;
        try
        {
            Walk(moov, 0, moov.Length, null, tracks, ref seconds, ref when, 0);
        }
        catch (Exception e) when (e is Bad or ArgumentOutOfRangeException)
        {
            return (CheckResult.Broken(Tool, "영상 목차가 깨졌습니다.") with { Raw = e.Message }, null);
        }

        var v0 = tracks.FirstOrDefault(t => t.Kind == "vide");
        var info = new MediaInfo(v0?.W ?? 0, v0?.H ?? 0, when, null, seconds, string.Join(" + ", tracks.Where(t => t.Kind is "vide" or "soun").Select(t => Name(t.Codec)).Distinct()));
        if (tracks.All(t => t.Kind is not ("vide" or "soun")))
            return (CheckResult.Damaged(Tool, "영상이나 소리가 들어 있지 않습니다.", info), null);
        if (!frag)
        {
            if (tracks.Where(t => t.Kind is "vide" or "soun").Any(t => t.Samples == 0))
                return (CheckResult.Damaged(Tool, "영상 목차에 장면이 하나도 적혀 있지 않습니다.", info), null);
            foreach (var t in tracks)
                if (Samples(s, t, data, cancel) is { } why)
                    return (CheckResult.Damaged(Tool, why, info), null);
        }

        return (null, new Layout(tracks, info, frag));
        static CheckResult Cut(long at, long len) => CheckResult.Damaged(Tool, $"{PngCheck.Percent(at, len)} 지점 뒤에서 영상이 끊겼습니다.");
    }

    static string Name(string c) => c switch
    {
        "avc1" or "avc3" => "H.264",
        "hvc1" or "hev1" => "H.265",
        "mp4v" => "MPEG-4",
        "mp4a" => "AAC",
        "av01" => "AV1",
        "vp09" => "VP9",
        "jpeg" or "mjpa" or "mjpb" => "MJPEG",
        "ac-3" => "AC-3",
        "ec-3" => "E-AC-3",
        "alac" => "ALAC",
        _ when Raw.Contains(c) => "압축 안 한 소리",
        _ => new string([.. c.Where(ch => ch is > ' ' and < (char)127)])
    };
    static void Walk(byte[] b, int at, int end, Track? t, List<Track> all, ref double seconds, ref DateTime? when, int depth)
    {
        if (depth > 8)
            throw new Bad("상자가 너무 깊습니다.");
        while (at < end)
        {
            if (end - at < 8)
            {
                if (b.AsSpan(at, end - at).IndexOfAnyExcept((byte)0) >= 0)
                    throw new Bad("상자 끝이 맞지 않습니다.");
                return;
            }

            long size = BE(b, at);
            int head = 8;
            if (size == 1 && end - at >= 16)
            {
                size = (long)Math.Min(long.MaxValue, BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(at + 8)));
                head = 16;
            }

            if (size == 0 && BE(b, at + 4) == 0)
                return;
            string type = Four(b.AsSpan(at + 4));
            if (size < head || size > end - at)
                throw new Bad($"{type} 상자의 크기가 잘못됐습니다.");
            var x = b.AsSpan(at + head, (int)size - head);
            if (type == "trak")
            {
                if (all.Count >= 100)
                    throw new Bad("트랙이 너무 많습니다.");
                t = new Track();
                all.Add(t);
            }

            if (Containers.Contains(type))
                Walk(b, at + head, at + (int)size, t, all, ref seconds, ref when, depth + 1);
            else if (type == "mvhd")
            {
                bool v1 = x[0] == 1;
                long made = v1 ? (long)BinaryPrimitives.ReadUInt64BigEndian(x[4..]) : BE(x, 4), scale = BE(x, v1 ? 20 : 12);
                double dur = v1 ? BinaryPrimitives.ReadUInt64BigEndian(x[24..]) : BE(x, 16);
                if (scale > 0)
                    seconds = dur / scale;
                if (made is > 3000000000 and < 6000000000)
                    when = new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(made).ToLocalTime();
            }
            else if (t is not null)
                Leaf(type, x, t);
            at += (int)size;
        }
    }

    static void Leaf(string type, ReadOnlySpan<byte> x, Track t)
    {
        int Count(ReadOnlySpan<byte> x, int each)
        {
            long n = BE(x, 4);
            return n * each == x.Length - 8 || n * each <= x.Length - 8 ? (int)n : throw new Bad($"{type} 표의 길이가 맞지 않습니다.");
        }

        switch (type)
        {
            case "hdlr":
                if (t.Kind.Length == 0)
                    t.Kind = Four(x[8..]);
                break;
            case "stsd":
                if (BE(x, 4) < 1)
                    throw new Bad("코덱 정보가 없습니다.");
                t.Codec = Four(x[12..]);
                if (t.Kind == "vide" && x.Length >= 8 + 86)
                {
                    t.W = BinaryPrimitives.ReadUInt16BigEndian(x[(8 + 32)..]);
                    t.H = BinaryPrimitives.ReadUInt16BigEndian(x[(8 + 34)..]);
                    int p = x.IndexOf("avcC"u8);
                    if (p > 0 && p + 9 <= x.Length)
                        t.Nal = (x[p + 8] & 3) + 1;
                    p = x.IndexOf("hvcC"u8);
                    if (p > 0 && p + 26 <= x.Length)
                        t.Nal = (x[p + 25] & 3) + 1;
                }

                break;
            case "stsz":
                t.Fixed = (uint)BE(x, 4);
                t.Samples = BE(x, 8);
                if (t.Fixed == 0)
                {
                    if (t.Samples * 4 > x.Length - 12)
                        throw new Bad("장면 크기 표가 짧습니다.");
                    t.Sizes = new uint[t.Samples];
                    for (int i = 0; i < t.Samples; i++)
                        t.Sizes[i] = (uint)BE(x, 12 + i * 4);
                }

                break;
            case "stco":
                {
                    int n = Count(x, 4);
                    t.Chunks = new long[n];
                    for (int i = 0; i < n; i++)
                        t.Chunks[i] = BE(x, 8 + i * 4);
                    break;
                }

            case "co64":
                {
                    int n = Count(x, 8);
                    t.Chunks = new long[n];
                    for (int i = 0; i < n; i++)
                        t.Chunks[i] = (long)Math.Min(long.MaxValue / 2, BinaryPrimitives.ReadUInt64BigEndian(x[(8 + i * 8)..]));
                    break;
                }

            case "stsc":
                {
                    int n = Count(x, 12);
                    t.Map = new (uint, uint)[n];
                    for (int i = 0; i < n; i++)
                        t.Map[i] = ((uint)BE(x, 8 + i * 12), (uint)BE(x, 12 + i * 12));
                    break;
                }
        }
    }

    /// <summary>표에 적힌 장면이 모두 파일 안에 있는지, H.264와 H.265는 장면마다 조각 길이의 합이 꼭 맞는지 본다.</summary>
    static string? Samples(Stream s, Track t, List<(long From, long To)> data, CancellationToken cancel)
    {
        if (t.Samples == 0)
            return null;
        if (t.Map.Length == 0 || t.Map[0].First != 1)
            return "영상 목차의 표가 맞지 않습니다.";
        bool packed = t.Sizes is null && t.Kind == "soun"; // 압축하지 않은 소리는 크기 칸이 1이고 실제 크기는 따로 적힌다
        long k = 0;
        int m = 0;
        Span<byte> b = stackalloc byte[4];
        for (int c = 0; c < t.Chunks.Length && k < t.Samples; c++)
        {
            cancel.ThrowIfCancellationRequested();
            while (m + 1 < t.Map.Length && t.Map[m + 1].First <= c + 1)
                m++;
            long at = t.Chunks[c];
            for (uint i = 0; i < t.Map[m].Per && k < t.Samples; i++, k++)
            {
                long size = t.Sizes is null ? packed ? 1 : t.Fixed : t.Sizes[k];
                bool inside = false;
                foreach (var (f, e) in data)
                    if (at >= f && at + size <= e)
                    {
                        inside = true;
                        break;
                    }

                if (!inside)
                    return "영상 목차가 파일 밖이나 엉뚱한 자리를 가리킵니다.";
                if (t.Nal is 2 or 4 && t.Kind == "vide")
                {
                    long p = at, end = at + size;
                    while (p < end)
                    {
                        if (p + t.Nal >= end || !At(s, p, b[..t.Nal]))
                            return Broken(k);
                        long n = t.Nal == 4 ? BE(b, 0) : b[0] << 8 | b[1];
                        if (n < 1 || p + t.Nal + n > end)
                            return Broken(k);
                        At(s, p + t.Nal, b[..1]);
                        if ((b[0] & 0x80) != 0)
                            return Broken(k);
                        p += t.Nal + n;
                    }
                }

                at += size;
            }
        }

        return k < t.Samples ? "영상 목차에 적힌 장면 수가 맞지 않습니다." : null;
        string Broken(long k) => $"{When(t, k)} 뒤에서 오류가 발견됐습니다. 그 앞부분은 볼 수 있습니다.";
        static string When(Track t, long k) => $"장면 {Text.Count(t.Samples)}개 가운데 {Text.Count(k + 1)}번째";
    }

    public static string? BlindAudio(Layout l) => l.Tracks.Any(t => t.Kind == "soun" && Raw.Contains(t.Codec)) ? "압축하지 않은 소리" : null;
    /// <summary>모든 장면과 소리를 끝까지 풀어 본다. 오류가 하나라도 있거나 나온 장면 수가 목차와 다르면 통과가 아니다.</summary>
    public static async Task<CheckResult> DecodeAsync(EngineCatalog engines, Workspace ws, string file, Layout l, IProgress<double>? progress, CancellationToken cancel)
    {
        string dir = ws.EngineDir("ffmpeg");
        var count = new Dictionary<int, long>();
        var kinds = new Dictionary<int, string>();
        double at = 0, scale = 0;
        try
        {
            var spec = new EngineSpec(engines.Ffmpeg, ["-nostdin", "-hide_banner", "-v", "error", "-xerror", "-err_detect", "explode", "-threads", "4", "-protocol_whitelist", "file,pipe", "-ignore_editlist", "1", "-f", "mov", "-i", file, "-map", "0:v?", "-map", "0:a?", "-fps_mode", "passthrough", "-f", "framecrc", "-"], dir)
            {
                TimeLimit = TimeSpan.FromHours(12),
                StallLimit = TimeSpan.FromMinutes(3),
                MemoryLimit = 3L << 30
            };
            var r = await EngineProcess.RunAsync(spec, async (s, ct) =>
            {
                using var reader = new StreamReader(s, Encoding.Latin1);
                while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
                {
                    if (line.StartsWith("#media_type ", StringComparison.Ordinal))
                    {
                        var p = line[12..].Split(':');
                        if (p.Length == 2 && int.TryParse(p[0], out int k))
                            kinds[k] = p[1].Trim();
                        continue;
                    }

                    if (line.StartsWith("#tb 0:", StringComparison.Ordinal))
                    {
                        var p = line[6..].Trim().Split('/');
                        if (p.Length == 2 && double.TryParse(p[0], CultureInfo.InvariantCulture, out double a) && double.TryParse(p[1], CultureInfo.InvariantCulture, out double b) && b > 0)
                            scale = a / b;
                        continue;
                    }

                    if (line.StartsWith('#'))
                        continue;
                    var f = line.Split(',');
                    if (f.Length < 3 || !int.TryParse(f[0], out int id))
                        continue;
                    count[id] = count.GetValueOrDefault(id) + 1;
                    if (id == 0 && long.TryParse(f[2], out long pts))
                    {
                        at = Math.Max(at, pts * scale);
                        if (l.Info.Duration > 0 && count[id] % 15 == 0)
                            progress?.Report(Math.Clamp(at / l.Info.Duration, 0, 1));
                    }
                }
            }, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            string raw = $"{r.Describe()} {First(r.StdErr, file)}".Trim();
            if (r.End is EngineEnd.TimedOut or EngineEnd.OutOfMemory)
                return CheckResult.Unsure(Decoder, "검사가 너무 오래 걸리거나 메모리를 너무 많이 써서 끝내지 못했습니다.", l.Info) with
                {
                    Raw = raw
                };
            if (!r.Ok || r.StdErr.Length > 0)
                return r.StdErr.Contains("Decoder not found", StringComparison.OrdinalIgnoreCase) || r.StdErr.Contains("not currently supported", StringComparison.OrdinalIgnoreCase) || r.StdErr.Contains("no decoder", StringComparison.OrdinalIgnoreCase) ? CheckResult.CannotCheck(Decoder, "복구냥이 풀지 못하는 방식의 영상입니다.", l.Info) with
                {
                    Raw = raw
                }

                : CheckResult.Damaged(Decoder, at >= 1 ? $"{Clock(at)} 뒤에서 오류가 발견됐습니다. 앞부분은 볼 수 있습니다." : "시작 부분에서 오류가 발견됐습니다.", l.Info) with
                {
                    Raw = raw
                };
            if (l.Fragmented)
                return CheckResult.Unsure(Decoder, "끝까지 오류 없이 재생되지만, 조각으로 나눠 담는 방식의 영상이라 빠진 장면이 있는지는 알 수 없습니다.", l.Info);
            foreach (var kind in new[]
            {
                ("video", "vide"),
                ("audio", "soun")
            }

            )
            {
                var want = l.Tracks.Where(t => t.Kind == kind.Item2 && !Raw.Contains(t.Codec)).Select(t => t.Samples).ToList();
                var have = kinds.Where(k => k.Value == kind.Item1).Select(k => count.GetValueOrDefault(k.Key)).ToList();
                if (want.Count == 0)
                    continue;
                long miss = want.Sum() - have.Sum();
                if (have.Count < want.Count || miss > (kind.Item1 == "audio" ? 2 * want.Count : 0))
                    return CheckResult.Damaged(Decoder, $"목차에 적힌 {(kind.Item1 == "video" ? "장면" : "소리")} 가운데 {Text.Count(Math.Max(1, miss))}개가 나오지 않았습니다.", l.Info) with
                    {
                        Raw = $"{want.Sum()} / {have.Sum()}"
                    };
            }

            if (BlindAudio(l) is { } blind)
                return CheckResult.Unsure(Decoder, $"장면은 끝까지 오류 없이 나왔습니다. 다만 {blind}는 맞는지 확인할 방법이 없습니다.", l.Info);
            return CheckResult.Pass(Decoder, false, l.Info);
        }
        finally
        {
            ws.Clean(dir);
        }
    }

    static string Clock(double s) => s >= 60 ? $"{(int)(s / 60)}분 {(int)s % 60}초" : $"{(int)s}초";
    /// <summary>엔진의 오류 글에서 첫 줄만, 파일 경로는 빼고 남긴다.</summary>
    internal static string First(string err, string file)
    {
        string l = err.Split('\n').FirstOrDefault(x => x.Trim().Length > 0) ?? "";
        l = l.Replace(file, "(파일)", StringComparison.OrdinalIgnoreCase);
        return Exif.Clean(l.Length > 200 ? l[..200] : l);
    }
}
