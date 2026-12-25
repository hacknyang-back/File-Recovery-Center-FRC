using HackNyang.Frc.Jobs;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Engines;

public sealed record Partition(long Offset, long Length, int FsType, int BlockSize)
{
    // TSK 4.15.0의 TSK_FS_TYPE_ENUM 값
    public bool IsNtfs => FsType == 0x01;
    public bool IsFat => FsType is 0x02 or 0x04 or 0x08 or 0x0E;
    public bool IsExFat => FsType == 0x0A;
    public string Name => FsType switch
    {
        0x01 => "NTFS",
        0x02 => "FAT12",
        0x04 => "FAT16",
        0x08 => "FAT32",
        0x0A => "exFAT",
        0x0E => "FAT",
        0x10 or 0x20 => "UFS",
        0x80 => "ext2",
        0x100 => "ext3",
        0x2000 => "ext4",
        0x800 => "ISO9660",
        0x1000 => "HFS+",
        _ => "알 수 없음"
    };
}

/// <summary>
/// The Sleuth Kit으로 지운 파일의 이름과 자리를 읽는다.
/// tsk_loaddb가 만든 SQLite 파일은 믿을 수 없는 디스크를 읽은 결과이므로 읽기 전용으로 열고 값만 꺼낸다.
/// </summary>
public sealed class TskEngine(EngineCatalog engines)
{
    /// <returns>Partitions가 null이면 엔진이 이미지를 읽어 보지도 못한 것이다. 빈 목록이면 읽어 봤지만 아는 파일시스템이 없었다.</returns>
    public async Task<(EngineResult Result, List<Partition>? Partitions, long Found)> ListAsync(SourceReader src, Workspace ws, IProgress<long>? progress, CancellationToken cancel, Action<long>? onRead = null)
    {
        string dir = ws.EngineDir("tsk"), db = Path.Combine(dir, "tsk.db");
        var spec = new EngineSpec(engines.TskLoadDb, ["-i", "raw", "-d", db, src.Path], dir)
        {
            TimeLimit = TimeSpan.FromHours(6),
            StallLimit = TimeSpan.FromMinutes(10),
            MemoryLimit = 4L << 30,
            OnRead = onRead
        };
        var (r, text) = await EngineProcess.CaptureAsync(spec, cancel, 1 << 20).ConfigureAwait(false);
        onRead?.Invoke(r.ReadBytes);
        ws.Store.Log("tsk", $"tsk_loaddb {r.End} 코드 {r.ExitCode} {r.Took.TotalSeconds:0.0}초 {text.Trim()} {r.StdErr}".Trim());
        List<Partition>? parts = null;
        long found = 0;
        // 파일시스템을 못 찾으면 코드가 0이 아니어도 DB는 남는다. 있는 만큼 읽는다.
        try
        {
            if (File.Exists(db) && r.End is EngineEnd.Completed or EngineEnd.Failed)
                (parts, found) = Import(db, src, ws.Store, progress, cancel);
        }
        finally
        {
            ws.Clean(dir);
        }

        return (r, parts, found);
    }

