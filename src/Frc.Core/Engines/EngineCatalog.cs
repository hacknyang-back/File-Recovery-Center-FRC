using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace HackNyang.Frc.Engines;

public sealed record EngineFile(string Path, long Size, string Sha256);
public sealed record EnginePackage(string Id, string Name, string Version, string License, string DownloadUrl, string PackageSha256, string SourceUrl, string Note, IReadOnlyList<EngineFile> Files);
public sealed record EngineManifest(IReadOnlyList<EnginePackage> Packages);
public sealed class EngineMissingException(string message) : IOException(message);
/// <summary>
/// 함께 넣은 엔진의 목록과 해시. 목록은 프로그램 안에 들어 있어서 엔진 폴더의 파일이 바뀌면 바로 드러난다.
/// 실행하기 전에 그 엔진 묶음의 모든 파일을 확인하고, 확인한 파일은 쓰기를 막은 채 붙잡아 둔다.
/// </summary>
public sealed class EngineCatalog : IDisposable
{
    public static EngineManifest Manifest { get; } = Load();

    readonly ConcurrentDictionary<string, List<FileStream>> _held = new();
    public string Root { get; }

    public EngineCatalog(string root) => Root = System.IO.Path.GetFullPath(root);
    static EngineManifest Load()
    {
        using var s = typeof(EngineCatalog).Assembly.GetManifestResourceStream("engines.json") ?? throw new EngineMissingException("엔진 목록이 없습니다.");
        return JsonSerializer.Deserialize<EngineManifest>(s, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
    }

    public string TskLoadDb => Use("sleuthkit", "tsk_loaddb.exe");
    public string Icat => Use("sleuthkit", "icat.exe");
    public string PhotoRec => Use("testdisk", "photorec_win.exe");
    public string Ffmpeg => Use("ffmpeg", "ffmpeg.exe");

    string Use(string id, string exe)
    {
        _held.GetOrAdd(id, Verify);
        return System.IO.Path.Combine(Root, id, exe);
    }

    List<FileStream> Verify(string id)
    {
        var p = Manifest.Packages.FirstOrDefault(x => x.Id == id) ?? throw new EngineMissingException($"엔진 목록에 {id}가 없습니다.");
        string dir = System.IO.Path.Combine(Root, id);
        var held = new List<FileStream>();
        try
        {
            foreach (var f in p.Files)
            {
                string full = System.IO.Path.Combine(dir, f.Path);
                FileStream s;
                try
                {
                    s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new EngineMissingException($"검색 프로그램 파일({f.Path})이 없거나 열 수 없습니다. 복구냥을 다시 설치해 주세요.");
                }

                held.Add(s);
                if (s.Length != f.Size || !Convert.ToHexStringLower(SHA256.HashData(s)).Equals(f.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new EngineMissingException($"검색 프로그램 파일({f.Path})이 처음 넣은 것과 다릅니다. 안전을 위해 실행하지 않았습니다. 복구냥을 다시 설치해 주세요.");
            }

            // 목록에 없는 DLL이 끼어 있으면 엔진이 그것을 먼저 읽을 수 있다.
            var known = p.Files.Select(f => System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, f.Path))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            string? extra = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).FirstOrDefault(f => !known.Contains(System.IO.Path.GetFullPath(f)));
            if (extra is not null)
                throw new EngineMissingException($"검색 프로그램 폴더에 모르는 파일({System.IO.Path.GetFileName(extra)})이 있어 실행하지 않았습니다.");
            return held;
        }
        catch
        {
            foreach (var h in held)
                h.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var l in _held.Values)
            foreach (var s in l)
                s.Dispose();
        _held.Clear();
    }
}
