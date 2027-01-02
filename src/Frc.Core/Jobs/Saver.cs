using System.Security.Cryptography;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

public sealed record SaveOptions(bool KeepFolders = true, bool NameByDate = true, bool SuspectFolder = true, bool OnceOnly = false, bool Resume = false);
public enum SaveEnd
{
    Completed,
    Cancelled,
    OutOfSpace,
    PlaceChanged,
    SourceLost
}

public sealed record SavedItem(long Id, string Name, string Folder, long Size, Shown State, string? Reason, string? Relative, string? Sha256, bool Renamed, bool Risky, string? Problem, string? SameAs, bool Unmarked = false)
{
    public bool PhotoOnly { get; init; }
    public string DisplayLabel => PhotoOnly && State == Shown.Passed ? "사진만 판독" : Candidate.Label(State);
    public bool Complete { get; init; } = true;
    public string? Source { get; init; }
    public long Offset { get; init; } = -1;
}
public sealed record SaveProgress(int Done, int Total, long Bytes, long TotalBytes, string Current, int Failed);
public sealed record SaveResult(SaveEnd End, string Folder, IReadOnlyList<SavedItem> Items, TimeSpan Took, string? Message)
{
    public int Requested { get; init; } = Items.Count;
    public int UnverifiedMoves { get; init; }
    public int Confirmed => Items.Count(i => i.Relative is not null && i.Complete);
    public int Partial => Items.Count(i => i.Relative is not null && !i.Complete);
    public int Remaining => Requested - Items.Count;
    public string Totals => $"요청 {Requested:N0}개 중 사본 확인 {Confirmed:N0}개, 일부만 읽힘·내용 변경 {Partial:N0}개, 실패 {Failed:N0}개, 중복 제외 {Skipped:N0}개, 미처리 {Remaining:N0}개";
    public int PhotosOnly => Items.Count(i => i.Relative is not null && i.State == Shown.Passed && i.PhotoOnly);
    public int Saved(Shown s) => Items.Count(i => i.Relative is not null && i.State == s && !(s == Shown.Passed && i.PhotoOnly));
    public int Failed => Items.Count(i => i.Problem is not null);
    public int Renamed => Items.Count(i => i.Relative is not null && i.Renamed);
    public int Risky => Items.Count(i => i.Relative is not null && i.Risky);
    /// <summary>실행될 수 있는데 "인터넷에서 온 파일" 표시를 붙이지 못한 파일 수.</summary>
    public int Unmarked => Items.Count(i => i.Relative is not null && i.Unmarked);
    /// <summary>화면과 보고서에 똑같이 적는 말. 모두 붙였으면 없다.</summary>
    public string? UnmarkedNote => Unmarked == 0 ? null : $"실행 파일 {Text.Count(Unmarked)}개에는 \"인터넷에서 온 파일\" 표시를 붙이지 못했습니다. FAT32나 exFAT으로 포맷한 디스크에는 이 표시를 적을 자리가 없습니다. 열 때 Windows가 한 번 더 묻지 않으니 먼저 백신으로 검사해 주세요.";
    public int Skipped => Items.Count(i => i.SameAs is not null);
    internal SaveResult WithNote(string s) => Message?.Contains(s) == true ? this : this with { Message = Message is null ? s : Message + " " + s };
    public long Bytes => Items.Where(i => i.Relative is not null).Sum(i => i.Size);
}

/// <summary>
/// 고른 후보를 저장 폴더에 쓴다. "쓰는 중"인 이름으로 먼저 쓰고, 다시 읽어 해시가 같은 것을 본 뒤에야 진짜 이름을 붙인다.
/// 중간에 멈추거나 전원이 나가도 반쯤 쓴 파일이 온전한 파일처럼 남지 않는다.
/// </summary>
public sealed class Saver(Extractor extractor, Workspace ws)
{
    /// <summary>파일은 저장했는데 작업 폴더의 기록에 적지 못했을 때 덧붙이는 말.</summary>
    internal const string NotNoted = "저장한 파일은 그대로 있습니다. 작업 기록에만 적지 못해서, 찾은 파일 목록에 \"저장함\" 표시가 빠질 수 있습니다.";
    public const string SuspectFolderName = "_손상 의심", NamelessFolder = "이름 없는 파일", Temporary = ".복구중";
    /// <summary>표시를 붙이는 손. 붙였으면 참. FAT32와 exFAT처럼 붙일 수 없는 디스크를 시험에서 흉내 낼 때만 바꾼다.</summary>
    internal Func<string, bool> Mark { get; init; } = MarkOfWeb;
    /// <summary>이름을 잃은 파일에 붙이는 제안 이름. 촬영 날짜와 카메라를 알면 쓰고, 모르면 종류와 번호만 쓴다.</summary>
    public static string SuggestedName(Candidate c)
    {
        if (c.NameState != NameState.None)
            return c.Name;
        string ext = Path.GetExtension(c.Name), no = c.Id.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
        return SafeNames.Component(c.Taken is { } t ? $"{t:yyyyMMdd-HHmmss}{(c.Camera is { Length: > 0 } cam ? "_" + cam : "")}_{no}{ext}" : $"{Kinds.Label(c.Kind)}_{no}{ext}");
    }

