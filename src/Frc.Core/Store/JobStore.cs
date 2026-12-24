using System.Globalization;
using HackNyang.Frc.Native;

namespace HackNyang.Frc.Store;

public sealed record Filter
{
    public Shown? Shown { get; init; }
    public FileKind? Kind { get; init; }
    public string? Text { get; init; }
    public bool DeletedOnly { get; init; }
    public bool HideCarved { get; init; }
    public long? MinSize { get; init; }
    public long? MaxSize { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    /// <summary>폴더 나무에서 고른 폴더. 아래 폴더까지 포함한다. 빈 글자는 뿌리 바로 아래가 아니라 전체.</summary>
    public string? Folder { get; init; }
    public bool NamelessOnly { get; init; }
    public string? Ext { get; init; }
    public string? TakenDay { get; init; }
    public string? Camera { get; init; }
    public bool GroupsOnly { get; init; }
    public bool SelectedOnly { get; init; }
    public bool RootOnly { get; init; }
    public bool NoDate { get; init; }
}

public enum Sort
{
    Found,
    Name,
    Shown,
    Size,
    Modified,
    Folder,
    Taken
}

/// <summary>작업 하나의 결과 목록. 작업 폴더 안의 SQLite 파일 하나다. 후보는 절대 합치거나 덮어쓰지 않는다.</summary>
public sealed class JobStore : IDisposable
{
    readonly Sqlite _db;
    public string FilePath { get; }

    JobStore(string path, Sqlite db)
    {
        FilePath = path;
        _db = db;
    }