    internal static (List<Partition>?, long) Import(string dbPath, SourceReader src, JobStore store, IProgress<long>? progress, CancellationToken cancel)
    {
        using var db = new Sqlite(dbPath, readOnly: true);
        db.Query("PRAGMA trusted_schema=OFF", _ => 0);
        db.Query("PRAGMA cell_size_check=ON", _ => 0);
        foreach (string t in new[]
        {
            "tsk_files",
            "tsk_image_info",
            "tsk_fs_info",
            "tsk_file_layout"
        }

        )
            if (db.Scalar<string>("SELECT type FROM sqlite_master WHERE name=?", t) != "table")
                return (null, 0);
        if (db.Scalar<long>("SELECT COUNT(*) FROM tsk_image_info") == 0)
            return (null, 0); // 이미지를 열지 못했다
        var parts = db.Query("SELECT obj_id,img_offset,block_size,block_count,fs_type FROM tsk_fs_info ORDER BY img_offset", r => (Id: r.Int(0), P: new Partition(r.Int(1), Math.Max(0, r.Int(2)) * Math.Max(0, r.Int(3)), (int)r.Int(4), (int)r.Int(2))));
        long found = 0;
        foreach (var (fsId, p) in parts)
        {
            cancel.ThrowIfCancellationRequested();
            // 바이트 위치는 같은 파일의 "-slack" 줄에 붙어 있을 때가 많다. (메타 주소, 속성)이 같은 줄을 함께 모은다.
            var layouts = new Dictionary<(long, long, long), List<Extent>>();
            db.Query("SELECT f.meta_addr,f.attr_type,f.attr_id,l.byte_start,l.byte_len FROM tsk_file_layout l JOIN tsk_files f ON f.obj_id=l.obj_id WHERE f.fs_obj_id=? ORDER BY f.obj_id,l.sequence", r =>
            {
                var key = (r.Int(0), r.Int(1), r.Int(2));
                if (!layouts.TryGetValue(key, out var l))
                    layouts[key] = l = [];
                l.Add(new Extent(p.Offset + r.Int(3), r.Int(4))); // 실제로 재 보니 byte_start는 이미지가 아니라 파일시스템 시작부터 센 값이다
                return 0;
            }, fsId);
            var batch = new List<(Candidate, IReadOnlyList<Extent>)>();
            var live = new List<Extent>();
            void Flush()
            {
                store.Add(batch);
                found += batch.Count(b => b.Item1.Deleted);
                batch.Clear();
                progress?.Report(found);
                cancel.ThrowIfCancellationRequested();
            }

            var seen = new HashSet<(long, long, long, string, string)>();
            foreach (var row in db.Query("SELECT name,parent_path,meta_addr,attr_type,attr_id,dir_type,meta_type,dir_flags,meta_flags,size,mtime,crtime FROM tsk_files WHERE fs_obj_id=? AND type=0", r => (Name: r.Text(0) ?? "", Parent: r.Text(1) ?? "", Meta: r.Int(2), Attr: r.Int(3), AttrId: r.Int(4), DirType: (int)r.Int(5), MetaType: (int)r.Int(6), DirFlags: (int)r.Int(7), MetaFlags: (int)r.Int(8), Size: r.Int(9), Mtime: r.Int(10), Crtime: r.Int(11)), fsId))
            {
                var extents = layouts.GetValueOrDefault((row.Meta, row.Attr, row.AttrId)) ?? [];
                bool nameLive = (row.DirFlags & 1) != 0, metaLive = (row.MetaFlags & 1) != 0;
                if (nameLive && metaLive)
                    live.AddRange(extents);
                if (row.Name is "." or ".." || row.DirType is 10 or 11 || row.MetaType is 2 or 10 or 11)
                    continue; // 폴더와 가상 항목
                if (row.DirType != 5 && row.MetaType != 1)
                    continue;
                if (p.IsNtfs && (row.Meta < 24 || row.Attr is not (0 or 128) || row.Parent.StartsWith("/$Extend", StringComparison.Ordinal)))
                    continue; // NTFS 내부 파일
                if (row.Name.Contains(':') && p.IsNtfs)
                    continue; // 대체 데이터 스트림은 이 판에서 다루지 않는다
                bool made = row.Name.StartsWith("OrphanFile-", StringComparison.Ordinal) && row.Parent.StartsWith("/$OrphanFiles", StringComparison.Ordinal); // TSK가 이름 없는 기록에 붙인 이름
                if (made && extents.Count == 0 && (row.Size == 0 || !p.IsNtfs))
                    continue;
                if (row.Parent == "/" && row.Name is "$MBR" or "$FAT1" or "$FAT2" or "$ALLOC_BITMAP" or "$UPCASE_TABLE")
                    continue; // FAT와 exFAT 내부 자리
                if (row.Name.EndsWith("(Volume Label Entry)", StringComparison.Ordinal))
                    continue;
                if (!seen.Add((row.Meta, row.Attr, row.AttrId, row.Parent, row.Name)))
                    continue;
                bool deleted = !nameLive || !metaLive;
                var (folder, lost) = CleanFolder(row.Parent);
                long size = Math.Clamp(row.Size, 0, long.MaxValue / 4);
                var valid = Validate(extents, src.Length);
                var c = new Candidate
                {
                    Engine = Engine.Tsk,
                    Name = row.Name,
                    Folder = folder,
                    Kind = Kinds.Of(row.Name),
                    Deleted = deleted,
                    Size = size,
                    NameState = made ? NameState.None : deleted && !p.IsNtfs ? NameState.Guessed : NameState.Confirmed,
                    Modified = row.Mtime is > 0 and < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(row.Mtime).LocalDateTime : null,
                    Start = valid.Count > 0 ? valid[0].Start : -1,
                    FsOffset = p.Offset,
                    Inode = !p.IsNtfs ? $"{row.Meta}" : $"{row.Meta}-{row.Attr}-{row.AttrId}",
                };
                if (SafeNames.IsRisky(row.Name))
                    c.Marks |= Mark.Risky;
                if (deleted && nameLive != metaLive && metaLive)
                {
                    // 이름은 지워졌는데 그 기록 자리는 살아 있다. 지금 들어 있는 것은 다른 파일의 내용이다.
                    c.Marks |= Mark.NameReused;
                    c.State = CheckState.CannotOpen;
                    c.Reason = "이 이름이 쓰던 기록 자리를 다른 파일이 다시 쓰고 있습니다. 지워진 내용은 이 이름으로 되찾을 수 없습니다.";
                    valid = [];
                    c.Start = -1;
                }
                else if (deleted && !p.IsNtfs && size > 0 && valid.Count == 0)
                {
                    c.Marks |= Mark.StartReused;
                    c.State = CheckState.CannotOpen;
                    c.Reason = "이 파일이 시작하던 자리를 다른 파일이 다시 쓰고 있습니다. 내용을 되찾을 수 없습니다.";
                }
                else if (deleted && !p.IsNtfs && valid.Count > 1)
                    c.Marks |= Mark.Skipped;
                if (lost)
                    c.Folder = c.Folder.Length == 0 ? "(원래 폴더를 찾지 못함)" : "(원래 폴더를 찾지 못함)/" + c.Folder;
                batch.Add((c, valid));
                if (batch.Count >= 5000)
                    Flush();
            }

            Flush();
            store.AddLive(live);
        }

        return ([.. parts.Select(x => x.P)], found);
    }