    public static string PlanPath(string root, Candidate c, SaveOptions o)
    {
        string name = c.NameState == NameState.None && o.NameByDate ? SuggestedName(c) : c.Name;
        string folder = c.NameState == NameState.None ? $"{NamelessFolder}/{Kinds.Label(c.Kind)}" : o.KeepFolders ? c.Folder : "";
        if (o.SuspectFolder && c.Shown == Shown.Suspect)
            folder = SuspectFolderName + "/" + folder;
        return SafeNames.Relative(root, folder, name);
    }

    /// <summary>원래 폴더 이름을 살리다 보면 작업 폴더 안으로 들어갈 수 있다. 그때는 저장 폴더 바로 아래에 둔다.</summary>
    string Place(string folder, Candidate c, SaveOptions o)
    {
        string want = PlanPath(folder, c, o);
        return ws.CheckSave(Path.Combine(folder, want)).Deny == Deny.WorkFolder ? SafeNames.Relative(folder, "", Path.GetFileName(want)) : want;
    }

    public async Task<SaveResult> SaveAsync(string folder, IReadOnlyList<long> ids, SaveOptions o, IProgress<SaveProgress>? progress, CancellationToken cancel, long reserve = 64L << 20)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var items = new List<SavedItem>();
        var seen = new Dictionary<(string, long), string>();
        SaveEnd end = SaveEnd.Completed;
        string? message = null;
        var all = new List<Candidate>();
        foreach (var part in ids.Chunk(500))
            all.AddRange(ws.Store.Many(part));
        long total = all.Sum(c => c.Size), done = 0;
        // 고른 뒤에 정밀 검색이 더 정확한 것으로 바꾼 파일은 목록에 없다. 말없이 빼지 않는다.
        var present = all.Select(c => c.Id).ToHashSet();
        foreach (long id in ids.Where(id => !present.Contains(id)))
            items.Add(new SavedItem(id, "(목록에서 없어진 파일)", "", 0, Shown.Unknown, null, null, null, false, false, "고른 뒤에 정밀 검색이 새로 찾은 것으로 바뀌었습니다. 목록에서 다시 골라 주세요.", null));
        int failed = items.Count, unverified = 0;
        bool lost = false, noted = true;
        // 파일은 이미 제자리에 있다. 작업 기록에 적지 못한 것 때문에 저장하지 못했다고 말하지 않는다.
        void Note(Action write)
        {
            try
            {
                write();
            }
            catch (SqliteException)
            {
                noted = false;
            }
        }

