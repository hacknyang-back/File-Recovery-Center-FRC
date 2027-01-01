using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using HackNyang.Frc.Native;

namespace HackNyang.Frc.Safety;

public enum Deny
{
    None,
    SameDisk,
    Undeterminable,
    SourceMissing,
    NotWritable,
    NoLargeFiles,
    NoSpace,
    Changed,
    SourceFile,
    WorkFolder
}

public sealed record Verdict(Deny Deny, Place Place, string Message)
{
    public bool Ok => Deny == Deny.None;
}

/// <summary>쓰면 안 되는 원본. 디스크 번호는 뽑았다 꽂으면 바뀌므로 번호가 아니라 장치의 특징을 들고 있다가 물을 때마다 다시 찾는다.</summary>
public sealed record SourceRef(string? BlockKey, string? DisplayLetter, IReadOnlyList<string> ProtectedFiles)
{
    public static SourceRef Image(string path, string? originalBlockKey) => new(originalBlockKey, null, [Path.GetFullPath(path)]);
    public static SourceRef Device(DiskInfo d, string? letter) => new(d.BlockKey, letter, []);
}

public sealed class GuardException(Verdict v) : IOException(v.Message)
{
    public Verdict Verdict { get; } = v;
}

/// <summary>
/// 저장 위치 판정. 원본과 같은 물리 디스크이거나 어느 디스크인지 모르면 막는다.
/// 끄는 설정은 일부러 만들지 않았다. 전문가 모드도 이 판정을 지나야 한다.
/// </summary>
public sealed class WriteGuard(IDiskLocator locator, IDeviceCatalog devices, SourceRef source)
{
    public SourceRef Source => source;

    public Verdict Check(string path, long needBytes = 0, bool needLargeFiles = false, bool tryWrite = false)
    {
        Verdict v = Judge(locator.Locate(path));
        if (!v.Ok)
            return v;
        if (source.ProtectedFiles.Any(file => string.Equals(file, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)
            || string.Equals(file, v.Place.FinalPath, StringComparison.OrdinalIgnoreCase)))
            return new(Deny.SourceFile, v.Place, "원본 이미지에는 쓸 수 없습니다. 다른 이름이나 위치를 골라 주세요.");
        if (needLargeFiles && v.Place.FileSystem is "FAT32" or "FAT")
            return v with
            {
                Deny = Deny.NoLargeFiles,
                Message = "이 디스크는 4GB가 넘는 파일을 저장할 수 없어 쓸 수 없습니다."
            };
        if (needBytes > 0 && FreeSpace(path) is long free && free < needBytes)
            return v with
            {
                Deny = Deny.NoSpace,
                Message = $"남은 공간이 부족합니다. {Text.Size(needBytes)}가 필요하지만 {Text.Size(free)}만 남아 있습니다."
            };
        if (tryWrite && !CanWrite(path))
            return v with
            {
                Deny = Deny.NotWritable,
                Message = "이 위치에는 쓸 수 없습니다. 쓰기 금지 상태이거나 권한이 없습니다."
            };
        return v;
    }

    public Verdict Check(SafeFileHandle handle) => Judge(locator.Locate(handle));
    Verdict Judge(Place p)
    {
        if (!p.Known)
            return new(Deny.Undeterminable, p, "이 위치가 원본 장치와 다른 곳인지 확인할 수 없어 사용할 수 없습니다. 먼저 이 PC에 연결된 디스크에 저장한 뒤 옮겨 주세요.");
        if (source.BlockKey is string key)
        {
            var disks = devices.Only(p.Disks);
            // 정체를 모르는 디스크가 하나라도 섞여 있으면 원본이 아니라고 말할 수 없다.
            if (!disks.Any(d => d.BlockKey == key) && p.Disks.Any(n => !disks.Any(d => d.Number == n && d.Identified)))
                return new(Deny.Undeterminable, p, "이 위치가 있는 디스크의 정보를 읽지 못해 원본 장치와 다른 곳인지 확인할 수 없습니다. 다른 디스크를 골라 주세요.");
            if (disks.Any(d => d.BlockKey == key))
            {
                string here = Path.GetPathRoot(p.FinalPath)?.TrimEnd('\\') ?? "", there = source.DisplayLetter?.TrimEnd('\\') ?? "";
                return new(Deny.SameDisk, p, here.Length > 0 && there.Length > 0 && !here.Equals(there, StringComparison.OrdinalIgnoreCase) ? $"{here}는 {there}와 같은 디스크 안에 있습니다. 여기에 저장하면 {there}에서 되찾을 데이터가 덮어쓰일 수 있습니다." : "원본 장치와 같은 디스크입니다. 여기에 저장하면 되찾을 데이터가 덮어쓰일 수 있습니다.");
            }
        }

        return new(Deny.None, p, source.BlockKey is null ? "이미지 파일은 읽기만 하고 덮어쓰지 않습니다." : "원본과 다른 디스크입니다.");
    }

