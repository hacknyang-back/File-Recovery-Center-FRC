using System.Text.Json;
using System.Text.Json.Serialization;

namespace HackNyang.Frc;

public enum ThemeChoice
{
    System,
    Light,
    Dark
}

/// <summary>프로그램 설정. 개인 정보와 파일 이름은 적지 않는다. 읽지 못하면 기본값으로 시작한다.</summary>
public sealed class Settings
{
    public bool Expert { get; set; }
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    /// <summary>작업 폴더를 두는 곳. 비어 있으면 그때그때 추천한다.</summary>
    public string? WorkRoot { get; set; }
    /// <summary>작업 목록을 찾아볼 곳. 작업을 만들 때마다 그 위치를 더한다.</summary>
    public List<string> WorkRoots { get; set; } = [];
    public HashSet<string> LessonsDone { get; set; } = [];

    [JsonIgnore]
    public string? FilePath { get; set; }

    /// <summary>원본과 같은 디스크이면 설정도 쓰지 않는다. 화면이 작업을 여는 동안 이 판정을 넣어 둔다.</summary>
    [JsonIgnore]
    public Func<string, bool>? MayWrite { get; set; }
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HackNyang", "FRC", "settings.json");

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };
    public static Settings Load(string path)
    {
        Settings s;
        try
        {
            s = File.Exists(path) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            s = new();
        }

        s.FilePath = path;
        s.WorkRoots ??= [];
        s.LessonsDone ??= [];
        return s;
    }

    public bool Save()
    {
        if (FilePath is null || MayWrite?.Invoke(FilePath) == false)
            return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string t = FilePath + "." + Guid.NewGuid().ToString("N") + ".new";
            if (MayWrite?.Invoke(t) == false) return false;
            using (var stream = new FileStream(t, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, this, Options);
                stream.Flush(true);
            }
            if (MayWrite?.Invoke(FilePath) == false) return false;
            File.Move(t, FilePath, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
