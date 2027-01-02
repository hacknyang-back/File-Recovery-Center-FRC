using System.Buffers.Binary;
using System.Globalization;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Media;
/// <summary>화면에 그릴 점들. 위에서 아래로, 한 점에 파랑 초록 빨강 3바이트다.</summary>
public sealed record Picture(int Width, int Height, byte[] Bgr)
{
    public int Pages { get; init; } = 1;
    public bool Embedded { get; init; }
}
/// <summary>
/// 미리보기 그림. 복구한 파일은 믿을 수 없으므로 화면 프로그램이 직접 풀지 않는다.
/// 권한을 뺀 FFmpeg 프로세스가 풀어 단순한 점 자료(BMP)로 바꾸고, 우리는 크기를 확인한 점만 읽는다.
/// </summary>
public sealed class Thumbs(RecoveryJob job) : IAsyncDisposable
{
    const int KeepCount = 600;
    public const long MaxPhoto = 200L << 20;
    // 형식을 스스로 알아맞히게 두지 않는다. 다른 파일을 읽게 하는 재생 목록 같은 형식이 끼어들 수 있기 때문이다.
    static readonly Dictionary<string, string> Demuxer = new()
    {
        [".jpg"] = "jpeg_pipe",
        [".jpeg"] = "jpeg_pipe",
        [".jpe"] = "jpeg_pipe",
        [".png"] = "png_pipe",
        [".gif"] = "gif",
        [".heic"] = "mov",
        [".heif"] = "mov",
        [".avif"] = "mov",
        [".bmp"] = "bmp_pipe",
        [".webp"] = "webp_pipe",
        [".tif"] = "tiff_pipe",
        [".tiff"] = "tiff_pipe",
        [".psd"] = "psd_pipe",
        [".mp4"] = "mov",
        [".mov"] = "mov",
        [".m4v"] = "mov",
        [".3gp"] = "mov",
        [".avi"] = "avi",
        [".mkv"] = "matroska",
        [".webm"] = "matroska",
        [".mpg"] = "mpeg",
        [".mts"] = "mpegts",
        [".m2ts"] = "mpegts",
        [".wmv"] = "asf",
        [".flv"] = "flv"
    };
    readonly record struct ContentKey(string Hash, long Size, string Extension, int Side, int At, int Parts);
    readonly Dictionary<(long, int, int, int), (Picture? P, long Used, ContentKey? Content)> _have = [];
    readonly Dictionary<Picture, int> _owners = new(ReferenceEqualityComparer.Instance);
    long _bytes;
    Picture? Shared(ContentKey key) => _have.Values.FirstOrDefault(v => v.Content == key && v.P is not null).P;
    readonly SemaphoreSlim _slots = new(3, 3);
    readonly CancellationTokenSource _life = new();
    long _clock;
    int _running;
    static bool Raw(string ext) => ext is ".nef" or ".cr2" or ".dng" or ".arw" or ".pef" or ".srw" or ".nrw";
    public static bool Can(Candidate c) => (Demuxer.ContainsKey(c.Extension) || Raw(c.Extension) || c.Extension == ".pdf" && PageRenderer.Available) && c.Size > 0 && (c.Kind == FileKind.Video || c.Size <= MaxPhoto);
    public Picture? Peek(Candidate c, int side)
    {
        lock (_have)
            return _have.TryGetValue((c.Id, side, 0, 1), out var h) ? h.P : null;
    }