    /// <summary>읽기만 하는 연결을 하나 더 연다. 큰 질의가 도는 동안에도 화면이 자기 줄을 바로 읽을 수 있다.</summary>
    public JobStore OpenView() => new(FilePath, new Sqlite(FilePath, readOnly: true));
    public JobStore(string path)
    {
        FilePath = path;
        _db = new Sqlite(path);
        // WAL과 SHM, 임시 정렬 파일까지 모두 작업 폴더 안이나 메모리에만 두게 한다.
        foreach (string p in new[]
        {
            "PRAGMA journal_mode=WAL",
            "PRAGMA synchronous=NORMAL",
            "PRAGMA temp_store=MEMORY",
            "PRAGMA foreign_keys=ON",
            "PRAGMA trusted_schema=OFF"
        }

        )
            _db.Query(p, r => 0);
        _db.Transaction(() =>
        {
            foreach (string sql in Schema.Split(";;", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                _db.Run(sql);
        });
        string? v = Get("schema");
        if (v is null)
            Set("schema", "1");
        else if (v != "1")
            throw new IOException("다른 판의 복구냥이 만든 작업입니다. 이 판에서는 열 수 없습니다.");
    }

    const string Schema = """
        CREATE TABLE IF NOT EXISTS job(key TEXT PRIMARY KEY, value TEXT) WITHOUT ROWID;;
        CREATE TABLE IF NOT EXISTS candidate(
          id INTEGER PRIMARY KEY, engine INTEGER NOT NULL, name TEXT NOT NULL, folder TEXT NOT NULL, ext TEXT NOT NULL, kind INTEGER NOT NULL,
          name_state INTEGER NOT NULL, deleted INTEGER NOT NULL, size INTEGER NOT NULL, modified INTEGER, taken INTEGER, camera TEXT,
          width INTEGER NOT NULL DEFAULT 0, height INTEGER NOT NULL DEFAULT 0, duration REAL NOT NULL DEFAULT 0, codec TEXT,
          start INTEGER NOT NULL DEFAULT -1, inode TEXT, fs_offset INTEGER NOT NULL DEFAULT 0, stage TEXT, sha256 TEXT,
          state INTEGER NOT NULL DEFAULT 0, shown INTEGER NOT NULL DEFAULT 2, reason TEXT, tool TEXT, raw TEXT, marks INTEGER NOT NULL DEFAULT 0,
          grp INTEGER NOT NULL DEFAULT 0, selected INTEGER NOT NULL DEFAULT 0, saved TEXT);;
        CREATE TABLE IF NOT EXISTS extent(candidate INTEGER NOT NULL REFERENCES candidate(id) ON DELETE CASCADE, seq INTEGER NOT NULL, start INTEGER NOT NULL, len INTEGER NOT NULL, PRIMARY KEY(candidate, seq)) WITHOUT ROWID;;
        CREATE TABLE IF NOT EXISTS relation(a INTEGER NOT NULL, b INTEGER NOT NULL, kind INTEGER NOT NULL, PRIMARY KEY(a, b, kind)) WITHOUT ROWID;;
        CREATE TABLE IF NOT EXISTS event(at INTEGER NOT NULL, kind TEXT NOT NULL, text TEXT NOT NULL);;
        CREATE TABLE IF NOT EXISTS live(start INTEGER PRIMARY KEY, len INTEGER NOT NULL);;
        CREATE INDEX IF NOT EXISTS i_start ON candidate(start) WHERE start >= 0;;
        CREATE INDEX IF NOT EXISTS i_sha ON candidate(sha256) WHERE sha256 IS NOT NULL;;
        CREATE INDEX IF NOT EXISTS i_folder ON candidate(folder);;
        CREATE INDEX IF NOT EXISTS i_grp ON candidate(grp) WHERE grp > 0;;
        CREATE INDEX IF NOT EXISTS i_state ON candidate(state)
        """;
    // ── 작업 정보 ──
    public string? Get(string key) => _db.Scalar<string>("SELECT value FROM job WHERE key=?", key);
    public void Set(string key, string? value) => _db.Run("INSERT INTO job(key,value) VALUES(?,?) ON CONFLICT(key) DO UPDATE SET value=excluded.value", key, value);
    public void Log(string kind, string text) => _db.Run("INSERT INTO event(at,kind,text) VALUES(?,?,?)", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), kind, text);
    public List<(DateTime At, string Kind, string Text)> Events() => _db.Query("SELECT at,kind,text FROM event ORDER BY rowid", r => (DateTimeOffset.FromUnixTimeSeconds(r.Int(0)).LocalDateTime, r.Text(1)!, r.Text(2)!));
    // ── 넣기 ──
    static long? Unix(DateTime? t) => t is null ? null : new DateTimeOffset(t.Value.ToUniversalTime()).ToUnixTimeSeconds();
    static DateTime? Time(Sqlite.Reader r, int c) => r.IsNull(c) || r.Int(c) is <= 0 or > 253402300799 ? null : DateTimeOffset.FromUnixTimeSeconds(r.Int(c)).LocalDateTime;
    public void Add(IEnumerable<(Candidate C, IReadOnlyList<Extent> Extents)> items) => _db.Transaction(() =>
    {
        foreach (var (c, ex) in items)
        {
            c.Id = _db.Insert("INSERT INTO candidate(engine,name,folder,ext,kind,name_state,deleted,size,modified,start,inode,fs_offset,stage,state,shown,reason,marks) VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", c.Engine, c.Name, c.Folder, c.Extension, c.Kind, c.NameState, c.Deleted, c.Size, Unix(c.Modified), c.Start, c.Inode, c.FsOffset, c.Stage, c.State, c.Shown, c.Reason, c.Marks);
            for (int i = 0; i < ex.Count; i++)
                _db.Run("INSERT INTO extent(candidate,seq,start,len) VALUES(?,?,?,?)", c.Id, i, ex[i].Start, ex[i].Length);
        }
    });
    public List<Extent> Extents(long id) => _db.Query("SELECT start,len FROM extent WHERE candidate=? ORDER BY seq", r => new Extent(r.Int(0), r.Int(1)), id);
    public void SetStage(long id, string? stage, string? sha) => _db.Run("UPDATE candidate SET stage=?, sha256=COALESCE(?,sha256) WHERE id=?", stage, sha, id);
    public void SetSaved(long id, string? where) => _db.Run("UPDATE candidate SET saved=? WHERE id=?", where, id);
    public void AddMarks(long id, Mark m) => _db.Run("UPDATE candidate SET marks=marks|? WHERE id=?", m, id);
    public void SetCheck(long id, CheckState s, string reason, string tool, string? raw, bool checksum) => _db.Run("UPDATE candidate SET state=?, shown=?, reason=?, tool=?, raw=?, marks=CASE WHEN ? THEN marks|128 ELSE marks&~128 END WHERE id=?", s, Candidate.Of(s), reason, tool, raw, checksum, id);
    public void SetMedia(long id, DateTime? taken, string? camera, int w, int h, double duration, string? codec) => _db.Run("UPDATE candidate SET taken=?, camera=?, width=?, height=?, duration=?, codec=? WHERE id=?", Unix(taken), camera, w, h, duration, codec, id);
    // ── 관련 후보 연결. 합치지 않고 이어 두기만 한다 ──
    public void LinkByStart() => _db.Transaction(() =>
    {
        _db.Run("DELETE FROM relation WHERE kind IN (0,1,2)");
        _db.Run("""
            INSERT OR IGNORE INTO relation(a,b,kind)
            SELECT a.id, b.id, CASE WHEN a.size=b.size THEN 1 ELSE 0 END FROM candidate a JOIN candidate b ON a.start=b.start AND a.id<b.id
            WHERE a.start>=0 AND b.start>=0 AND a.size>0 AND b.size>0 AND (a.deleted=1 OR b.deleted=1)
            """);
        _db.Run("UPDATE candidate SET grp=0 WHERE grp<>0");
        _db.Run("UPDATE candidate SET grp=(SELECT MIN(c.id) FROM candidate c WHERE c.start=candidate.start) WHERE start>=0 AND id IN (SELECT a FROM relation WHERE kind<3 UNION SELECT b FROM relation WHERE kind<3)");
    });
    public List<Candidate> Related(Candidate c) => c.Group == 0 ? [] : _db.Query(Columns + " WHERE grp=? AND id<>? ORDER BY id LIMIT 20", Read, c.Group, c.Id);
    // ── 읽기 ──
    const string Columns = """
        SELECT id,engine,name,folder,kind,name_state,deleted,size,modified,taken,camera,width,height,duration,codec,start,inode,fs_offset,stage,sha256,state,reason,tool,raw,marks,grp,selected,saved,
          CASE WHEN grp>0 THEN (SELECT COUNT(*) FROM candidate g WHERE g.grp=candidate.grp) ELSE 0 END,
          CASE WHEN sha256 IS NOT NULL THEN (SELECT COUNT(*) FROM candidate s WHERE s.sha256=candidate.sha256) ELSE 0 END
        FROM candidate
        """;
    static Candidate Read(Sqlite.Reader r) => new()
    {
        Id = r.Int(0),
        Engine = (Engine)r.Int(1),
        Name = r.Text(2)!,
        Folder = r.Text(3)!,
        Kind = (FileKind)r.Int(4),
        NameState = (NameState)r.Int(5),
        Deleted = r.Int(6) != 0,
        Size = r.Int(7),
        Modified = Time(r, 8),
        Taken = Time(r, 9),
        Camera = r.Text(10),
        Width = (int)r.Int(11),
        Height = (int)r.Int(12),
        Duration = r.Real(13),
        Codec = r.Text(14),
        Start = r.Int(15),
        Inode = r.Text(16),
        FsOffset = r.Int(17),
        Stage = r.Text(18),
        Sha256 = r.Text(19),
        State = (CheckState)r.Int(20),
        Reason = r.Text(21),
        Tool = r.Text(22),
        RawMessage = r.Text(23),
        Marks = (Mark)r.Int(24),
        Group = r.Int(25),
        Selected = r.Int(26) != 0,
        Saved = r.Text(27),
        GroupSize = (int)r.Int(28),
        SameContent = (int)r.Int(29),
    };
    public Candidate? Find(long id) => _db.Query(Columns + " WHERE id=?", Read, id).FirstOrDefault();
    public List<Candidate> Many(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0)
            return [];
        var map = _db.Query(Columns + $" WHERE id IN ({string.Join(',', ids.Select(i => i.ToString(CultureInfo.InvariantCulture)))})", Read).ToDictionary(c => c.Id);
        return [.. ids.Where(map.ContainsKey).Select(i => map[i])];
    }

