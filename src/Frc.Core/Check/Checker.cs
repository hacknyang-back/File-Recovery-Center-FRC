using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Check;
/// <summary>후보 하나를 꺼내 검사하고 결과를 적는다. 확실하지 않으면 언제나 "확인 못 함" 쪽으로 둔다.</summary>
public sealed class Checker(EngineCatalog engines, Extractor extractor, Workspace ws)
{
    public const long InMemory = 256L << 20;
    static readonly HashSet<string> Jpeg = [".jpg", ".jpeg", ".jpe", ".jfif"], Video = [".mp4", ".mov", ".m4v", ".3gp", ".3g2", ".m4a"], Zip = [".zip", ".jar", ".apk"];
    /// <summary>뒤에서 저절로 검사하는 형식. 영상은 오래 걸려 구조만 먼저 보고, 전체 검사는 고른 것만 한다.</summary>
    public static IReadOnlyCollection<string> Automatic { get; } = [.. Jpeg, .. Zip, .. Video, ".png", ".pdf", ".gif", ".docx", ".docm", ".xlsx", ".xlsm", ".pptx", ".pptm", ".hwpx", ".odt", ".ods", ".odp", ".epub", .. Signatures.Keys];

    public static bool HasFull(string ext) => Jpeg.Contains(ext) || Video.Contains(ext) || Zip.Contains(ext) || ZipCheck.IsOffice(ext) || ext is ".png" or ".pdf" or ".gif";
    public static bool IsVideo(string ext) => Video.Contains(ext);
    /// <summary>아직 속까지 검사하지 못하는 형식은 첫머리만 본다. 첫머리가 다르면 열리지 않을 파일이다.</summary>
    static Dictionary<string, byte[][]> Signatures => _sig ??= Build();