        using var root = new SafeRoot(ws.Guard, folder);
        bool around = ws.IsBelow(folder);
        bool fat = ws.Guard.Check(folder).Place.FileSystem is "FAT32" or "FAT";
        for (int i = 0; i < all.Count; i++)
        {
            var c = all[i];
            string shownName = SuggestedName(c);
            progress?.Report(new SaveProgress(i, all.Count, done, total, shownName, failed));
            long before = done;
            void Fail(string why, string? same = null)
            {
                items.Add(new SavedItem(c.Id, c.Name, c.Folder, c.Size, c.Shown, c.Reason, null, null, false, false, same is null ? why : null, same));
                if (same is null)
                    failed++;
                done = before + c.Size;
            }

            if (cancel.IsCancellationRequested)
            {
                end = SaveEnd.Cancelled;
                message = $"저장을 멈췄습니다. {Text.Count(all.Count - i)}개는 저장하지 않았습니다.";
                break;
            }

            try
            {
                var previous = SaveReceipt.Read(ws.Store, root, c.Id);
                if (previous is not null && (!previous.Committed || o.Resume) && previous.Verify(root, cancel))
                {
                    if (previous.Complete && (c.Sha256 is null || previous.Hash == c.Sha256) && previous.Size == c.Size)
                    {
                        items.Add(previous.Item(c));
                        seen.TryAdd((previous.Hash, previous.Size), previous.Relative);
                        Note(() => Commit(previous));
                        done += c.Size;
                        continue;
                    }
                }
            }
            catch (OperationCanceledException) { end = SaveEnd.Cancelled; break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
            {
                Fail("지난 사본을 확인할 수 없습니다. " + e.Message);
                continue;
            }

            if (fat && c.Size >= uint.MaxValue)
            {
                Fail("이 디스크는 4GB가 넘는 파일을 저장할 수 없습니다.");
                continue;
            }

            if (WriteGuard.FreeSpace(folder) is long free && free < c.Size + reserve)
            {
                end = SaveEnd.OutOfSpace;
                message = $"저장할 곳의 공간이 부족해 멈췄습니다. {Text.Count(all.Count - i)}개는 저장하지 않았습니다.";
                break;
            }

            bool published = false;
            string? temp = null;
            try
            {
                string want = around ? Place(folder, c, o) : PlanPath(folder, c, o);
                Extracted got;
                string sha;
                var (f, tempRel) = root.CreateUnique(SafeNames.Relative(folder, Path.GetDirectoryName(want), "~" + c.Id + Temporary));
                await using (f)
                {
                    temp = f.Name;
                    got = await extractor.CopyAsync(c, f, new Tick(n => progress?.Report(new SaveProgress(i, all.Count, before + n, total, shownName, failed))), cancel).ConfigureAwait(false);
                    await f.FlushAsync(cancel).ConfigureAwait(false);
                    f.Flush(true);
                    if (!got.Complete && got.Size == 0)
                    {
                        f.Dispose();
                        File.Delete(temp);
                        temp = null;
                        Fail("내용이 있던 자리를 알 수 없어 꺼내지 못했습니다.");
                        continue;
                    }

                }

                sha = await Task.Run(() => HashOnDisk(temp, cancel), cancel).ConfigureAwait(false);
                if (sha != got.Sha256)
                {
                    File.Delete(temp);
                    temp = null;
                    Fail("저장한 뒤 다시 읽었더니 내용이 달랐습니다. 저장 장치에 문제가 있을 수 있습니다.");
                    continue;
                }

                if (o.OnceOnly && seen.TryGetValue((sha, got.Size), out var twin))
                {
                    File.Delete(temp);
                    temp = null;
                    Fail("", twin);
                    continue;
                }

                // 검사 결과는 검사한 바로 그 내용에만 붙는다. 그 뒤로 달라졌으면 통과라고 하지 않는다.
                var (state, reason) = !got.Complete ? (Shown.Suspect, "적힌 크기보다 적게 읽혔습니다.") : c.Shown == Shown.Passed && c.Sha256 != sha ? (Shown.Unknown, "검사한 뒤에 내용이 달라져 다시 확인해야 합니다.") : (c.Shown, c.Reason);
                root.Recheck();
                root.RequirePrivateFile(tempRel);
                bool risky = SafeNames.IsRisky(want), unmarked = risky && !Mark(temp); // 표시를 붙이면 수정한 날짜가 오늘로 바뀌므로 날짜보다 먼저 한다
                if (c.Modified is { } when && when.Year is > 1980 and < 2100)
                    try
                    {
                        File.SetLastWriteTime(temp, when);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                    }

                bool complete = got.Complete && got.Size == c.Size && (c.Sha256 is null || c.Sha256 == sha);
                if (!complete && got.Complete)
                {
                    if (state == Shown.Passed) state = Shown.Unknown;
                    reason = "검사한 뒤에 내용이 달라져 다시 확인해야 합니다. " + c.Reason;
                }
                string identity;
                using (var held = File.OpenRead(temp)) identity = SaveReceipt.FileId(held);
                var receipt = new SaveReceipt(c.Id, want, got.Size, sha, identity, state, reason, unmarked, complete);
                string rel = Publish(root, temp, want, name =>
                {
                    ws.Root.Recheck();
                    (receipt with { Relative = name }).Write(ws.Store, root);
                });
                temp = null;
                published = true;
                receipt = receipt with { Relative = rel };
                if (!receipt.Verify(root, CancellationToken.None))
                {
                    Fail("최종 사본의 위치나 내용이 달라졌습니다. 파일을 보존하고 확인 대상으로 남겼습니다.");
                    continue;
                }
                seen.TryAdd((sha, got.Size), rel);
                Note(() => Commit(receipt));
                items.Add(receipt.Item(c));
                done = before + c.Size;
            }
            catch (OperationCanceledException)
            {
                end = SaveEnd.Cancelled;
                message = $"저장을 멈췄습니다. {Text.Count(all.Count - i)}개는 저장하지 않았습니다.";
                break;
            }
            catch (GuardException e)
            {
                end = SaveEnd.PlaceChanged;
                if (published) unverified++;
                message = (published ? "최종 이름을 붙인 사본을 다시 읽지 못해 미처리로 남겼습니다. " : "") + e.Message;
                break;
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 112 or 39)
            {
                end = SaveEnd.OutOfSpace;
                message = $"저장할 곳의 공간이 부족해 멈췄습니다. {Text.Count(all.Count - i)}개는 저장하지 않았습니다.";
                break;
            }
            catch (Exception e) when (e is SourceLostException or SourceBusyException && extractor.SourceLost)
            {
                lost = true; // 작업 폴더에 이미 꺼내 둔 파일은 저장할 수 있으므로 멈추지 않는다
                Fail(SourceReader.LostMessage);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException or System.ComponentModel.Win32Exception)
            {
                Fail("저장하지 못했습니다. " + e.Message.Split('\n')[0]);
            }
            finally
            {
                if (temp is not null)
                    try
                    {
                        File.Delete(temp);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
            }
        }

        void Commit(SaveReceipt receipt) => ws.Store.Transaction(() =>
        {
            if (receipt.Complete) ws.Store.SetSaved(receipt.Id, Path.Combine(root.Path, receipt.Relative));
            (receipt with { Committed = true }).Write(ws.Store, root);
        });

        if (lost && end == SaveEnd.Completed)
        {
            end = SaveEnd.SourceLost;
            message = "저장하는 도중에 원본 장치의 연결이 끊겼습니다. 이미 저장한 파일은 그대로 있습니다. 장치를 다시 꽂고, 찾은 파일 화면 위쪽의 \"다시 연결\"을 누르면 나머지를 저장할 수 있습니다.";
        }

        progress?.Report(new SaveProgress(items.Count, all.Count, done, total, "", failed));
        Note(() => ws.Store.Log("save", $"{end} 저장 {items.Count(x => x.Relative is not null)} 실패 {failed}"));
        var r = new SaveResult(end, folder, items, clock.Elapsed, message) { Requested = ids.Count, UnverifiedMoves = unverified };
        return noted || r.Items.All(i => i.Relative is null) ? r : r.WithNote(NotNoted);
    }

    /// <summary>
    /// 방금 쓴 파일을 장치에서 다시 읽어 해시를 낸다. 그냥 읽으면 Windows가 메모리에 남아 있는 내용을 돌려주므로
    /// 장치에 잘못 적혔어도 알 수 없다. 그래서 메모리를 거치지 않는 읽기(NO_BUFFERING)를 쓴다.
    /// 그렇게 열 수 없는 곳(일부 네트워크 폴더)이면 보통 읽기로 대신한다.
    /// </summary>
    internal static unsafe string HashOnDisk(string f, CancellationToken cancel)
    {
        const int block = 1 << 20;
        Microsoft.Win32.SafeHandles.SafeFileHandle h;
        try
        {
            h = File.OpenHandle(f, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, (FileOptions)0x20000000);
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            h = File.OpenHandle(f, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.SequentialScan);
        }

        void* p = System.Runtime.InteropServices.NativeMemory.AlignedAlloc(block, 4096);
        try
        {
            using (h)
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var b = new Span<byte>(p, block);
                for (long at = 0;;)
                {
                    cancel.ThrowIfCancellationRequested();
                    int n = RandomAccess.Read(h, b, at);
                    sha.AppendData(b[..n]);
                    at += n;
                    if (n < block)
                        return Convert.ToHexStringLower(sha.GetHashAndReset());
                }
            }
        }
        finally
        {
            System.Runtime.InteropServices.NativeMemory.AlignedFree(p);
        }
    }

    static string Publish(SafeRoot root, string temp, string want, Action<string> prepare)
    {
        for (int n = 1; n < 100_000; n++)
        {
            string rel = SafeNames.Numbered(want, n);
            root.Folder(Path.GetDirectoryName(rel) ?? "");
            string full = Path.Combine(root.Path, rel);
            if (File.Exists(full) || Directory.Exists(full))
                continue;
            prepare(rel);
            root.Recheck();
            try
            {
                File.Move(temp, full, false);
                return rel;
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 80 or 183)
            {
            }
        }

        throw new IOException("같은 이름의 파일이 너무 많습니다.");
    }

    /// <summary>실행될 수 있는 파일에는 Windows의 "인터넷에서 받은 파일" 표시를 붙여 열 때 한 번 더 묻게 한다. 내용은 바뀌지 않는다.</summary>
    static bool MarkOfWeb(string full)
    {
        try
        {
            File.WriteAllText(full + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    sealed class Tick(Action<long> a) : IProgress<long>
    {
        void IProgress<long>.Report(long v) => a(v);
    }
}
