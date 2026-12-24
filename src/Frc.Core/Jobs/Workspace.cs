using HackNyang.Frc.Engines;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;
/// <summary>
/// 작업 폴더. 결과 목록, 꺼낸 파일, 엔진의 세션과 로그, 임시 파일이 모두 이 아래에만 놓인다.
/// engine 폴더만 "낮은 무결성"이라 엔진이 쓸 수 있고, 나머지는 복구냥만 쓴다.
/// </summary>
public sealed class Workspace : IDisposable
{
    public WriteGuard Guard { get; }
    public SafeRoot Root { get; }
    public JobStore Store { get; }
    public string Path => Root.Path;

    int _n;
    public Workspace(WriteGuard guard, string path)
    {
        Guard = guard;
        Root = new SafeRoot(guard, path);
        try
        {
            Root.Folder("engine");
            Root.Folder("stage");
            Root.Folder("cache");
            Root.Folder("logs");
            EngineProcess.AllowLowIntegrity(System.IO.Path.Combine(Path, "engine"));
            Store = new JobStore(System.IO.Path.Combine(Path, "job.db"));
        }
        catch
        {
            Root.Dispose();
            throw;
        }
    }

    /// <summary>엔진 한 번 실행에 쓸 빈 폴더. 앞선 실행의 찌꺼기와 섞이지 않게 매번 새로 만든다.</summary>
    public string EngineDir(string name)
    {
        for (; ; )
        {
            string rel = $@"engine\{name}-{Interlocked.Increment(ref _n)}";
            string full = System.IO.Path.Combine(Path, rel);
            if (Directory.Exists(full) || File.Exists(full))
                continue;
            Root.Recheck();
            return Root.Folder(rel);
        }
    }

    /// <summary>엔진이 쓰던 폴더를 지운다. 못 지워도 작업은 이어 간다(작업 정리 때 다시 지운다).</summary>
    public void Clean(string dir)
    {
        try
        {
            Root.DeleteTree(System.IO.Path.GetRelativePath(Path, dir));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Store.Log("clean", "임시 폴더를 지우지 못했습니다: " + e.GetType().Name);
        }
    }

    public string Full(string relative)
    {
        string f = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
        return Root.Contains(f) ? f : throw new IOException("작업 폴더를 벗어나는 경로입니다.");
    }

    public void Dispose()
    {
        Store.Dispose();
        Root.Dispose();
    }
}