    static Dictionary<string, byte[][]>? _sig;
    static Dictionary<string, byte[][]> Build()
    {
        var d = new Dictionary<string, byte[][]>();
        byte[] L(string s) => System.Text.Encoding.Latin1.GetBytes(s);
        void Add(string exts, params byte[][] m)
        {
            foreach (string e in exts.Split(' '))
                d["." + e] = m;
        }

        Add("bmp", L("BM"));
        Add("tif tiff nef arw dng cr2 pef srw nrw", L("II*\0"), L("MM\0*"));
        Add("orf", L("IIRO"), L("IIRS"), L("MMOR"), L("II*\0"));
        Add("rw2", L("IIU\0"));
        Add("raf", L("FUJIFILM"));
        Add("x3f", L("FOVb"));
        Add("psd", L("8BPS"));
        Add("webp avi wav", L("RIFF"), L("RF64"));
        Add("doc xls ppt hwp msg", [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);
        Add("rtf", L("{\\rtf"));
        Add("7z", [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]);
        Add("rar", L("Rar!\x1a\x07"));
        Add("gz", [0x1F, 0x8B]);
        Add("bz2", L("BZh"));
        Add("xz", [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0]);
        Add("mkv webm", [0x1A, 0x45, 0xDF, 0xA3]);
        Add("wmv asf wma", [0x30, 0x26, 0xB2, 0x75]);
        Add("flv", L("FLV"));
        Add("flac", L("fLaC"), L("ID3"));
        Add("ogg opus", L("OggS"));
        Add("mid", L("MThd"));
        Add("amr", L("#!AMR"));
        return d;
    }

    /// <param name = "full">영상까지 끝까지 풀어 볼지. 아니면 영상은 구조만 본다.</param>
    public async Task<CheckResult> CheckAsync(Candidate c, bool full, IProgress<double>? progress, CancellationToken cancel)
    {
        if ((c.Marks & (Mark.NameReused | Mark.StartReused | Mark.OverlapsLive)) != 0 && c.Deleted && !c.Carved)
            return new CheckResult(c.State, c.Reason ?? "", c.Tool ?? "자리 비교");
        CheckResult r;
        try
        {
            r = await Inner(c, full, progress, cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or SourceBusyException or SourceLostException)
        {
            throw; // 파일이 잘못된 것이 아니다
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or EngineMissingException)
        {
            r = CheckResult.CannotCheck("복구냥", "파일을 읽거나 검사하지 못했습니다.") with
            {
                Raw = e.Message
            };
        }
        catch (Exception e)
        {
            r = CheckResult.CannotCheck("복구냥", "검사하다가 예상하지 못한 내용을 만나 멈췄습니다.") with
            {
                Raw = e.GetType().Name
            };
        }

        if (r.OpaqueMetadata) ws.Store.AddMarks(c.Id, Mark.OpaqueMetadata);
        var (state, reason) = ws.Store.SetCheck(c.Id, r.State, r.Reason, r.Tool, r.Raw, r.Checksum, r.PdfLine); // 자리 표시까지 따진 결론은 목록이 낸다
        r = r with
        {
            State = state,
            Reason = reason
        };
        if (r.Media is { } m)
            ws.Store.SetMedia(c.Id, m.Taken, m.Camera, m.Width, m.Height, m.Duration, m.Codec);
        return r;
    }

    async Task<CheckResult> Inner(Candidate c, bool full, IProgress<double>? progress, CancellationToken cancel, string? really = null)
    {
        string ext = really ?? c.Extension;
        if (c.Size == 0)
            return CheckResult.CannotCheck("복구냥", "크기가 0인 빈 파일입니다.");
        if (Video.Contains(ext))
            return await VideoAsync(c, full, progress, cancel).ConfigureAwait(false);
        bool deep = ext is ".tif" or ".tiff" || Jpeg.Contains(ext) || Zip.Contains(ext) || ZipCheck.IsOffice(ext) || ext is ".png" or ".pdf" or ".gif";
        if (!deep)
            return await HeadAsync(c, ext, cancel).ConfigureAwait(false);
        if (c.Size > InMemory && !(Zip.Contains(ext) || ZipCheck.IsOffice(ext)))
            return CheckResult.CannotCheck("복구냥", "파일이 너무 커서 검사하지 않았습니다.");
        byte[]? bytes = null;
        Extracted info;
        if (c.Size <= InMemory)
        {
            bytes = GC.AllocateUninitializedArray<byte>((int)c.Size);
            using var m = new MemoryStream(bytes);
            info = await extractor.CopyAsync(c, m, null, cancel).ConfigureAwait(false);
        }
        else
            info = await extractor.CopyAsync(c, Stream.Null, null, cancel).ConfigureAwait(false);
        if (Gone(c, info) is { } gone)
            return gone;
        ws.Store.SetStage(c.Id, c.Stage, info.Sha256);
        if (bytes is not null)
        {
            var result = Content(ext, bytes, cancel);
            if (ext == ".pdf" && c.Engine == Engine.PhotoRec && result.State == CheckState.FullPassed &&
                (bytes.AsSpan().EndsWith("%%EOF\n"u8) || bytes.AsSpan().EndsWith("%%EOF\r"u8) || bytes.AsSpan().EndsWith("%%EOF\r\n"u8)))
                return result with { PdfLine = true };
            return result;
        }
        var (path, _) = await extractor.StageAsync(c, null, cancel).ConfigureAwait(false);
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return ZipCheck.Run(f, ext, cancel);
    }

    /// <summary>메모리에 올린 내용을 형식에 맞는 검사로 끝까지 본다.</summary>
    internal static CheckResult Content(string ext, byte[] bytes, CancellationToken cancel) => ext switch
    {
        _ when Jpeg.Contains(ext) => JpegCheck.Run(bytes, cancel),
        ".png" => PngCheck.Run(bytes, cancel),
        ".tif" or ".tiff" => Carve.TiffRange.Inspect(bytes, cancel),
        ".gif" => GifCheck.Run(bytes, cancel),
        ".pdf" => PdfCheck.Run(bytes, cancel),
        _ => ZipCheck.Run(new MemoryStream(bytes, false), ext, cancel)
    };

    CheckResult? Gone(Candidate c, Extracted info)
    {
        if (!info.Complete)
            return CheckResult.Damaged("복구냥", $"적힌 크기는 {Text.Size(c.Size)}인데 {Text.Size(info.Size)}만 읽을 수 있습니다.");
        if (!info.AllZero)
            return null;
        ws.Store.AddMarks(c.Id, Mark.AllZero);
        return CheckResult.Broken("복구냥", "이름은 남아 있지만 내용이 모두 비어 있습니다(0). SSD에서는 지운 뒤 내용이 금방 사라지는 일이 흔합니다.");
    }

    async Task<CheckResult> HeadAsync(Candidate c, string ext, CancellationToken cancel)
    {
        bool known = Signatures.TryGetValue(ext, out var sig);
        if (c.Size > InMemory && c.Stage is null)
        {
            // 첫머리와 "모두 0"만 보려고 큰 파일을 통째로 읽지는 않는다. 앞에서 끝까지 고르게 서른두 곳만 읽어 본다.
            if (Direct(c) is not { } s)
                return CheckResult.CannotCheck("첫머리 확인", "내용이 있던 자리를 끝까지 알 수 없어 검사하지 못했습니다.");
            var b = new byte[64 << 10];
            bool zero = true, fits = true;
            for (int i = 0; i < 32; i++)
            {
                cancel.ThrowIfCancellationRequested();
                s.Position = (c.Size - b.Length) / 31 * i;
                int n = s.ReadAtLeast(b, b.Length, false);
                if (n < b.Length)
                    return CheckResult.Damaged("첫머리 확인", "적힌 크기만큼 읽을 수 없습니다.");
                if (i == 0)
                    fits = !known || sig!.Any(m => b.AsSpan().StartsWith(m));
                zero &= b.AsSpan().IndexOfAnyExcept((byte)0) < 0;
            }

            if (zero)
                return CheckResult.Broken("첫머리 확인", "이름은 남아 있지만, 살펴본 서른두 곳이 모두 비어 있습니다(0).");
            if (!fits)
                return CheckResult.Broken("첫머리 확인", $"이름은 {ext}인데 내용은 그 형식이 아닙니다.");
        }
        else
        {
            using var head = new HeadStream();
            var info = await extractor.CopyAsync(c, head, null, cancel).ConfigureAwait(false);
            if (Gone(c, info) is { } gone)
                return gone;
            ws.Store.SetStage(c.Id, c.Stage, info.Sha256);
            if (ext is ".nef" or ".arw" or ".dng" or ".cr2" or ".pef" or ".srw" or ".nrw")
                return CheckResult.CannotCheck("카메라 RAW", "센서 원본은 해독하지 않았습니다. 내장 JPEG이 있으면 작은 미리보기만 보여 줍니다.");
            // FAT32에서 긴 이름을 잃으면 .docx가 .DOC로 보인다. 내용이 ZIP이면 줄기 전의 형식으로 다시 본다.
            if (head.Head.AsSpan().StartsWith("PK\x03\x04"u8) && (ext is ".doc" or ".xls" or ".ppt" or ".hwp"))
                return await Inner(c, false, null, cancel, ext + "x").ConfigureAwait(false) is var r && r.State == CheckState.FullPassed ? r with
                {
                    Reason = r.Reason + $" 이름이 짧게 줄어 원래의 {ext}x가 {ext}로 보입니다. 열리지 않으면 확장자를 {ext}x로 바꿔 보세요."
                } : r;
            if (known && !sig!.Any(m => head.Head.AsSpan().StartsWith(m)))
                return CheckResult.Broken("첫머리 확인", $"이름은 {ext}인데 내용은 그 형식이 아닙니다.");
        }

        return new CheckResult(known ? CheckState.FormatOnly : CheckState.CannotCheck, known ? "파일 종류만 확인했습니다. 내용이 온전한지는 아직 모릅니다." : "복구냥이 검사할 수 없는 종류의 파일입니다. 저장한 뒤 직접 열어 확인해 주세요.", "첫머리 확인");
    }

    async Task<CheckResult> VideoAsync(Candidate c, bool full, IProgress<double>? progress, CancellationToken cancel)
    {
        Mp4Check.Layout layout;
        string path = "";
        if (full)
        {
            if (c.Stage is null && FreeSpace() is long free && free < c.Size + (2L << 30))
                return CheckResult.CannotCheck("복구냥", "작업 폴더에 남은 공간이 부족해 이 영상을 검사하지 못했습니다.");
            (path, var info) = await extractor.StageAsync(c, null, cancel).ConfigureAwait(false);
            if (info is not null && Gone(c, info) is { } gone)
                return gone;
            if (info is null && ws.Store.Find(c.Id)?.Sha256 is null)
            {
                var i = await extractor.CopyAsync(c, Stream.Null, null, cancel).ConfigureAwait(false);
                if (Gone(c, i) is { } g)
                    return g;
                ws.Store.SetStage(c.Id, c.Stage, i.Sha256);
            }
        }

        await using (Stream s = c.Stage is not null ? new FileStream(ws.Full(c.Stage), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16) : Direct(c) ?? Stream.Null)
        {
            if (s == Stream.Null)
                return CheckResult.CannotCheck("복구냥", "영상의 자리를 알 수 없어 검사하지 못했습니다.");
            var buffered = c.Stage is null ? new BufferedStream(s, 1 << 16) : s;
            var (fail, l) = Mp4Check.Structure(buffered, cancel);
            if (fail is not null)
                return fail;
            layout = l!;
        }

        if (!full)
            return new CheckResult(CheckState.FormatOnly, "영상의 구조와 목차만 확인했습니다. 내용이 온전한지는 전체 검사를 해야 알 수 있습니다.", "복구냥 MP4 구조 검사", false, layout.Info);
        return await Mp4Check.DecodeAsync(engines, ws, path, layout, progress, cancel).ConfigureAwait(false);
    }

    long? FreeSpace() => Safety.WriteGuard.FreeSpace(ws.Path);
    Stream? Direct(Candidate c)
    {
        var ex = ws.Store.Extents(c.Id);
        return Extractor.CanReadDirect(c, ex) ? new ExtentStream(extractor.Source, ex, c.Size) : null;
    }

    sealed class HeadStream : Stream
    {
        readonly byte[] _h = new byte[16];
        int _n;
        public byte[] Head => _h[.._n];

        public override void Write(ReadOnlySpan<byte> b)
        {
            int n = Math.Min(b.Length, _h.Length - _n);
            b[..n].CopyTo(_h.AsSpan(_n));
            _n += n;
        }

        public override void Write(byte[] b, int o, int c) => Write(b.AsSpan(o, c));
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken c = default)
        {
            Write(b.Span);
            return ValueTask.CompletedTask;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;

        public override long Position
        {
            get => 0;
            set
            {
            }
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] b, int o, int c) => 0;
        public override long Seek(long o, SeekOrigin s) => 0;
        public override void SetLength(long v)
        {
        }
    }
}
