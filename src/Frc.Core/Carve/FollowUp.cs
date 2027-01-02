using System.Security.Cryptography;
using HackNyang.Frc.Check;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Carve;

public sealed record FollowResult(CarveEnd End, long Added, long Replaced, long Both, bool Limited, bool Holes);

/// <summary>
/// 정밀 검색의 두 번째 단계. PhotoRec이 끝난 뒤 구조를 따라가며 한 번 더 훑고, 찾은 것을 PhotoRec의 결과에 더한다.
/// 합치는 규칙은 하나다. <b>확인된 것만 더하고, PhotoRec이 맞혔을 수 있는 것은 빼지 않는다.</b>
/// - 같은 자리에서 시작해 같은 곳에서 끝나면 같은 파일이다. PhotoRec의 것을 그대로 둔다.
/// - 끝나는 곳이 다르면 둘 다 속까지 검사해서 고른다. 고를 수 없으면 둘 다 남기고 까닭을 적는다.
/// - PhotoRec이 못 찾은 자리면, 검사에서 틀렸다고 나오지 않은 것만 더한다.
/// </summary>
public sealed class FollowUp(SourceReader src, Workspace ws, Checker checker)
{
    public long Reserve { get; init; } = 2L << 30;
    /// <summary>남은 공간을 묻는 손. 시험에서 가득 찬 디스크를 흉내 낼 때만 바꾼다.</summary>
    internal Func<long?> Free { get; init; } = () => WriteGuard.FreeSpace(ws.Path);
    /// <summary>원본을 읽는 손. 시험에서 읽기 오류를 흉내 낼 때만 바꾼다.</summary>
    internal ReadAt Read { get; init; } = src.Read;
    const string Folder = @"stage\follow";
    /// <summary>속에 다른 파일을 섹터에 맞춰 담는 문서(OLE). 그 안에서 나온 것은 따로 보이지 않는다.</summary>
    static readonly HashSet<string> Boxes = [".doc", ".xls", ".ppt", ".hwp", ".msg", ".pst"];
    /// <summary>지금 저장하는 중인지. 저장하고 있는 파일을 목록에서 빼지 않으려고 묻는다.</summary>
    public Func<bool> Saving { get; init; } = () => false;
    /// <summary>검사하느라 읽어도 되는 양. 구조를 따라가는 한도와는 따로 센다. 같은 끝을 가리키는 시작이 줄줄이 있으면 같은 내용을 수없이 읽게 된다.</summary>
    long _left = Math.Max(1L << 30, src.Length > long.MaxValue / 8 ? long.MaxValue / 2 : src.Length * 4);
    bool _holes;
    int _n;

    public static HashSet<string> Formats(IEnumerable<FileKind> kinds) => [.. kinds.SelectMany(k => k switch
    {
        FileKind.Photo => new[] { "jpg", "png", "gif", "tif" },
        FileKind.Document => ["pdf", "zip"],
        FileKind.Archive => ["zip"],
        _ => []
    })];

    /// <summary>앞선 정밀 검색에서 꺼내 둔 파일을 치운다.</summary>
    public static void Clear(Workspace ws) => ws.Clean(ws.Full(Folder));