    /// <summary>사진 한 장이나 영상의 한 장면. 못 만들면 null이고, 그 사실만으로 파일 상태를 바꾸지 않는다.</summary>
    /// <param name = "at">영상에서 몇 번째 장면인지(0부터 parts-1).</param>
    public async Task<Picture?> GetAsync(Candidate c, int side, int at, int parts, CancellationToken cancel)
    {
        if (!Can(c) || !job.Readable(c) || side is < 1 or > 4096 || at < 0 || parts < 1)
            return null;
        var key = (c.Id, side, at, parts);
        lock (_have)
            if (_have.TryGetValue(key, out var h))
            {
                _have[key] = (h.P, ++_clock, h.Content);
                return h.P;
            }

        using var ct = CancellationTokenSource.CreateLinkedTokenSource(cancel, _life.Token);
        Interlocked.Increment(ref _running);
        try
        {
            await _slots.WaitAsync(ct.Token).ConfigureAwait(false);
            try
            {
                lock (_have)
                    if (_have.TryGetValue(key, out var h))
                        return h.P;
                ContentKey? content = null;
                var p = await Make(c, side, at, parts, ct.Token, key => content = key).ConfigureAwait(false);
                lock (_have)
                {
                    if (ct.IsCancellationRequested) return null;
                    if (_have.TryGetValue(key, out var existing)) return existing.P;
                    if (content is { } identity) p = Shared(identity) ?? p;
                    if (p is not null)
                    {
                        int owners = _owners.GetValueOrDefault(p);
                        if (owners == 0) _bytes += p.Bgr.LongLength;
                        _owners[p] = owners + 1;
                    }
                    _have[key] = (p, ++_clock, content);
                    if (_have.Count > KeepCount || _bytes > 80L << 20)
                        foreach (var entry in _have.OrderBy(x => x.Value.Used).ToList())
                        {
                            _have.Remove(entry.Key);
                            if (entry.Value.P is { } old && --_owners[old] == 0)
                            {
                                _owners.Remove(old);
                                _bytes -= old.Bgr.LongLength;
                            }
                            if (_bytes <= 64L << 20 && _have.Count <= KeepCount * 3 / 4) break;
                        }
                }

                return p;
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Native.SqliteException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    async Task<Picture?> Make(Candidate c, int side, int at, int parts, CancellationToken cancel, Action<ContentKey> remember)
    {
        var ws = job.Ws;
        string file, dir = ws.EngineDir("thumb");
        string? temp = null;
        try
        {
            if (c.Stage is not null)
                file = ws.Full(c.Stage);
            else if (c.Kind == FileKind.Video)
            {
                if (Safety.WriteGuard.FreeSpace(ws.Path) is long free && free < c.Size + (2L << 30))
                    return null;
                (file, _) = await job.Extractor.StageAsync(c, null, cancel).ConfigureAwait(false);
            }
            else
            {
                string rel = $@"cache\{c.Id}-{Guid.NewGuid():N}.dat";
                temp = ws.Full(rel);
                Extracted copy;
                await using (var f = ws.Root.Create(rel))
                    copy = await job.Extractor.CopyAsync(c, f, null, cancel).ConfigureAwait(false);
                // Never share by a guessed name, offset or database hash. Only a complete
                // fresh read may reuse a decoded image with the same rendering options.
                if (copy.Complete && copy.Size == c.Size && copy.Sha256.Length == 64)
                {
                    var identity = new ContentKey(copy.Sha256, c.Size, c.Extension, side, at, parts);
                    remember(identity);
                    lock (_have)
                        if (Shared(identity) is { } same) return same;
                }
                file = temp;
            }

            if (c.Extension == ".pdf" || c.Extension is ".tif" or ".tiff" && PageRenderer.Available && c.Size <= 128L << 20)
            {
                if (c.Size > 128L << 20) return null;
                var result = await PageRenderer.Render(file, c.Extension == ".pdf", at, side, dir, cancel).ConfigureAwait(false);
                if (result is not null || c.Extension == ".pdf" || at > 0) return result;
            }
            bool embedded = Raw(c.Extension);
            if (embedded)
            {
                // Only the explicitly referenced JPEG in IFD1, never an arbitrary signature.
                byte[] head;
                using (var raw = File.OpenRead(file))
                {
                    head = new byte[(int)Math.Min(raw.Length, 16L << 20)];
                    await raw.ReadExactlyAsync(head, cancel).ConfigureAwait(false);
                }
                if (Check.Exif.Thumb(head) is not { } thumb || !head.AsSpan(thumb.At, thumb.Size).StartsWith(new byte[] { 255, 216, 255 }))
                    return null;
                string rel = $@"cache\{Guid.NewGuid():N}.jpg";
                using (var jpeg = ws.Root.Create(rel)) jpeg.Write(head, thumb.At, thumb.Size);
                if (temp is not null) File.Delete(temp);
                file = temp = ws.Full(rel);
            }
            var args = new List<string>
            {
                "-nostdin",
                "-hide_banner",
                "-v",
                "error",
                "-threads",
                "2",
                "-protocol_whitelist",
                "file,pipe"
            };
            double when = c.Kind == FileKind.Video && c.Duration > 0 && parts > 1 ? c.Duration * (at + 0.5) / parts : 0;
            if (when > 0)
                args.AddRange(["-ss", when.ToString("0.###", CultureInfo.InvariantCulture)]);
            string select = c.Extension == ".gif" && at > 0 ? $"select=eq(n\\,{at})," : "";
            args.AddRange(["-f", embedded ? "jpeg_pipe" : Demuxer[c.Extension], "-i", file, "-map", "0:v:0", "-frames:v", "1", "-vf", $"{select}scale=w='min({side},iw)':h='min({side},ih)':force_original_aspect_ratio=decrease", "-pix_fmt", "bgr24", "-c:v", "bmp", "-f", "image2pipe", "-"]);
            using var m = new MemoryStream();
            var r = await EngineProcess.RunAsync(new EngineSpec(job.Engines.Ffmpeg, args, dir) { TimeLimit = TimeSpan.FromSeconds(40), StallLimit = TimeSpan.FromSeconds(20), MemoryLimit = 1L << 30 }, async (s, t) =>
            {
                var b = new byte[1 << 16];
                int n;
                while ((n = await s.ReadAsync(b, t).ConfigureAwait(false)) > 0)
                    if (m.Length + n <= 64 << 20)
                        m.Write(b, 0, n);
            }, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            var picture = Bmp(m.GetBuffer().AsSpan(0, (int)m.Length), side);
            return embedded && picture is not null ? picture with { Embedded = true } : picture;
        }
        finally
        {
            ws.Clean(dir);
            if (temp is not null)
                try
                {
                    File.Delete(temp);
                }
                catch (IOException)
                {
                }
        }
    }

    /// <summary>FFmpeg가 쓴 24비트 BMP만 읽는다. 크기와 길이가 맞지 않으면 그리지 않는다.</summary>
    internal static Picture? Bmp(ReadOnlySpan<byte> b, int side)
    {
        if (b.Length < 54 || b[0] != 'B' || b[1] != 'M')
            return null;
        int off = BinaryPrimitives.ReadInt32LittleEndian(b[10..]), w = BinaryPrimitives.ReadInt32LittleEndian(b[18..]), h = BinaryPrimitives.ReadInt32LittleEndian(b[22..]), bits = BinaryPrimitives.ReadInt16LittleEndian(b[28..]), pack = BinaryPrimitives.ReadInt32LittleEndian(b[30..]);
        bool down = h < 0;
        if (h == int.MinValue)
            return null;
        h = Math.Abs(h);
        if (w < 1 || h < 1 || w > side || h > side || bits != 24 || pack != 0 || off < 54)
            return null;
        int row = (w * 3 + 3) / 4 * 4;
        if ((long)off + (long)row * h > b.Length)
            return null;
        var px = new byte[w * 3 * h];
        for (int y = 0; y < h; y++)
            b.Slice(off + row * (down ? y : h - 1 - y), w * 3).CopyTo(px.AsSpan(y * w * 3));
        return new Picture(w, h, px);
    }

    /// <summary>글자 파일의 앞부분. 풀거나 실행하는 것이 없으므로 직접 읽는다.</summary>
    public async Task<string?> TextAsync(Candidate c, CancellationToken cancel)
    {
        if (c.Extension is not (".txt" or ".csv" or ".md" or ".log" or ".json" or ".xml") || c.Size == 0 || !job.Readable(c))
            return null;
        try
        {
            using var m = new MemoryStream();
            var head = new Candidate
            {
                Id = c.Id,
                Engine = c.Engine,
                Stage = c.Stage,
                Size = c.Size,
                Inode = c.Inode,
                FsOffset = c.FsOffset,
                Marks = c.Marks,
                Name = c.Name
            };
            if (c.Size > 1 << 20)
                return null;
            await job.Extractor.CopyAsync(head, m, null, cancel).ConfigureAwait(false);
            byte[] b = m.ToArray();
            int n = Math.Min(b.Length, 6000);
            string s = b is [0xFF, 0xFE, ..] ? System.Text.Encoding.Unicode.GetString(b, 2, n - 2 & ~1) : System.Text.Encoding.UTF8.GetString(b, 0, n);
            return string.Concat(s.Take(3000).Select(ch => ch is '\n' or '\t' ? ch : ch == '\r' ? '\0' : char.IsControl(ch) || JobReport.SafeText(ch.ToString()) == "□" ? '·' : ch)).Replace("\0", "");
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _life.Cancel();
        lock (_have) { _have.Clear(); _owners.Clear(); _bytes = 0; }
        for (int i = 0; i < 100 && Volatile.Read(ref _running) > 0; i++)
            await Task.Delay(100).ConfigureAwait(false);
    }
}