    static (string Sql, List<object?> Args) Where(Filter f)
    {
        var w = new List<string>();
        var a = new List<object?>();
        void And(string s, params object?[] v)
        {
            w.Add(s);
            a.AddRange(v);
        }

        if (f.Shown is { } s)
            And("shown=?", s);
        if (f.Kind is { } k)
            And("kind=?", k);
        if (!string.IsNullOrWhiteSpace(f.Text))
            And(@"(name LIKE ? ESCAPE '\' OR folder LIKE ? ESCAPE '\')", Like(f.Text), Like(f.Text));
        if (f.DeletedOnly)
            And("deleted=1");
        if (f.HideCarved)
            And("engine<>2");
        if (f.MinSize is { } mn)
            And("size>=?", mn);
        if (f.MaxSize is { } mx)
            And("size<?", mx);
        if (f.From is { } fr)
            And("COALESCE(taken,modified)>=?", Unix(fr));
        if (f.To is { } to)
            And("COALESCE(taken,modified)<?", Unix(to));
        if (f.NamelessOnly)
            And("name_state=2");
        else if (!string.IsNullOrEmpty(f.Folder))
            And("name_state<>2 AND (folder=? OR substr(folder,1,?)=?)", f.Folder, (long)new StringInfoLength(f.Folder).Points + 1, f.Folder + "/");
        if (f.Ext is not null)
            And("ext=?", f.Ext);
        if (f.TakenDay is not null)
        {
            if (f.TakenDay == "")
                And("taken IS NULL");
            else
                And("strftime('%Y-%m-%d',taken,'unixepoch','localtime')=?", f.TakenDay);
        }

        if (f.Camera is not null)
            And("COALESCE(camera,'')=?", f.Camera);
        if (f.GroupsOnly)
            And("grp>0");
        if (f.SelectedOnly)
            And("selected=1");
        if (f.RootOnly)
            And("name_state<>2 AND folder=''");
        if (f.NoDate)
            And("COALESCE(taken,modified) IS NULL");
        return (w.Count == 0 ? "" : " WHERE " + string.Join(" AND ", w), a);
    }

