using System.Security.Cryptography;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

public sealed record SaveOptions(bool KeepFolders = true, bool NameByDate = true, bool SuspectFolder = true, bool OnceOnly = false);
public enum SaveEnd
{
    Completed,
    Cancelled,
    OutOfSpace,
    PlaceChanged
}

public sealed record SavedItem(long Id, string Name, string Folder, long Size, Shown State, string? Reason, string? Relative, string? Sha256, bool Renamed, bool Risky, string? Problem, string? SameAs);
public sealed record SaveProgress(int Done, int Total, long Bytes, long TotalBytes, string Current, int Failed);
public sealed record SaveResult(SaveEnd End, string Folder, IReadOnlyList<SavedItem> Items, TimeSpan Took, string? Message)
{
    public int Saved(Shown s) => Items.Count(i => i.Relative is not null && i.State == s);
    public int Failed => Items.Count(i => i.Problem is not null);
    public int Renamed => Items.Count(i => i.Relative is not null && i.Renamed);
    public int Risky => Items.Count(i => i.Relative is not null && i.Risky);
    public int Skipped => Items.Count(i => i.SameAs is not null);
    public long Bytes => Items.Where(i => i.Relative is not null).Sum(i => i.Size);
}

/// <summary>
/// 고른 후보를 저장 폴더에 쓴다. "쓰는 중"인 이름으로 먼저 쓰고, 다시 읽어 해시가 같은 것을 본 뒤에야 진짜 이름을 붙인다.
/// 중간에 멈추거나 전원이 나가도 반쯤 쓴 파일이 온전한 파일처럼 남지 않는다.
/// </summary>
public sealed class Saver(Extractor extractor, Workspace ws)
{
    public const string SuspectFolderName = "_손상 의심", NamelessFolder = "이름 없는 파일", Temporary = ".복구중";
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

    public async Task<SaveResult> SaveAsync(string folder, IReadOnlyList<long> ids, SaveOptions o, IProgress<SaveProgress>? progress, CancellationToken cancel, long reserve = 64L << 20)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var items = new List<SavedItem>();
        var seen = new Dictionary<string, string>();
        SaveEnd end = SaveEnd.Completed;
        string? message = null;
        var all = new List<Candidate>();
        foreach (var part in ids.Chunk(500))
            all.AddRange(ws.Store.Many(part));
        long total = all.Sum(c => c.Size), done = 0;
        int failed = 0;
        using var root = new SafeRoot(ws.Guard, folder);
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

            if (o.OnceOnly && c.Sha256 is not null && c.State != CheckState.NotChecked && seen.TryGetValue(c.Sha256, out var first))
            {
                Fail("", first);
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

            string? temp = null;
            try
            {
                string want = PlanPath(folder, c, o);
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

                    f.Position = 0;
                    sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, cancel).ConfigureAwait(false));
                }

                if (sha != got.Sha256)
                {
                    File.Delete(temp);
                    temp = null;
                    Fail("저장한 뒤 다시 읽었더니 내용이 달랐습니다. 저장 장치에 문제가 있을 수 있습니다.");
                    continue;
                }

                if (o.OnceOnly && seen.TryGetValue(sha, out var twin))
                {
                    File.Delete(temp);
                    temp = null;
                    Fail("", twin);
                    continue;
                }

                // 검사 결과는 검사한 바로 그 내용에만 붙는다. 그 뒤로 달라졌으면 통과라고 하지 않는다.
                var (state, reason) = !got.Complete ? (Shown.Suspect, "적힌 크기보다 적게 읽혔습니다.") : c.Shown == Shown.Passed && c.Sha256 != sha ? (Shown.Unknown, "검사한 뒤에 내용이 달라져 다시 확인해야 합니다.") : (c.Shown, c.Reason);
                string rel = Publish(root, temp, want);
                temp = null;
                string full = Path.Combine(folder, rel);
                if (c.Modified is { } when && when.Year is > 1980 and < 2100)
                    try
                    {
                        File.SetLastWriteTime(full, when);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                    {
                    }

                bool risky = SafeNames.IsRisky(rel);
                if (risky)
                    MarkOfWeb(full);
                seen.TryAdd(sha, rel);
                ws.Store.SetSaved(c.Id, full);
                string planned = c.NameState == NameState.None ? Path.GetFileName(rel) : c.Name;
                items.Add(new SavedItem(c.Id, c.Name, c.Folder, got.Size, state, reason, rel, sha, Path.GetFileName(rel) != planned, risky, null, null));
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
                message = e.Message;
                break;
            }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 112 or 39)
            {
                end = SaveEnd.OutOfSpace;
                message = $"저장할 곳의 공간이 부족해 멈췄습니다. {Text.Count(all.Count - i)}개는 저장하지 않았습니다.";
                break;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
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

        progress?.Report(new SaveProgress(items.Count, all.Count, done, total, "", failed));
        ws.Store.Log("save", $"{end} 저장 {items.Count(x => x.Relative is not null)} 실패 {failed}");
        return new SaveResult(end, folder, items, clock.Elapsed, message);
    }

    static string Publish(SafeRoot root, string temp, string want)
    {
        for (int n = 1; n < 100_000; n++)
        {
            string rel = SafeNames.Numbered(want, n);
            root.Folder(Path.GetDirectoryName(rel) ?? "");
            string full = Path.Combine(root.Path, rel);
            if (File.Exists(full) || Directory.Exists(full))
                continue;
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
    static void MarkOfWeb(string full)
    {
        try
        {
            File.WriteAllText(full + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
        }
    }

    sealed class Tick(Action<long> a) : IProgress<long>
    {
        void IProgress<long>.Report(long v) => a(v);
    }
}