    /// <summary>시험에서 디스크가 차 가는 것을 흉내 낼 때만 바꾼다. 흐름마다 따로라서 함께 도는 다른 시험에 영향이 없다.</summary>
    internal static readonly AsyncLocal<Func<string, long?>?> PretendFree = new();
    public static long? FreeSpace(string path) => PretendFree.Value is { } f ? f(path) : AskFree(path);
    static long? AskFree(string path)
    {
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if (Win32.GetDiskFreeSpaceExW(p, out long free, out _, out _))
                return free;
        return null;
    }

    static bool CanWrite(string path)
    {
        string? p = Path.GetFullPath(path);
        while (p is not null && !Directory.Exists(p))
            p = Path.GetDirectoryName(p);
        if (p is null)
            return false;
        try
        {
            string f = Path.Combine(p, $".frc-{Guid.NewGuid():N}.tmp");
            using var s = new FileStream(f, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            s.WriteByte(0);
            s.Flush(true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// 복구냥이 쓸 수 있는 폴더 하나. 만들 때 폴더를 "이름 바꾸기와 지우기 금지"로 잡아 두어서
/// 판정한 뒤에 폴더가 다른 곳을 가리키는 링크로 바뀌는 일을 막는다. 모든 새 파일은 이 클래스를 거친다.
/// </summary>
public sealed class SafeRoot : IDisposable
{
    readonly WriteGuard _guard;
    readonly SafeFileHandle _pin;
    readonly Dictionary<string, SafeFileHandle> _dirs = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock _gate = new();
    string _final;
    public string Path { get; }

    public SafeRoot(WriteGuard guard, string path)
    {
        _guard = guard;
        Path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        Throw(guard.Check(Path)); // 폴더를 만들기 전에 먼저 본다. 만드는 것도 쓰기다.
        Directory.CreateDirectory(Path);
        _pin = Pin(Path, followLink: true);
        try
        {
            Throw(guard.Check(_pin)); // 실제로 연 폴더로 다시 본다.
            _final = Win32.FinalPath(_pin, guid: true) ?? throw new IOException("저장 폴더의 실제 위치를 알 수 없습니다.");
        }
        catch
        {
            _pin.Dispose();
            throw;
        }
    }

    static void Throw(Verdict v)
    {
        if (!v.Ok)
            throw new GuardException(v);
    }

    static SafeFileHandle Pin(string dir, bool followLink)
    {
        // 공유에 DELETE가 없으면 이 핸들이 열려 있는 동안 폴더를 옮기거나 지울 수 없다.
        var h = Win32.CreateFileW(dir, Win32.FILE_READ_ATTRIBUTES | 1 /*목록*/, Win32.SHARE_READ | Win32.SHARE_WRITE, IntPtr.Zero, Win32.OPEN_EXISTING, Win32.FLAG_BACKUP | (followLink ? 0 : Win32.FLAG_REPARSE), IntPtr.Zero);
        return h.IsInvalid ? throw Win32.Last("폴더를 열 수 없습니다") : h;
    }

    /// <summary>쓰기 직전 확인. 지금도 이 폴더가 원본이 아닌 디스크에 있는지 핸들로 다시 묻는다.</summary>
    public void Recheck()
    {
        using var now = Pin(Path, followLink: true);
        if (!Win32.GetFileInformationByHandle(now, out var a) || !Win32.GetFileInformationByHandle(_pin, out var b)
            || (a.VolumeSerial, a.IndexHigh, a.IndexLow) != (b.VolumeSerial, b.IndexHigh, b.IndexLow)
            || !string.Equals(Win32.FinalPath(now, guid: true), _final, StringComparison.OrdinalIgnoreCase))
            throw new GuardException(new(Deny.Changed, new(PlaceKind.Unknown, [], Path, null), "저장 폴더가 바뀌었습니다. 다른 위치를 선택해 주세요."));
        Verdict v = _guard.Check(_pin);
        if (!v.Ok)
            throw new GuardException(v with { Message = "저장 위치가 바뀌어 다시 확인이 필요합니다. " + v.Message });
    }

    internal void RequirePrivateFile(string relative)
    {
        string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
        if (System.IO.Path.IsPathRooted(relative) || relative.Contains(':') || !Contains(path))
            throw new IOException("폴더를 벗어나는 경로입니다.");
        using var h = Win32.CreateFileW(path, Win32.FILE_READ_ATTRIBUTES, Win32.SHARE_READ | Win32.SHARE_WRITE | Win32.SHARE_DELETE,
            IntPtr.Zero, Win32.OPEN_EXISTING, Win32.FLAG_REPARSE, IntPtr.Zero);
        if (h.IsInvalid && Marshal.GetLastWin32Error() is 2 or 3) return;
        if (h.IsInvalid || !Win32.GetFileInformationByHandle(h, out var info) || info.Links != 1 ||
            (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 ||
            !string.Equals(Win32.FinalPath(h, guid: true), System.IO.Path.Combine(_final, relative), StringComparison.OrdinalIgnoreCase))
            throw new IOException("다른 파일에 연결됐거나 확인할 수 없는 경로입니다.");
        Throw(_guard.Check(h));
    }

    /// <summary>루트 아래 폴더를 한 칸씩 만들고 붙잡는다. 중간에 링크가 끼어 있으면 멈춘다.</summary>
    public string Folder(string relative)
    {
        if (string.IsNullOrEmpty(relative))
            return Path;
        lock (_gate)
        {
            string at = Path;
            foreach (string part in relative.Split('\\', '/'))
            {
                if (part.Length == 0 || part is "." or ".." || part.Contains(':'))
                    throw new IOException("저장 폴더를 벗어나는 경로입니다.");
                at = System.IO.Path.Combine(at, part);
                if (_dirs.ContainsKey(at))
                    continue;
                Recheck();
                Directory.CreateDirectory(at);
                var h = Pin(at, followLink: false);
                try
                {
                    if (!Win32.GetFileInformationByHandle(h, out var info))
                        throw Win32.Last("폴더를 확인할 수 없습니다");
                    if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
                        throw new IOException("저장 폴더 안에 다른 곳을 가리키는 링크가 있어 멈췄습니다.");
                    string? f = Win32.FinalPath(h, guid: true);
                    if (f is null || !f.StartsWith(_final + "\\", StringComparison.OrdinalIgnoreCase))
                        throw new IOException("저장 폴더를 벗어나는 경로입니다.");
                }
                catch
                {
                    h.Dispose();
                    throw;
                }

                if (_dirs.Count >= 1024)
                {
                    foreach (var d in _dirs.Values)
                        d.Dispose();
                    _dirs.Clear();
                }

                _dirs[at] = h;
            }

            return at;
        }
    }

    /// <summary>새 파일을 만든다. 이미 있으면 덮어쓰지 않고 IOException을 낸다. 첫 바이트를 쓰기 전에 연 파일로 한 번 더 판정한다.</summary>
    public FileStream Create(string relative, int buffer = 1 << 16, FileOptions options = FileOptions.None)
    {
        lock (_gate)
        {
            string dir = Folder(System.IO.Path.GetDirectoryName(relative) ?? "");
            string name = System.IO.Path.GetFileName(relative);
            if (name.Length == 0 || name.Contains(':'))
                throw new IOException("쓸 수 없는 파일 이름입니다.");
            string full = System.IO.Path.Combine(dir, name);
            Recheck();
            var fs = new FileStream(full, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, buffer, options);
            try
            {
                Verdict v = _guard.Check(fs.SafeFileHandle);
                string? f = Win32.FinalPath(fs.SafeFileHandle, guid: true);
                if (!v.Ok)
                    throw new GuardException(v);
                if (f is null || !f.StartsWith(_final + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("저장 폴더를 벗어나는 경로입니다.");
                return fs;
            }
            catch
            {
                fs.Dispose();
                try
                {
                    File.Delete(full);
                }
                catch (IOException)
                {
                }

                throw;
            }
        }
    }

    /// <summary>같은 이름이 있으면 "이름 (2)"로 만든다.</summary>
    public (FileStream Stream, string Relative) CreateUnique(string relative)
    {
        for (int n = 1; n < 100_000; n++)
        {
            string r = SafeNames.Numbered(relative, n);
            string full = System.IO.Path.Combine(Path, r);
            if (File.Exists(full) || Directory.Exists(full))
                continue;
            try
            {
                return (Create(r), r);
            }
            catch (IOException e) when (e is not GuardException && (e.HResult & 0xFFFF) is 80 or 183)
            {
            }
        }

        throw new IOException("같은 이름의 파일이 너무 많습니다.");
    }

    /// <summary>루트 아래 폴더 하나를 통째로 지운다. 붙잡아 둔 핸들을 먼저 놓는다. 링크는 따라가지 않고 링크만 지운다.</summary>
    public void DeleteTree(string relative)
    {
        lock (_gate)
        {
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(Path, relative));
            if (!full.StartsWith(Path + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("저장 폴더를 벗어나는 경로입니다.");
            foreach (var k in _dirs.Keys.Where(k => k.Equals(full, StringComparison.OrdinalIgnoreCase) || k.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _dirs[k].Dispose();
                _dirs.Remove(k);
            }

            Recheck();
            if (Directory.Exists(full))
                Directory.Delete(full, true);
        }
    }

    public bool Contains(string path) => (System.IO.Path.GetFullPath(path) + "\\").StartsWith(Path + "\\", StringComparison.OrdinalIgnoreCase);
    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var h in _dirs.Values)
                h.Dispose();
            _dirs.Clear();
            _pin.Dispose();
        }
    }
}