    /// <summary>SQLite의 substr은 UTF-16 단위가 아니라 글자(코드 포인트) 단위로 센다.</summary>
    readonly struct StringInfoLength(string s)
    {
        public int Points => s.EnumerateRunes().Count();
    }

    static string Like(string s) => "%" + s.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
    /// <summary>
    /// 거르고 줄 세운 결과의 번호만 돌려준다. 100만 개여도 번호 배열은 8MB라서
    /// 화면은 이 배열로 줄 수를 알고, 보이는 줄만 <see cref = "Many"/>로 읽는다.
    /// </summary>
    public long[] Ids(Filter f, Sort sort = Sort.Found, bool descending = false)
    {
        var (where, args) = Where(f);
        string col = sort switch
        {
            Sort.Name => "name COLLATE NOCASE",
            Sort.Shown => "shown",
            Sort.Size => "size",
            Sort.Modified => "modified",
            Sort.Folder => "folder COLLATE NOCASE",
            Sort.Taken => "taken",
            _ => "id"
        };
        string d = descending ? " DESC" : "";
        return [.. _db.Query($"SELECT id FROM candidate{where} ORDER BY {col}{d}{(sort == Sort.Found ? "" : ", id")}", r => r.Int(0), [.. args])];
    }

    public (long Count, long Bytes, long Suspect, long Unknown, long Groups) Selection() => _db.Query("SELECT COUNT(*),COALESCE(SUM(size),0),COALESCE(SUM(shown=1),0),COALESCE(SUM(shown=2),0),COUNT(DISTINCT CASE WHEN grp>0 THEN grp END) FROM candidate WHERE selected=1", r => (r.Int(0), r.Int(1), r.Int(2), r.Int(3), r.Int(4)))[0];
    public void Select(Filter f, bool on, bool includeSuspect)
    {
        var (where, args) = Where(f);
        string extra = on && !includeSuspect ? (where.Length == 0 ? " WHERE shown<>1" : " AND shown<>1") : "";
        _db.Run($"UPDATE candidate SET selected={(on ? 1 : 0)}{where}{extra}", [.. args]);
    }

    public void Select(IReadOnlyList<long> ids, bool on) => _db.Transaction(() =>
    {
        foreach (long id in ids)
            _db.Run("UPDATE candidate SET selected=? WHERE id=?", on, id);
    });
    public long[] SelectedIds() => [.. _db.Query("SELECT id FROM candidate WHERE selected=1 ORDER BY id", r => r.Int(0))];
    public (long Passed, long Suspect, long Unknown) Counts(bool deletedOnly = false) => _db.Query($"SELECT COALESCE(SUM(shown=0),0),COALESCE(SUM(shown=1),0),COALESCE(SUM(shown=2),0) FROM candidate{(deletedOnly ? " WHERE deleted=1" : "")}", r => (r.Int(0), r.Int(1), r.Int(2)))[0];
    public Dictionary<FileKind, long> KindCounts(Filter f)
    {
        var (w, a) = Where(f);
        return _db.Query($"SELECT kind,COUNT(*) FROM candidate{w} GROUP BY kind", r => ((FileKind)r.Int(0), r.Int(1)), [.. a]).ToDictionary(x => x.Item1, x => x.Item2);
    }

    public List<(string Ext, FileKind Kind, long Count)> ExtCounts(Filter f)
    {
        var (w, a) = Where(f);
        return _db.Query($"SELECT ext,kind,COUNT(*) FROM candidate{w} GROUP BY kind,ext ORDER BY kind,COUNT(*) DESC", r => (r.Text(0)!, (FileKind)r.Int(1), r.Int(2)), [.. a]);
    }

    public List<(string Folder, long Count)> FolderCounts(Filter f)
    {
        var (w, a) = Where(f);
        return _db.Query($"SELECT folder,COUNT(*) FROM candidate{w}{(w.Length == 0 ? " WHERE" : " AND")} name_state<>2 GROUP BY folder ORDER BY folder", r => (r.Text(0)!, r.Int(1)), [.. a]);
    }