    public async Task<FollowResult> RunAsync(IEnumerable<FileKind> kinds, Action<double, long>? progress, CancellationToken cancel, IReadOnlyList<Extent> unread)
    {
        var formats = Formats(kinds);
        if (formats.Count == 0)
            return new(CarveEnd.Completed, 0, 0, 0, false, false);
        long added = 0, replaced = 0, both = 0;
        bool limited = false;
        FollowResult End(CarveEnd e) => new(e, added, replaced, both, limited, _holes);
        try
        {
            var scan = new StructureScan(Read, src.Length).Run(formats, f => progress?.Invoke(f * 0.8, 0), cancel);
            limited = scan.Limited;
            _holes = scan.Unread.Count > 0;
            var live = ws.Store.LiveExtents();
            var carved = ws.Store.Carved(Engine.PhotoRec);
            var starts = carved.Where(c => c.Start >= 0).GroupBy(c => c.Start).ToDictionary(g => g.Key, g => g.First());
            var runs = carved.SelectMany(c => c.Runs.Select(x => (x.Start, End: x.Start + x.Length, c.Id))).OrderBy(x => x.Start).ToArray();
            (long End, Func<Task<bool>> Sound) outer = (-1, () => Task.FromResult(false));
            for (int i = 0; i < scan.Shapes.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                if ((i & 63) == 0)
                    progress?.Invoke(0.8 + 0.2 * i / scan.Shapes.Count, added);
                var s = scan.Shapes[i];
                if (s.Start < outer.End && await outer.Sound().ConfigureAwait(false))
                    continue; // 온전한 파일 속에 든 것
                if (PhotoRecEngine.Inside(live, s.Start))
                    continue; // 지금 있는 파일은 이름 목록에 이미 있다
                var ends = s.Ends.Where(e => !Touches(unread, s.Start, e) && !Touches(scan.Unread, s.Start, e)).ToList();
                if (ends.Count == 0)
                    continue;
                starts.TryGetValue(s.Start, out var old);
                if (s.Ext == "pdf" && s.Doubt && old is not null && ends.Contains(s.Start + old.Size))
                    ws.Store.AddMarks([(old.Id, Mark.PossibleEarlierRevision)]);
                bool ambiguous = s.RepeatingTail && !s.Doubt && ends.Count == 2 &&
                    !Touches(scan.Unread, ends[1], ends[1] + 192) && !Touches(unread, ends[1], ends[1] + 192) &&
                    !ws.Store.HasPdfLength(s.Start, ends[1] - s.Start, ends[0] - s.Start);
                if (ambiguous && old is { Runs.Count: 1 } && ends.Contains(s.Start + old.Size))
                {
                    ws.Store.AddMarks([(old.Id, Mark.PdfAmbiguousTail)]);
                    ws.Store.ReviewPdfTail(old.Id);
                    // Keep PhotoRec's bytes and validate the other possible end independently.
                    ends.Remove(s.Start + old.Size);
                }
                if (s.Ext == "pdf" && !s.Doubt && !s.RepeatingTail && old is { Runs.Count: 1 } &&
                    ends.Contains(s.Start + old.Size) && !Touches(scan.Unread, ends[^1], ends[^1] + 192) &&
                    !Touches(unread, ends[^1], ends[^1] + 192))
                    ws.Store.ReviewPdfTail(old.Id);
                // With no conflicting evidence keep the original ending.
                if (old is not null && old.Runs.Count == 1 && (s.Ext == "pdf" ? ends.Contains(s.Start + old.Size) : s.Start + old.Size == ends[0]))
                {
                    outer = (s.Start + old.Size, Once(() => Passed(old.Id, cancel)));
                    continue;
                }

                if (old is null && Around(runs, s.Start) is { } around && await Shelters(around, cancel).ConfigureAwait(false))
                    continue;
                long work = ends.Sum(e => e - s.Start) * (ends[0] - s.Start > Checker.InMemory ? 3 : 1);
                if (work > _left)
                {
                    limited = true;
                    continue;
                }

                _left -= work;
                var (end, check, bytes) = Best(s, ends, cancel);
                bool onLive = Covers(live, s.Start, end);
                if (onLive && check is { State: CheckState.FullPassed, Checksum: false })
                    check = CheckResult.Unsure(check.Tool, "끝까지 읽히지만, 일부 자리를 지금 있는 다른 파일이 쓰고 있습니다. 가운데가 다른 내용일 수 있으니 열어서 확인해 주세요.", check.Media);
                if (s.Doubt && check.State == CheckState.FullPassed)
                    check = CheckResult.Unsure(check.Tool, "여기까지는 온전한 문서지만, 뒤에 고쳐 저장한 내용이 더 있었을 수 있습니다. 옛 내용일 수 있으니 열어서 확인해 주세요.", check.Media);
                var shown = Candidate.Of(check.State);
                if (shown == Shown.Suspect)
                    continue;
                long size = end - s.Start;
                Candidate? was = null;
                bool replace = false;
                if (old is not null)
                {
                    was = await Checked(old.Id, cancel).ConfigureAwait(false);
                    if (was is not null)
                    {
                        // PhotoRec은 스스로 깨졌다고 본 파일의 이름을 b로 시작한다.
                        bool doubted = was.Shown == Shown.Suspect || was.Size < size || was.Name.StartsWith('b');
                        if (shown == Shown.Passed && doubted && was.Saved is null)
                            replace = true;
                        else if (was.Shown == Shown.Passed && shown != Shown.Passed)
                            continue;
                    }
                }

                if (Free() is long free && free - size < Reserve)
                    return End(CarveEnd.OutOfSpace);
                var c = Store(s with { RepeatingTail = ambiguous }, end, bytes, check, onLive, cancel);
                if (c.Id == 0)
                    continue; // 두 번째로 읽은 내용이 달랐다
                outer = (end, () => Task.FromResult(shown == Shown.Passed));
                if (was is null)
                    added++;
                else if (!ambiguous && replace && ws.Store.Replace(was.Id, c.Id, Saving))
                    replaced++;
                else
                {
                    string why(long other) => $"{JobStore.Twin} 끝나는 곳이 다른 후보가 하나 더 있습니다({Text.Size(other)}). {(replace ? "이미 저장했거나 저장하는 중이라" : "어느 쪽이 원래 파일인지 가릴 수 없어")} 둘 다 남겼습니다.";
                    ws.Store.AddReason(c.Id, why(was.Size));
                    ws.Store.AddReason(was.Id, why(size));
                    both++;
                    added++;
                }
            }

            if (!src.IsDevice && formats.Contains("png"))
            {
                long budget = Math.Min(_left, 64L << 20);
                foreach (var c in ws.Store.PngStarts())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (budget < c.Size + 65536 || budget < 0) { limited = true; break; }
                    if (Free() is long free && free - c.Size < Reserve) return End(CarveEnd.OutOfSpace);
                    // PhotoRec may already have assembled the exact same pieces. Keep
                    // alternatives of equal length unless their content also matches.
                    string? previous = null;
                    if (starts.TryGetValue(c.Start, out var existing) && existing.Size == c.Size)
                        previous = (await Checked(existing.Id, cancel).ConfigureAwait(false))?.Sha256;
                    if (TrySplitPng(c, live, unread, scan.Unread, ref budget, cancel, previous)) added++;
                }
            }
            progress?.Invoke(1, added);
            return End(CarveEnd.Completed);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return End(CarveEnd.Cancelled);
        }
        catch (IOException e) when ((e.HResult & 0xFFFF) is 112 or 39)
        {
            return End(CarveEnd.OutOfSpace);
        }
        finally
        {
            ws.Store.LinkByStart();
            ws.Store.Log("follow", $"더함 {added} 바꿈 {replaced} 둘 다 {both} 한도 {limited} 못 읽음 {_holes}");
        }
    }

    static Func<Task<bool>> Once(Func<Task<bool>> ask)
    {
        Task<bool>? t = null;
        return () => t ??= ask();
    }

    static bool Touches(IReadOnlyList<Extent> bad, long start, long end) => bad.Count > 0 && bad.Any(x => x.Start < end && start < x.Start + x.Length);

    /// <summary>[start, end)가 자리순으로 놓인 runs 가운데 하나와 겹치는지.</summary>
    static bool Covers(List<Extent> runs, long start, long end)
    {
        int lo = 0, hi = runs.Count;
        while (lo < hi)
        {
            int m = (lo + hi) / 2;
            if (runs[m].Start + runs[m].Length <= start)
                lo = m + 1;
            else
                hi = m;
        }

        return lo < runs.Count && runs[lo].Start < end;
    }

    static long? Around((long Start, long End, long Id)[] runs, long at)
    {
        int lo = 0, hi = runs.Length - 1;
        while (lo <= hi)
        {
            int m = (lo + hi) / 2;
            if (runs[m].Start <= at)
                lo = m + 1;
            else
                hi = m - 1;
        }

        return hi >= 0 && at < runs[hi].End ? runs[hi].Id : null;
    }

    async Task<Candidate?> Checked(long id, CancellationToken cancel)
    {
        var c = ws.Store.Find(id);
        if (c is null || c.State != CheckState.NotChecked || c.Size == 0)
            return c;
        await checker.CheckAsync(c, !Checker.IsVideo(c.Extension), null, cancel).ConfigureAwait(false);
        return ws.Store.Find(id);
    }

    async Task<bool> Passed(long id, CancellationToken cancel) => (await Checked(id, cancel).ConfigureAwait(false))?.Shown == Shown.Passed;

    /// <summary>PhotoRec이 찾은 다른 파일의 한가운데인데, 그 파일이 온전하거나 원래 여러 파일을 담는 문서인지.</summary>
    async Task<bool> Shelters(long id, CancellationToken cancel) => await Checked(id, cancel).ConfigureAwait(false) is { } c && (c.Shown == Shown.Passed || c.Shown == Shown.Unknown && Boxes.Contains(c.Extension));

    /// <summary>끝이 될 수 있는 자리마다 속까지 검사해, 처음 통과한 것을 고른다. 통과한 것이 없으면 틀렸다고 나오지 않은 첫 번째를 고른다.</summary>
    (long End, CheckResult Check, byte[]? Bytes) Best(Shape s, List<long> ends, CancellationToken cancel)
    {
        (long, CheckResult, byte[]?)? spare = null, bad = null;
        foreach (long end in ends)
        {
            long size = end - s.Start;
            byte[]? bytes = null;
            CheckResult r;
            if (size <= Checker.InMemory)
            {
                bytes = GC.AllocateUninitializedArray<byte>((int)size);
                r = Fill(s.Start, bytes) ? Checker.Content("." + s.Ext, bytes, cancel) : CheckResult.Damaged("복구냥", "끝까지 읽을 수 없습니다.");
            }
            else
                try
                {
                    r = ZipCheck.Run(new BufferedStream(new ExtentStream(src, [new Extent(s.Start, size)], size), 1 << 20), "." + s.Ext, cancel);
                }
                catch (IOException e) when (e is not SourceLostException) // 한 파일을 못 읽었다고 나머지까지 그만두지 않는다
                {
                    _holes = true;
                    r = CheckResult.Damaged("복구냥", "끝까지 읽을 수 없습니다.");
                }

            var shown = Candidate.Of(r.State);
            if (shown == Shown.Passed)
                return (end, r, bytes);
            if (shown == Shown.Unknown)
                spare ??= (end, r, bytes);
            else
                bad ??= (end, r, null);
        }

        return spare ?? bad!.Value;
    }

    bool Fill(long at, Span<byte> into)
    {
        for (int done = 0; done < into.Length;)
        {
            int n;
            try
            {
                n = Read(at + done, into[done..]);
            }
            catch (IOException e) when (e is not SourceLostException)
            {
                _holes = true; // 훑을 때는 읽혔는데 지금은 읽히지 않는다. 말없이 넘어가지 않는다
                return false;
            }

            if (n <= 0)
            {
                _holes = true;
                return false;
            }

            done += n;
        }

        return true;
    }

    // Images only. Try one arbitrary gap or a bounded set of complete zero-sector
    // gaps. Require a unique layout and verify all CRCs and compressed rows.
    bool TrySplitPng(Candidate c, List<Extent> live, IReadOnlyList<Extent> bad, IReadOnlyList<Extent> holes,
        ref long budget, CancellationToken ct, string? previous)
    {
        int size = (int)c.Size;
        if (c.Start % 512 != 0 || src.Length - c.Start < size + 512) return false;
        int n = (int)Math.Min(size + 65536, src.Length - c.Start);
        var raw = new byte[n];
        budget -= n;
        if (!Fill(c.Start, raw) || !raw.AsSpan().StartsWith(PngCheck.Magic)) return false;
        ReadOnlySpan<byte> end = [0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130];
        if (raw.AsSpan(size - 12, 12).SequenceEqual(end)) return false;
        bool Unsafe(long a, long b) => Touches(bad, a, b) || Touches(holes, a, b) || Covers(live, a, b);
        (byte[] Data, CheckResult Check, Extent[] Segments)? winner = null;
        var buffer = new byte[size];
        for (int gap = 512; gap + size <= n; gap += 512)
        {
            if (!raw.AsSpan(size + gap - 12, 12).SequenceEqual(end)) continue;
            if (!Unsafe(c.Start, c.Start + size + gap))
            {
                if ((budget -= size + gap) < 0) return false;
                var pieces = NonzeroRuns(raw.AsSpan(0, size + gap), c.Start);
                if (pieces.Count >= 3 && pieces.Sum(p => p.Length) == size)
                {
                    if ((budget -= size) < 0) return false;
                    int into = 0;
                    foreach (var part in pieces)
                    {
                        raw.AsSpan((int)(part.Start - c.Start), (int)part.Length).CopyTo(buffer.AsSpan(into));
                        into += (int)part.Length;
                    }
                    var multi = PngCheck.Run(buffer, ct);
                    if (multi.State == CheckState.FullPassed && multi.Checksum)
                    {
                        if (winner is not null) return false;
                        winner = (buffer.ToArray(), multi, pieces.ToArray());
                    }
                }
            }
            for (int split = 512; split <= size - 12; split += 512)
            {
                ct.ThrowIfCancellationRequested();
                if ((budget -= size) < 0) return false;
                long b = c.Start + split;
                if (Unsafe(c.Start, b) || Unsafe(b + gap, c.Start + size + gap)) continue;
                raw.AsSpan(0, split).CopyTo(buffer);
                raw.AsSpan(split + gap, size - split).CopyTo(buffer.AsSpan(split));
                var check = PngCheck.Run(buffer, ct);
                if (check.State != CheckState.FullPassed || !check.Checksum) continue;
                if (winner is not null) return false;
                winner = (buffer.ToArray(), check, [new(c.Start, split), new(b + gap, size - split)]);
            }
        }
        if (winner is not { } w) return false;
        if (previous is not null && Convert.ToHexStringLower(SHA256.HashData(w.Data)) == previous) return false;
        var reason = $"지운 목록의 크기와 {w.Segments.Length}개 조각의 PNG 확인 값, 압축 해제 결과가 맞습니다. 원래 연결은 추정입니다.";
        Store(new("png", c.Start, []), c.Start + size, w.Data, w.Check with { Reason = reason }, false, ct, w.Segments);
        return true;
    }

    static List<Extent> NonzeroRuns(ReadOnlySpan<byte> data, long origin)
    {
        var runs = new List<Extent>();
        int first = 0;
        for (int offset = 0; offset + 512 <= data.Length; offset += 512)
        {
            if (data.Slice(offset, 512).IndexOfAnyExcept((byte)0) >= 0) continue;
            if (offset > first) runs.Add(new(origin + first, offset - first));
            if (runs.Count >= 8) return [];
            first = offset + 512;
        }
        if (first < data.Length) runs.Add(new(origin + first, data.Length - first));
        return runs;
    }

    /// <summary>작업 폴더에 꺼내 두고 목록에 올린다. 다 쓰기 전에는 목록에 올리지 않는다.</summary>
    Candidate Store(Shape s, long end, byte[]? bytes, CheckResult check, bool onLive, CancellationToken cancel, IReadOnlyList<Extent>? segments = null)
    {
        long size = end - s.Start;
        string name = $"s{s.Start / StructureScan.Sector:D7}.{s.Ext}", rel = $@"{Folder}\{_n / 1000:D4}\{_n++}.{s.Ext}", sha;
        bool keep = false;
        (var f, rel) = ws.Root.CreateUnique(rel); // 앞선 검색이 강제로 꺼졌으면 같은 이름이 남아 있을 수 있다
        string full = ws.Full(rel);
        using (f)
            try
            {
                if (bytes is not null)
                {
                    f.Write(bytes);
                    sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
                }
                else
                {
                    using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var b = new byte[1 << 20];
                    for (long at = 0; at < size;)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int n = (int)Math.Min(b.Length, size - at);
                        if (!Fill(s.Start + at, b.AsSpan(0, n)))
                            return new Candidate();
                        f.Write(b, 0, n);
                        h.AppendData(b, 0, n);
                        at += n;
                    }

                    sha = Convert.ToHexStringLower(h.GetHashAndReset());
                }

                f.Flush();
                if (bytes is null) // 큰 파일은 검사와 꺼내기를 따로 읽었다. 꺼내 둔 바로 그 내용을 다시 본다
                {
                    f.Position = 0;
                    if (Candidate.Of((check = ZipCheck.Run(f, "." + s.Ext, cancel)).State) == Shown.Suspect)
                    {
                        _holes = true; // 같은 자리를 두 번 읽었는데 내용이 달랐다. 읽기가 불안정하다
                        return new Candidate();
                    }
                }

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

        var c = new Candidate { Engine = Engine.Structure, Name = name, Kind = Kinds.Of(name), NameState = NameState.None, Deleted = true, Size = size, Start = s.Start, Stage = rel, Marks = (SafeNames.IsRisky(name) ? Mark.Risky : 0) | (onLive ? Mark.CarvedOnLive : 0) };
        if (check.OpaqueMetadata) c.Marks |= Mark.OpaqueMetadata;
        if (s.RepeatingTail) c.Marks |= Mark.PdfAmbiguousTail;
        ws.Store.Transaction(() =>
        {
            ws.Store.Add([(c, segments ?? [new Extent(s.Start, size)])]);
            ws.Store.SetStage(c.Id, rel, sha);
            ws.Store.SetCheck(c.Id, check.State, check.Reason, check.Tool, check.Raw, check.Checksum);
            if (check.Media is { } m)
                ws.Store.SetMedia(c.Id, m.Taken, m.Camera, m.Width, m.Height, m.Duration, m.Codec);
        });
        return c;
    }
}