    static (string, bool) CleanFolder(string parent)
    {
        string f = parent.Trim('/');
        const string orphan = "$OrphanFiles";
        if (f == orphan)
            return ("", true);
        return f.StartsWith(orphan + "/", StringComparison.Ordinal) ? (f[(orphan.Length + 1)..], true) : (f, false);
    }

    /// <summary>이미지 밖을 가리키거나 길이가 이상한 조각이 하나라도 있으면 위치 정보를 통째로 버린다.</summary>
    internal static List<Extent> Validate(List<Extent> e, long imageLength)
    {
        foreach (var x in e)
            if (x.Start < 0 || x.Length <= 0 || x.Start > imageLength - x.Length)
                return [];
        var merged = new List<Extent>();
        foreach (var x in e)
            if (merged.Count > 0 && merged[^1].Start + merged[^1].Length == x.Start)
                merged[^1] = merged[^1] with
                {
                    Length = merged[^1].Length + x.Length
                };
            else
                merged.Add(x);
        return merged;
    }

    /// <summary>
    /// 지운 파일의 자리가 지금 살아 있는 파일의 자리와 겹치면, 적어도 그만큼은 덮어써졌다.
    /// 형식을 몰라 검사할 수 없는 파일도 이 사실만으로 손상 의심이 된다.
    /// </summary>
    /// <param name = "unread">장치에서 읽지 못해 0으로 채운 자리. 여기에 걸친 파일은 그만큼 원래 내용이 아니다.</param>
    public static void MarkOverlaps(JobStore store, Engine engine, IReadOnlyList<Extent>? unread = null)
    {
        var runs = store.LiveExtents();
        var marks = new List<(long, Mark)>();
        var dead = store.DeletedExtents(engine);
        foreach (var (id, start, len) in dead)
        {
            if (Touches(runs, start, len))
                marks.Add((id, Mark.OverlapsLive));
            if (unread is not null && Touches(unread, start, len))
                marks.Add((id, Mark.Unread));
        }

        // 지운 파일끼리 같은 자리를 쓰면 많아야 하나만 맞다. 표시만 하고 어느 쪽인지 고르지 않는다.
        long end = -1, owner = 0;
        foreach (var (id, start, len) in dead)
        {
            if (start < end && owner != id)
            {
                marks.Add((id, Mark.OverlapsDeleted));
                marks.Add((owner, Mark.OverlapsDeleted));
            }

            if (start + len > end)
            {
                end = start + len;
                owner = id;
            }
        }

        store.AddMarks(marks.Distinct());
    }

    /// <summary>시작 순서로 놓인, 서로 겹치지 않는 자리들 가운데 하나라도 [start, start+len)에 걸치는지.</summary>
    internal static bool Touches(IReadOnlyList<Extent> runs, long start, long len)
    {
        int lo = 0, hi = runs.Count - 1, at = -1;
        while (lo <= hi)
        {
            int m = (lo + hi) / 2;
            if (runs[m].Start < start + len)
            {
                at = m;
                lo = m + 1;
            }
            else
                hi = m - 1;
        }

        return at >= 0 && runs[at].Start + runs[at].Length > start;
    }
}
