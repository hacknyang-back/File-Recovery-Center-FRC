using System.Buffers.Binary;
using System.ComponentModel;
using System.Security.Cryptography;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;
/// <summary>처음부터 끝까지 차례로 읽는 원본. 한 번에 돌려주는 조각에는 읽지 못해 0으로 채운 자리의 목록이 붙는다.</summary>
public interface IBlockWalk : IDisposable
{
    long Length { get; }

    /// <summary>다음 조각을 읽는다. 0이면 끝이다. 연결이 끊기면 <see cref = "SourceLostException"/>을 낸다.</summary>
    int Next(byte[] buffer, List<Extent> bad);
}

public sealed class SourceLostException(string message) : IOException(message);
/// <summary>
/// 원본을 한 번만 차례로 읽는다. 한 덩어리를 못 읽으면 작은 칸으로 나눠 딱 한 번씩만 다시 읽고, 그래도 안 되는 칸은 0으로 채운다.
/// 고장 나는 장치를 자꾸 두드리지 않으려고 같은 칸을 두 번 넘게 읽지 않는다.
/// </summary>
public sealed class BlockWalk(Func<long, Memory<byte>, int> read, long length, int small = 64 << 10) : IBlockWalk
{
    long _at;
    public long Length => length;

    internal string? Image { get; }
    internal void Resume(long offset) => _at = offset;
    public BlockWalk(SourceReader s) : this((o, m) => s.Read(o, m.Span), s.Length)
    {
        if (!s.IsDevice) Image = s.Path;
    }

    public int Next(byte[] buffer, List<Extent> bad)
    {
        int want = (int)Math.Min(buffer.Length, length - _at);
        if (want <= 0)
            return 0;
        if (!Try(_at, buffer.AsMemory(0, want)))
            for (int i = 0; i < want; i += small)
            {
                int n = Math.Min(small, want - i);
                if (Try(_at + i, buffer.AsMemory(i, n)))
                    continue;
                buffer.AsSpan(i, n).Clear();
                if (bad.Count > 0 && bad[^1].Start + bad[^1].Length == _at + i)
                    bad[^1] = bad[^1] with
                    {
                        Length = bad[^1].Length + n
                    };
                else
                    bad.Add(new Extent(_at + i, n));
            }

        _at += want;
        return want;
    }

    bool Try(long at, Memory<byte> into)
    {
        try
        {
            return read(at, into) == into.Length;
        }
        catch (Exception e) when (e is IOException and not SourceLostException or Win32Exception)
        {
            int code = e is Win32Exception w ? w.NativeErrorCode : e.HResult & 0xFFFF;
            // 장치 없음, 준비 안 됨, 연결 끊김, 그런 장치 없음
            if (code is 1167 or 21 or 55 or 433 or 1617 or 6 or 2)
                throw new SourceLostException(SourceReader.LostMessage);
            return false;
        }
    }

    public void Dispose()
    {
    }
}

/// <summary>
/// 관리자 권한으로 도는 작은 읽기 도구와 화면 프로그램이 주고받는 글. 도구는 읽은 내용을 관으로 보내기만 하고 파일을 만들지 않는다.
/// 조각 = 자료 길이(4) + 못 읽은 자리 수(4) + 자리(시작 8, 길이 8) 반복 + 자료. 길이 0은 끝, -1은 연결 끊김이다.
/// </summary>
public static class ReaderPipe
{
    public const int Block = 1 << 20;
    const int MaxBad = 64;
    static ReadOnlySpan<byte> Magic => "FRCREAD1"u8;

    public static void Serve(Stream pipe, IBlockWalk walk, int maxBadSpots = Imager.MaxBadSpots)
    {
        Span<byte> head = stackalloc byte[16];
        Magic.CopyTo(head);
        BinaryPrimitives.WriteInt64LittleEndian(head[8..], walk.Length);
        pipe.Write(head);
        var buf = new byte[Block];
        var bad = new List<Extent>();
        int spots = 0;
        Span<byte> h = stackalloc byte[8];
        Span<byte> x = stackalloc byte[16];
        for (; ; )
        {
            bad.Clear();
            int n;
            try
            {
                n = walk.Next(buf, bad);
            }
            catch (SourceLostException)
            {
                n = -1;
            }

            BinaryPrimitives.WriteInt32LittleEndian(h, n);
            BinaryPrimitives.WriteInt32LittleEndian(h[4..], n > 0 ? bad.Count : 0);
            pipe.Write(h);
            if (n <= 0)
                break;
            foreach (var b in bad)
            {
                BinaryPrimitives.WriteInt64LittleEndian(x, b.Start);
                BinaryPrimitives.WriteInt64LittleEndian(x[8..], b.Length);
                pipe.Write(x);
            }

            pipe.Write(buf, 0, n);
            if ((spots += bad.Count) >= maxBadSpots)
                break; // 받는 쪽도 여기서 멈춘다. 장치를 더 읽지 않는다.
        }

        pipe.Flush();
    }

