using System.Globalization;
using System.Security.Cryptography;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

/// <summary>지금은 원본을 읽을 수 없다. 파일이 잘못된 것이 아니므로 나중에 다시 하면 된다.</summary>
public sealed class SourceBusyException(string message) : IOException(message);
public sealed record Extracted(long Size, string Sha256, bool AllZero, bool Complete);
/// <summary>후보의 바이트를 꺼낸다. 자리 정보가 완전하면 원본에서 바로 읽고, 아니면(작은 NTFS 파일, 압축 파일) icat에 맡긴다.</summary>
public sealed class Extractor(EngineCatalog engines, Func<SourceReader> open, Workspace ws)
{
    public Extractor(EngineCatalog engines, SourceReader source, Workspace ws) : this(engines, () => source, ws)
    {
    }

    public SourceReader Source => open();
    /// <summary>원본 장치가 도중에 사라졌는지 묻는 길. 작업이 채워 준다.</summary>
    public Func<bool>? Lost { get; init; }
    public bool SourceLost => Lost?.Invoke() == true;

    public static bool CanReadDirect(Candidate c, IReadOnlyList<Extent> ex) => c.Size > 0 && ex.Sum(x => x.Length) >= c.Size;
    /// <summary>
    /// 후보를 <paramref name = "target"/>에 쓴다. 정밀 검색 후보는 이미 작업 폴더에 꺼내져 있으므로 거기서 복사한다.
    /// </summary>
    public async Task<Extracted> CopyAsync(Candidate c, Stream target, IProgress<long>? progress, CancellationToken cancel)
    {
        if (c.Size == 0)
            return new Extracted(0, Convert.ToHexStringLower(SHA256.HashData([])), false, true);
        if (c.Stage is not null)
        {
            ws.Root.RequirePrivateFile(c.Stage);
            await using var s = new FileStream(ws.Full(c.Stage), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan | FileOptions.Asynchronous);
            return await PumpAsync(s.ReadAsync, c.Size, target, progress, cancel).ConfigureAwait(false);
        }

        var ex = ws.Store.Extents(c.Id);
        if (CanReadDirect(c, ex))
        {
            using var s = new ExtentStream(Source, ex, c.Size);
            return await PumpAsync((b, ct) => ValueTask.FromResult(s.Read(b.Span)), c.Size, target, progress, cancel).ConfigureAwait(false);
        }

        if (c.Engine != Engine.Tsk || c.Inode is null || (c.Marks & (Mark.NameReused | Mark.StartReused)) != 0)
            return new Extracted(0, "", false, false);
        return await IcatAsync(c, target, progress, cancel).ConfigureAwait(false);
    }

    public async Task<Extracted> IcatAsync(Candidate c, Stream target, IProgress<long>? progress, CancellationToken cancel)
    {
        string dir = ws.EngineDir("icat");
        try
        {
            Extracted? got = null;
            // -r: 지운 파일을 되살리는 방식으로 읽기
            var spec = new EngineSpec(engines.Icat, ["-r", "-i", "raw", "-o", (c.FsOffset / 512).ToString(CultureInfo.InvariantCulture), Source.Path, c.Inode!], dir)
            {
                TimeLimit = TimeSpan.FromHours(6),
                StallLimit = TimeSpan.FromMinutes(5),
                MemoryLimit = 1L << 30
            };
            var r = await EngineProcess.RunAsync(spec, async (s, ct) => got = await PumpAsync(s.ReadAsync, c.Size, target, progress, ct).ConfigureAwait(false), cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            if (!r.Ok && !Source.StillThere())
                throw new SourceLostException(SourceReader.LostMessage);
            return got is null ? new Extracted(0, "", false, false) : got with
            {
                Complete = got.Complete && r.Ok
            };
        }
        finally
        {
            ws.Clean(dir);
        }
    }

    static async Task<Extracted> PumpAsync(Func<Memory<byte>, CancellationToken, ValueTask<int>> read, long size, Stream target, IProgress<long>? progress, CancellationToken cancel)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buf = System.Buffers.ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            long done = 0, nextReport = 0;
            bool zero = true;
            while (done < size)
            {
                cancel.ThrowIfCancellationRequested();
                int n = await read(buf.AsMemory(0, (int)Math.Min(buf.Length, size - done)), cancel).ConfigureAwait(false);
                if (n == 0)
                    break;
                sha.AppendData(buf, 0, n);
                if (zero && buf.AsSpan(0, n).IndexOfAnyExcept((byte)0) >= 0)
                    zero = false;
                await target.WriteAsync(buf.AsMemory(0, n), cancel).ConfigureAwait(false);
                done += n;
                if (done >= nextReport)
                {
                    progress?.Report(done);
                    nextReport = done + (8 << 20);
                }
            }

            return new Extracted(done, Convert.ToHexStringLower(sha.GetHashAndReset()), zero && done > 0, done == size);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(buf);
        }
    }

    /// <summary>검사나 미리보기를 위해 작업 폴더에 꺼내 둔다. 이미 있으면 그대로 쓴다.</summary>
    public async Task<(string Path, Extracted? Info)> StageAsync(Candidate c, IProgress<long>? progress, CancellationToken cancel)
    {
        if (c.Stage is not null && File.Exists(ws.Full(c.Stage)))
        {
            ws.Root.RequirePrivateFile(c.Stage);
            return (ws.Full(c.Stage), null);
        }
        string rel = $@"stage\{c.Id / 1000:D4}\{c.Id}.dat";
        var created = ws.Root.CreateUnique(rel);
        rel = created.Relative;
        string full = ws.Full(rel);
        Extracted info;
        bool keep = false;
        await using (var f = created.Stream)
        {
            try
            {
                info = await CopyAsync(c, f, progress, cancel).ConfigureAwait(false);
                keep = true;
            }
            finally
            {
                if (!keep)
                {
                    f.Dispose();
                    File.Delete(full);
                }
            }
        }

        ws.Store.SetStage(c.Id, rel, info.Complete ? info.Sha256 : null);
        if (info.AllZero)
            ws.Store.AddMarks(c.Id, Mark.AllZero);
        c.Stage = rel;
        c.Sha256 = info.Sha256;
        return (full, info);
    }
}

/// <summary>원본 여기저기 흩어진 조각을 이어진 파일처럼 읽는다. 쓰기는 없다.</summary>
public sealed class ExtentStream(SourceReader source, IReadOnlyList<Extent> extents, long size) : Stream
{
    long _pos;
    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => size;
    public override long Position { get => _pos; set => _pos = value; }

    public override int Read(Span<byte> buffer)
    {
        if (_pos >= size)
            return 0;
        long at = 0;
        foreach (var x in extents)
        {
            if (_pos < at + x.Length)
            {
                long inside = _pos - at;
                int n = (int)Math.Min(Math.Min(buffer.Length, x.Length - inside), size - _pos);
                int got = source.Read(x.Start + inside, buffer[..n]);
                _pos += got;
                return got;
            }

            at += x.Length;
        }

        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override long Seek(long offset, SeekOrigin origin) => _pos = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _pos + offset,
        _ => size + offset
    };
    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