    public long NamelessCount(Filter f)
    {
        var (w, a) = Where(f);
        return _db.Scalar<long>($"SELECT COUNT(*) FROM candidate{w}{(w.Length == 0 ? " WHERE" : " AND")} name_state=2", [.. a]);
    }

    public List<(string Day, string Camera, long Count)> TakenCounts(Filter f)
    {
        var (w, a) = Where(f);
        return _db.Query($"SELECT COALESCE(strftime('%Y-%m-%d',taken,'unixepoch','localtime'),''),COALESCE(camera,''),COUNT(*) FROM candidate{w} GROUP BY 1,2 ORDER BY 1 DESC,2", r => (r.Text(0)!, r.Text(1)!, r.Int(2)), [.. a]);
    }

    public long CountOf(Filter f)
    {
        var (w, a) = Where(f);
        return _db.Scalar<long>($"SELECT COUNT(*) FROM candidate{w}", [.. a]);
    }

    public long Count(Engine? e = null) => e is null ? _db.Scalar<long>("SELECT COUNT(*) FROM candidate") : _db.Scalar<long>("SELECT COUNT(*) FROM candidate WHERE engine=?", e);
    public long AllZero() => _db.Scalar<long>("SELECT COUNT(*) FROM candidate WHERE marks&32");
    /// <summary>아직 검사하지 않은 후보 번호. 작은 것부터 검사해 화면이 빨리 채워지게 한다.</summary>
    public long[] Unchecked(Engine? e, long maxSize, IReadOnlyCollection<string> exts) => [.. _db.Query($"SELECT id FROM candidate WHERE state=0 AND deleted=1 AND size>0 AND size<=? AND ext IN ({string.Join(',', exts.Select(_ => "?"))}){(e is null ? "" : " AND engine=" + (int)e)} ORDER BY size,id", r => r.Int(0), [maxSize, .. exts])];
    /// <summary>같은 자리를 차지하는 후보를 찾는 데 쓰는 위치 목록. 시작 위치 순서다.</summary>
    public List<(long Id, long Start, long Len)> DeletedExtents(Engine e) => _db.Query("SELECT x.candidate,x.start,x.len FROM extent x JOIN candidate c ON c.id=x.candidate WHERE c.engine=? AND c.deleted=1 AND x.len>0 ORDER BY x.start,x.len DESC", r => (r.Int(0), r.Int(1), r.Int(2)), e);
    public void FailOverwritten() => _db.Run("UPDATE candidate SET state=5, shown=1, reason=? WHERE deleted=1 AND state=0 AND marks&1", "지워진 자리의 일부 또는 전부를 지금 다른 파일이 쓰고 있습니다. 적어도 그 부분은 원래 내용이 아닙니다.");
    /// <summary>지금 있는 파일과 파일시스템이 차지한 자리. 겹치거나 붙은 자리는 하나로 합쳐 순서대로 둔다.</summary>
    public List<Extent> LiveExtents() => _db.Query("SELECT start,len FROM live ORDER BY start", r => new Extent(r.Int(0), r.Int(1)));
    public void AddLive(List<Extent> live) => _db.Transaction(() =>
    {
        live.Sort((a, b) => a.Start.CompareTo(b.Start));
        var runs = new List<Extent>();
        foreach (var x in live)
            if (runs.Count > 0 && x.Start <= runs[^1].Start + runs[^1].Length)
                runs[^1] = runs[^1] with
                {
                    Length = Math.Max(runs[^1].Length, x.Start + x.Length - runs[^1].Start)
                };
            else
                runs.Add(x);
        foreach (var x in runs)
            _db.Run("INSERT OR REPLACE INTO live(start,len) VALUES(?,?)", x.Start, x.Length);
    });
    public List<Candidate> DeletedOf(Engine e, long fsOffset) => _db.Query(Columns + " WHERE engine=? AND fs_offset=? AND deleted=1 AND start>=0 ORDER BY id", Read, e, fsOffset);
    public void AddMarks(IEnumerable<(long Id, Mark M)> items) => _db.Transaction(() =>
    {
        foreach (var (id, m) in items)
            AddMarks(id, m);
    });
    public void Remove(Engine e) => _db.Transaction(() =>
    {
        _db.Run("DELETE FROM candidate WHERE engine=?", e);
        _db.Run("DELETE FROM relation WHERE a NOT IN (SELECT id FROM candidate) OR b NOT IN (SELECT id FROM candidate)");
    });
    public void Checkpoint() => _db.Query("PRAGMA wal_checkpoint(TRUNCATE)", r => 0);
    public void Transaction(Action a) => _db.Transaction(a);
    public void Dispose() => _db.Dispose();
}