    public sealed class Client : IBlockWalk
    {
        readonly Stream _s;
        readonly IDisposable? _owner;
        long _at;
        public long Length { get; }

        public Client(Stream s, long expected, IDisposable? owner = null)
        {
            _s = s;
            _owner = owner;
            var h = new byte[16];
            Fill(h);
            if (!h.AsSpan(0, 8).SequenceEqual(Magic))
                throw new IOException("읽기 도구의 응답을 알아볼 수 없습니다.");
            Length = BinaryPrimitives.ReadInt64LittleEndian(h.AsSpan(8));
            if (Length <= 0 || Length != expected)
                throw new IOException("읽기 도구가 연 장치의 크기가 고른 장치와 다릅니다.");
        }

        void Fill(Span<byte> b)
        {
            try
            {
                _s.ReadExactly(b);
            }
            catch (EndOfStreamException)
            {
                throw new SourceLostException("읽기 도구가 갑자기 끝났습니다.");
            }
        }

        public int Next(byte[] buffer, List<Extent> bad)
        {
            Span<byte> h = stackalloc byte[8];
            Fill(h);
            int n = BinaryPrimitives.ReadInt32LittleEndian(h), k = BinaryPrimitives.ReadInt32LittleEndian(h[4..]);
            if (n == 0)
                return _at == Length ? 0 : throw new SourceLostException("장치를 끝까지 읽지 못했습니다.");
            if (n == -1)
                throw new SourceLostException("원본 장치의 연결이 끊겼습니다.");
            if (n < 0 || n > buffer.Length || k is < 0 or > MaxBad || n > Length - _at)
                throw new IOException("읽기 도구의 응답이 잘못됐습니다.");
            Span<byte> x = stackalloc byte[16];
            for (int i = 0; i < k; i++)
            {
                Fill(x);
                var e = new Extent(BinaryPrimitives.ReadInt64LittleEndian(x), BinaryPrimitives.ReadInt64LittleEndian(x[8..]));
                if (e.Start < _at || e.Length <= 0 || e.Start + e.Length > _at + n)
                    throw new IOException("읽기 도구의 응답이 잘못됐습니다.");
                bad.Add(e);
            }

            Fill(buffer.AsSpan(0, n));
            _at += n;
            return n;
        }

        public void Dispose()
        {
            _s.Dispose();
            _owner?.Dispose();
        }
    }
}

public sealed record ImageProgress(long Done, long Total, double PerSecond, TimeSpan? Left, int BadSpots);
public enum ImageEnd
{
    Completed,
    Cancelled,
    ReadErrors,
    Disconnected,
    OutOfSpace,
    /// <summary>복사는 끝났지만 작업 기록에 적지 못했다. 복사본은 남겨 둔다.</summary>
    NotNoted
}

public sealed record ImageResult(ImageEnd End, string Relative, long Size, string? Sha256, IReadOnlyList<Extent> Bad, string Message);
/// <summary>원본 전체를 작업 폴더의 raw 이미지 하나로 복사한다. 이어하기는 없다. 멈추면 만들던 복사본은 지운다.</summary>
public static class Imager
{
    /// <summary>못 읽은 자리가 이만큼 나오면 장치 고장으로 보고 멈춘다. 실제 고장 난 장치로 재 본 값이 아니라 조심스럽게 정한 값이다.</summary>
    public const int MaxBadSpots = 3;
    public const string FileName = "copy.img";
    public static long Reserve => 1L << 30;

