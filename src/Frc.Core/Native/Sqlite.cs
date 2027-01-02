using System.Runtime.InteropServices;
using System.Text;

namespace HackNyang.Frc.Native;

public sealed class SqliteException(int code, string message) : Exception($"SQLite {code}: {message}")
{
    public int Code { get; } = code;
}

/// <summary>
/// Windows에 들어 있는 SQLite(winsqlite3.dll)를 쓰는 작은 연결 계층.
/// 외부 꾸러미를 더하지 않으려고 필요한 함수만 직접 부른다. 값은 언제나 묶기(bind)로 넣는다.
/// </summary>
public sealed class Sqlite : IDisposable
{
    const string Dll = "winsqlite3.dll";
    const int OK = 0, ROW = 100, DONE = 101;
    static readonly IntPtr Transient = new(-1);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_extended_errcode(IntPtr db);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, IntPtr tail);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_step(IntPtr s);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_reset(IntPtr s);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_finalize(IntPtr s);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_bind_null(IntPtr s, int i);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_bind_int64(IntPtr s, int i, long v);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_bind_double(IntPtr s, int i, double v);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_bind_text(IntPtr s, int i, byte[] v, int n, IntPtr d);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_bind_blob(IntPtr s, int i, byte[] v, int n, IntPtr d);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_column_count(IntPtr s);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_column_type(IntPtr s, int c);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern long sqlite3_column_int64(IntPtr s, int c);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern double sqlite3_column_double(IntPtr s, int c);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr sqlite3_column_text(IntPtr s, int c);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr sqlite3_column_name(IntPtr s, int c);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr sqlite3_column_blob(IntPtr s, int c);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_column_bytes(IntPtr s, int c);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern long sqlite3_last_insert_rowid(IntPtr db);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern int sqlite3_changes(IntPtr db);
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern IntPtr sqlite3_libversion();
    [DllImport(Dll), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern void sqlite3_interrupt(IntPtr db);
    IntPtr _db;
    readonly Dictionary<string, Statement> _cache = [];
    readonly Lock _gate = new();
    bool _inside;
    public static string LibraryVersion => Marshal.PtrToStringUTF8(sqlite3_libversion()) ?? "?";

    /// <summary>
    /// 파일을 하나도 만들거나 고치지 않고 읽는다. 읽기 전용 연결도 WAL 파일이 없으면 옆에 새로 만들기 때문에,
    /// 원본일지도 모르는 디스크의 목록 파일을 들여다볼 때는 이 길로만 연다.
    /// </summary>
    public static Sqlite Peek(string path)
    {
        string p = Path.GetFullPath(path).Replace('\\', '/').Replace("%", "%25").Replace("?", "%3f").Replace("#", "%23");
        return new Sqlite($"file://{(p.StartsWith("//", StringComparison.Ordinal) ? "" : "/")}{p}?immutable=1", 0x1 | 0x40);
    }

    public Sqlite(string path, bool readOnly = false) : this(path, readOnly ? 0x1 : 0x6)
    {
    }

    Sqlite(string path, int flags)
    {
        // 0x1 읽기 전용, 0x6 읽고 쓰기 + 만들기, 0x40 주소 형식의 이름, 0x10000 한 연결을 여러 스레드가 차례로 씀
        int rc = sqlite3_open_v2(Utf8(path), out _db, flags | 0x10000, IntPtr.Zero);
        if (rc != OK)
        {
            string m = Message();
            sqlite3_close_v2(_db);
            _db = IntPtr.Zero;
            throw new SqliteException(rc, m);
        }

        sqlite3_busy_timeout(_db, 10_000);
    }

    static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s + "\0");
    string Message() => _db == IntPtr.Zero ? "열 수 없음" : Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "";
    /// <summary>한 연결을 한 스레드씩 쓰게 하는 잠금. 여러 문장을 묶을 때 쓴다.</summary>
    public Lock.Scope Hold() => _gate.EnterScope();
    public int Run(string sql, params object?[] args)
    {
        lock (_gate)
        {
            using var r = Open(sql, args);
            while (r.Read())
            {
            }

            return sqlite3_changes(_db);
        }
    }

    public long Insert(string sql, params object?[] args)
    {
        lock (_gate)
        {
            Run(sql, args);
            return sqlite3_last_insert_rowid(_db);
        }
    }

    internal static long Queries;
    public T? Scalar<T>(string sql, params object?[] args)
    {
        Interlocked.Increment(ref Queries);
        lock (_gate)
        {
            using var r = Open(sql, args);
            if (!r.Read() || r.IsNull(0))
                return default;
            object v = typeof(T) == typeof(string) ? r.Text(0)! : typeof(T) == typeof(double) ? (object)r.Real(0) : typeof(T) == typeof(int) ? (object)(int)r.Int(0) : (object)r.Int(0); // object로 하나씩 싸지 않으면 long이 double로 바뀐다
            return (T)v;
        }
    }

    public List<T> Query<T>(string sql, Func<Reader, T> map, params object?[] args)
    {
        Interlocked.Increment(ref Queries);
        lock (_gate)
        {
            var list = new List<T>();
            using var r = Open(sql, args);
            while (r.Read())
                list.Add(map(r));
            return list;
        }
    }

    public void Transaction(Action body)
    {
        lock (_gate)
        {
            if (_inside) // 묶음 안의 묶음. 바깥이 끝날 때 함께 적히고, 하나라도 실패하면 함께 물린다
            {
                body();
                return;
            }

            Run("BEGIN IMMEDIATE");
            _inside = true;
            try
            {
                body();
                Run("COMMIT");
            }
            catch
            {
                try
                {
                    Run("ROLLBACK");
                }
                catch (SqliteException)
                {
                }

                throw;
            }
            finally
            {
                _inside = false;
            }
        }
    }

    public void Interrupt()
    {
        if (_db != IntPtr.Zero)
            sqlite3_interrupt(_db);
    }

    Reader Open(string sql, object?[] args)
    {
        ObjectDisposedException.ThrowIf(_db == IntPtr.Zero, this);
        if (!_cache.TryGetValue(sql, out var st) || st.Busy)
        {
            byte[] b = Utf8(sql);
            int rc = sqlite3_prepare_v2(_db, b, b.Length, out var h, IntPtr.Zero);
            if (rc != OK)
            {
                // Keep the primary code and stop. Never replay a failed write or clear WAL files.
                int detail = sqlite3_extended_errcode(_db);
                throw new SqliteException(rc, $"{Message()} (prepare, extended={detail})");
            }
            bool keep = !_cache.ContainsKey(sql) && _cache.Count < 128;
            st = new Statement
            {
                Handle = h,
                Cached = keep
            };
            if (keep)
                _cache[sql] = st;
        }

        st.Busy = true;
        for (int i = 0; i < args.Length; i++)
        {
            int rc = args[i] switch
            {
                null => sqlite3_bind_null(st.Handle, i + 1),
                bool v => sqlite3_bind_int64(st.Handle, i + 1, v ? 1 : 0),
                int v => sqlite3_bind_int64(st.Handle, i + 1, v),
                long v => sqlite3_bind_int64(st.Handle, i + 1, v),
                Enum v => sqlite3_bind_int64(st.Handle, i + 1, Convert.ToInt64(v)),
                double v => sqlite3_bind_double(st.Handle, i + 1, v),
                byte[] v => sqlite3_bind_blob(st.Handle, i + 1, v, v.Length, Transient),
                string v => BindText(st.Handle, i + 1, v),
                var v => throw new ArgumentException($"묶을 수 없는 값: {v.GetType()}"),
            };
            if (rc != OK)
            {
                string m = Message();
                Release(st);
                throw new SqliteException(rc, m);
            }
        }

        return new Reader(this, st);
    }

    static int BindText(IntPtr s, int i, string v)
    {
        byte[] b = Encoding.UTF8.GetBytes(v);
        return sqlite3_bind_text(s, i, b.Length == 0 ? new byte[1] : b, b.Length, Transient);
    }

    void Release(Statement st)
    {
        if (st.Cached)
        {
            sqlite3_reset(st.Handle);
            st.Busy = false;
        }
        else
            sqlite3_finalize(st.Handle);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var s in _cache.Values)
                sqlite3_finalize(s.Handle);
            _cache.Clear();
            if (_db != IntPtr.Zero)
            {
                sqlite3_close_v2(_db);
                _db = IntPtr.Zero;
            }
        }
    }

    sealed class Statement
    {
        public IntPtr Handle;
        public bool Busy, Cached;
    }

    public sealed class Reader : IDisposable
    {
        readonly Sqlite _o;
        readonly Statement _s;
        bool _done;
        internal Reader(object owner, object st)
        {
            _o = (Sqlite)owner;
            _s = (Statement)st;
        }

        internal bool Read()
        {
            int rc = sqlite3_step(_s.Handle);
            if (rc == ROW)
                return true;
            if (rc == DONE)
                return false;
            throw new SqliteException(rc, _o.Message());
        }

        public int Count => sqlite3_column_count(_s.Handle);

        public string Name(int c) => Marshal.PtrToStringUTF8(sqlite3_column_name(_s.Handle, c)) ?? "";
        public bool IsNull(int c) => sqlite3_column_type(_s.Handle, c) == 5;
        public long Int(int c) => sqlite3_column_int64(_s.Handle, c);
        public double Real(int c) => sqlite3_column_double(_s.Handle, c);
        public string? Text(int c)
        {
            if (IsNull(c))
                return null;
            IntPtr p = sqlite3_column_text(_s.Handle, c);
            return p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p, sqlite3_column_bytes(_s.Handle, c));
        }

        public byte[]? Blob(int c)
        {
            if (IsNull(c))
                return null;
            int n = sqlite3_column_bytes(_s.Handle, c);
            var b = new byte[n];
            if (n > 0)
                Marshal.Copy(sqlite3_column_blob(_s.Handle, c), b, 0, n);
            return b;
        }

        public void Dispose()
        {
            if (!_done)
            {
                _done = true;
                _o.Release(_s);
            }
        }
    }
}
