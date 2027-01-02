using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

// Write the intended final name before the non-replacing rename. A pending row is
// never evidence of success. Verify the file ID, size and bytes in the chosen root.
public sealed record SaveReceipt(long Id, string Relative, long Size, string Hash, string Identity, Shown State,
    string? Reason, bool Unmarked, bool Complete, bool Committed = false)
{
    internal static string Key(SafeRoot root, long id) =>
        $"receipt/{id}/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(root.Path.ToUpperInvariant())));

    public static SaveReceipt? Read(JobStore store, SafeRoot root, long id)
    {
        if (store.Get(Key(root, id)) is not { } text) return null;
        try
        {
            if (JsonSerializer.Deserialize<SaveReceipt>(text) is { } r && r.Id == id && r.Size >= 0 &&
                r.Hash is { Length: 64 } && r.Identity is { Length: > 0 } && !string.IsNullOrWhiteSpace(r.Relative) &&
                !Path.IsPathRooted(r.Relative) && !r.Relative.Contains(':') &&
                !r.Relative.Split('\\', '/').Any(s => s is "" or "." or ".." || s.TrimEnd(' ', '.') != s))
                return r;
        }
        catch (JsonException) { }
        throw new IOException("저장 기록을 읽을 수 없어 자동으로 이어 쓰지 않았습니다.");
    }

    internal void Write(JobStore store, SafeRoot root) => store.Set(Key(root, Id), JsonSerializer.Serialize(this));

    internal static string FileId(FileStream f)
    {
        if (!Win32.GetFileInformationByHandle(f.SafeFileHandle, out var i) || i.Links != 1 ||
            (i.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
            throw new IOException("사본이 다른 파일과 연결되어 있거나 식별할 수 없습니다.");
        return $"{i.VolumeSerial:X8}-{i.IndexHigh:X8}{i.IndexLow:X8}";
    }

    public bool Verify(SafeRoot root, CancellationToken ct)
    {
        root.Recheck();
        string path = Path.Combine(root.Path, Relative);
        if (!root.Contains(path) || !File.Exists(path)) return false;
        root.RequirePrivateFile(Relative);
        using var held = File.OpenRead(path);
        return FileId(held) == Identity && held.Length == Size && Saver.HashOnDisk(path, ct) == Hash;
    }

    internal SavedItem Item(Candidate c) => new(c.Id, c.Name, c.Folder, Size, State, Reason, Relative, Hash,
        c.NameState != NameState.None && Path.GetFileName(Relative) != c.Name, SafeNames.IsRisky(Relative), null, null, Unmarked)
    {
        Complete = Complete, Source = c.Engine.ToString(), Offset = c.Start, PhotoOnly = c.PhotoOnly
    };
}