    public static async Task<ImageResult> CopyAsync(IBlockWalk src, Workspace ws, IProgress<ImageProgress>? progress, CancellationToken cancel, long? reserve = null)
    {
        var bad = new List<Extent>();
        long done = 0;
        long keep = reserve ?? Reserve;
        string full = ws.Full(FileName);
        if (File.Exists(full))
        {
            ws.Root.Recheck();
            ws.Root.RequirePrivateFile(FileName);
            if (ws.Store.Get("image_sha256") is not { } previous ||
                !Saver.HashOnDisk(full, cancel).Equals(previous, StringComparison.OrdinalIgnoreCase))
                throw new IOException("이전에 남은 복사본을 확인할 수 없습니다. 새 작업 폴더에서 시작해 주세요.");
            // Keep the previous complete copy when retrying in the same workspace.
            File.Move(full, full + "." + Guid.NewGuid().ToString("N") + ".bak", false);
            ws.Store.Set("image_sha256", null);
        }
        if (WriteGuard.FreeSpace(ws.Path) is long free && free < src.Length + keep)
            return Stop(ImageEnd.OutOfSpace, $"복사본을 만들려면 {Text.Size(src.Length + keep)}가 필요하지만 {Text.Size(free)}만 남아 있습니다.");
        // Only regular, locked image files can opt into resuming. Never repeat
        // a physical read just to fingerprint a failing device.
        var image = (src as BlockWalk)?.Image;
        string? input = image is null ? null : await Task.Run(() => Saver.HashOnDisk(image, cancel)).ConfigureAwait(false);
        const string partial = "copy.partial";
        if (input is not null && File.Exists(ws.Full(partial)) && ws.Store.Get("prefix_input") != input)
            throw new IOException("이전 이미지와 내용이 다릅니다. 다른 작업 폴더를 골라 주세요.");
        string? sha = null;
        bool preserved = false;
        ImageEnd end = ImageEnd.Completed;
        string why = "";
        await Task.Run(() =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = new byte[ReaderPipe.Block];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long tick = 0;
            var one = new List<Extent>();
            FileStream Open()
            {
                if (input is null || !File.Exists(ws.Full(partial)))
                    return ws.Root.Create(FileName, 0, FileOptions.SequentialScan);
                ws.Root.Recheck();
                ws.Root.RequirePrivateFile(partial);
                using (var previous = File.OpenRead(ws.Full(partial)))
                {
                    if (SaveReceipt.FileId(previous) != ws.Store.Get("prefix_id") ||
                        previous.Length > src.Length || previous.Length.ToString() != ws.Store.Get("prefix_bytes"))
                        throw new IOException("보관한 이미지 조각이 바뀌었습니다.");
                    for (int n; (n = previous.Read(buf)) > 0;)
                    {
                        cancel.ThrowIfCancellationRequested();
                        hash.AppendData(buf, 0, n);
                        done += n;
                    }
                    if (Convert.ToHexStringLower(hash.GetCurrentHash()) != ws.Store.Get("prefix_hash"))
                        throw new IOException("보관한 이미지 내용이 달라 이어서 쓰지 않았습니다.");
                }
                ws.Root.Recheck();
                File.Move(ws.Full(partial), full, false);
                ws.Root.RequirePrivateFile(FileName);
                var f = new FileStream(full, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                try
                {
                    if (SaveReceipt.FileId(f) != ws.Store.Get("prefix_id") || f.Length != done)
                        throw new IOException("복사 대상이 달라졌습니다.");
                    ws.Store.Set("image_resumed", done.ToString());
                    ((BlockWalk)src).Resume(done);
                    f.Position = done;
                    return f;
                }
                catch { f.Dispose(); throw; }
            }
            using var f = Open();
            try
            {
                for (; ; )
                {
                    if (cancel.IsCancellationRequested)
                    {
                        end = ImageEnd.Cancelled;
                        break;
                    }

                    one.Clear();
                    // 고장 난 장치는 읽기 명령 하나에 몇 분씩 대답하지 않기도 한다. 그래도 취소는 바로 듣는다.
                    var next = Task.Run(() => src.Next(buf, one), CancellationToken.None);
                    Task.WaitAny([next], Timeout.Infinite, cancel);
                    int n = next.GetAwaiter().GetResult();
                    if (n == 0)
                        break;
                    f.Write(buf, 0, n);
                    hash.AppendData(buf, 0, n);
                    done += n;
                    bad.AddRange(one);
                    if (bad.Count >= MaxBadSpots)
                    {
                        end = ImageEnd.ReadErrors;
                        break;
                    }

                    if (done != ReaderPipe.Block && clock.ElapsedMilliseconds - tick < 300)
                        continue;
                    tick = clock.ElapsedMilliseconds;
                    ws.Store.Set("image_progress", $"[0,{done})/{src.Length} 오류 {string.Join(' ', bad.Select(b => $"{b.Start}+{b.Length}"))}");
                    double v = done / clock.Elapsed.TotalSeconds;
                    progress?.Report(new ImageProgress(done, src.Length, v, clock.Elapsed.TotalSeconds < 3 ? null : TimeSpan.FromSeconds((src.Length - done) / Math.Max(1, v)), bad.Count));
                }

                if (end == ImageEnd.Completed)
                {
                    f.Flush(true);
                    if (done != src.Length)
                    {
                        end = ImageEnd.Disconnected;
                        why = "장치를 끝까지 읽지 못했습니다.";
                    }
                    else
                        sha = Convert.ToHexStringLower(hash.GetHashAndReset());
                }
            }
            catch (OperationCanceledException)
            {
                end = ImageEnd.Cancelled;
            }
            catch (SourceLostException e)
            {
                end = ImageEnd.Disconnected;
                why = e.Message;
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 112 or 39)
            {
                end = ImageEnd.OutOfSpace;
            }
            if (end == ImageEnd.Cancelled && input is not null && done > 0 && bad.Count == 0 && f.Length == done)
            {
                f.Flush(true);
                ws.Store.Transaction(() =>
                {
                    ws.Store.Set("prefix_input", input);
                    ws.Store.Set("prefix_hash", Convert.ToHexStringLower(hash.GetCurrentHash()));
                    ws.Store.Set("prefix_bytes", done.ToString());
                    ws.Store.Set("prefix_id", SaveReceipt.FileId(f));
                });
                f.Dispose();
                ws.Root.Recheck();
                File.Move(full, ws.Full(partial), false);
                preserved = true;
            }
        }, CancellationToken.None).ConfigureAwait(false);
        if (preserved)
            return Stop(end, $"이미지의 앞 {Text.Size(done)}를 따로 보관했습니다. 같은 이미지를 확인하고 이어서 복사할 수 있습니다.");
        if (end != ImageEnd.Completed)
        {
            try
            {
                File.Delete(full);
            }
            catch (IOException)
            {
            }
        }
        else
            progress?.Report(new ImageProgress(done, src.Length, 0, TimeSpan.Zero, bad.Count));
        var r = end switch
        {
            ImageEnd.Completed => new ImageResult(end, FileName, done, sha, bad, bad.Count == 0 ? "복사를 마쳤습니다. 이제 원본 장치를 빼도 됩니다. 이후 작업은 복사본에서 진행합니다." : $"복사를 마쳤습니다. 읽지 못한 곳이 {bad.Count}군데 있어 그 자리는 0으로 채웠습니다. 이제 원본 장치를 빼도 됩니다."),
            ImageEnd.Cancelled => Stop(end, "복사를 취소했습니다. 만들던 복사본은 지웠습니다."),
            ImageEnd.ReadErrors => Stop(end, "장치에서 읽지 못하는 곳이 반복해서 나와 작업을 멈췄습니다. 장치가 고장 나고 있을 수 있고, 계속 읽으면 더 나빠질 수 있습니다."),
            ImageEnd.OutOfSpace => Stop(end, "작업 폴더의 공간이 부족해 복사를 멈췄습니다."),
            _ => Stop(end, why + " 만들던 복사본은 지웠습니다."),
        };
        if (end == ImageEnd.Completed)
            try
            {
                // 해시가 적혀 있으면 "복사를 마쳤다"는 뜻이므로 맨 나중에 적는다. 그래야 못 읽은 자리를 잊은 채 온전한 복사본으로 다루지 않는다.
                ws.Store.Set("image_progress", $"[0,{done})/{src.Length}");
                ws.Store.Set("image_bad", string.Join(' ', bad.Select(b => $"{b.Start}+{b.Length}")));
                ws.Store.Set("image_sha256", sha);
            }
            catch (SqliteException)
            {
                return Stop(ImageEnd.NotNoted, $"장치는 끝까지 복사했지만 작업 기록에 적지 못해 이어서 찾을 수 없습니다. 복사본은 지우지 않고 남겨 뒀습니다: {full}{(bad.Count == 0 ? "" : $" 읽지 못한 곳이 {bad.Count}군데 있어 그 자리는 0으로 채웠습니다.")} 작업 폴더가 있는 디스크의 남은 공간을 확인한 뒤, 첫 화면의 \"이미지 파일에서 찾을래요\"로 이 파일을 열면 다시 복사하지 않고 찾을 수 있습니다.");
            }

        try
        {
            ws.Store.Log("image", $"{end} {done}/{src.Length} 못 읽은 곳 {bad.Count} {sha}");
        }
        catch (SqliteException)
        {
            // 사건 기록 한 줄이 빠질 뿐이다. 복사 결과는 그대로 알린다.
        }

        return r;
        ImageResult Stop(ImageEnd e, string m) => new(e, FileName, done, null, bad, m);
    }
}
