using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

public sealed record ShelfItem(string Folder, JobPlan? Plan, DateTime Created, JobStatus Status, long Found, long Bytes, bool Busy, string? Problem)
{
    public string StatusText => Problem ?? (Busy ? "다른 창에서 열려 있음" : Status switch
    {
        JobStatus.DeviceStopped => "장치 문제로 중단됨",
        JobStatus.Unplugged => "장치 연결이 끊겨 멈춤",
        JobStatus.Kept => "결과 보관 중",
        _ => "검색 중 멈춤"
    });
}

/// <summary>작업 목록. 작업 폴더들이 모인 곳을 훑어 결과 목록 파일이 있는 폴더만 보여 준다.</summary>
public static class JobShelf
{
    public static List<ShelfItem> List(IEnumerable<string> roots)
    {
        var list = new List<ShelfItem>();
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] dirs;
            try
            {
                dirs = Directory.Exists(root) ? Directory.GetDirectories(root) : [];
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string d in dirs)
                if (File.Exists(Path.Combine(d, "job.db")) && (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0)
                    list.Add(Look(d));
        }

        return [.. list.OrderByDescending(i => i.Created)];
    }

    /// <summary>다른 창이 잠금 파일을 쥐고 있는지. 갑자기 꺼져서 남은 잠금 파일은 아무도 쥐고 있지 않아 열린다.</summary>
    static bool Busy(string d)
    {
        try
        {
            using var f = new FileStream(Path.Combine(d, "using.lock"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    static ShelfItem Look(string d)
    {
        bool busy = Busy(d);
        long bytes = 0;
        try
        {
            bytes = new DirectoryInfo(d).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        try
        {
            using var s = JobStore.Peek(Path.Combine(d, "job.db"), busy); // 목록은 여러 디스크를 훑는다. 보기만 하는 곳에는 아무것도 쓰지 않는다
            var plan = JobPlan.FromJson(s.Get("plan"));
            return new ShelfItem(d, plan, DateTime.TryParse(s.Get("created"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t.ToLocalTime() : Directory.GetCreationTime(d), Enum.TryParse<JobStatus>(s.Get("status"), out var st) ? st : JobStatus.Stopped, s.Count(), bytes, busy, plan is null ? "작업 정보를 읽을 수 없음" : null);
        }
        catch (Exception e) when (e is IOException or Native.SqliteException or UnauthorizedAccessException)
        {
            return new ShelfItem(d, null, Directory.GetCreationTime(d), JobStatus.Stopped, 0, bytes, busy, "열 수 없음");
        }
    }

    public static string NewFolder(string root, string sourceName, DateTime now)
    {
        string name = Safety.SafeNames.Component($"{now:yyyy-MM-dd HHmm} {sourceName}");
        if (name.Length > 60)
            name = name[..60].TrimEnd(' ', '.');
        for (int n = 1; ; n++)
        {
            string p = Path.Combine(root, n == 1 ? name : $"{name} ({n})");
            if (!Directory.Exists(p) && !File.Exists(p))
                return p;
        }
    }

    static readonly string[] OwnFolders = ["engine", "stage", "cache", "logs"], OwnFiles = ["job.db", "job.db-wal", "job.db-shm", Imager.FileName, "using.lock", "practice.img"];
    public static List<(string What, long Bytes)> Sizes(string folder)
    {
        long Sum(string sub)
        {
            string p = Path.Combine(folder, sub);
            return Directory.Exists(p) ? new DirectoryInfo(p).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(f => f.Length) : File.Exists(p) ? new FileInfo(p).Length : 0;
        }

        return [("장치 복사본", Sum(Imager.FileName) + Sum("practice.img")), ("정밀 검색 임시 파일", Sum("engine")), ("미리보기와 검사용 파일", Sum("stage") + Sum("cache")), ("결과 목록과 기록", Sum("job.db") + Sum("job.db-wal") + Sum("logs"))];
    }

    /// <summary>복구냥이 만든 것만 이름으로 골라 지운다. 사용자가 넣어 둔 다른 파일이 있으면 그 파일과 폴더는 남는다.</summary>
    public static bool Delete(string folder)
    {
        string full = Path.GetFullPath(folder);
        if (!File.Exists(Path.Combine(full, "job.db")) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("작업 폴더가 아닙니다.");
        if (Busy(full))
            throw new IOException("이 작업은 다른 복구냥 창에서 열려 있습니다.");
        // 우연히 job.db라는 파일이 든 남의 폴더에서 stage나 cache 폴더를 지우지 않도록, 우리 목록 파일인지 먼저 읽어 본다.
        if (Look(full).Problem is not null)
            throw new IOException("복구냥이 만든 작업인지 확인할 수 없어 지우지 않았습니다. 필요 없는 폴더라면 탐색기에서 직접 지워 주세요.");

        foreach (string d in OwnFolders)
        {
            string p = Path.Combine(full, d);
            if (Directory.Exists(p))
                Directory.Delete(p, (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0);
        }

        foreach (string f in OwnFiles)
            File.Delete(Path.Combine(full, f));
        if (Directory.EnumerateFileSystemEntries(full).Any())
            return false;
        Directory.Delete(full);
        return true;
    }
}
