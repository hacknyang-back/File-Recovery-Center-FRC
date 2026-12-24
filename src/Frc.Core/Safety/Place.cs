using Microsoft.Win32.SafeHandles;
using HackNyang.Frc.Native;
using System.Buffers.Binary;

namespace HackNyang.Frc.Safety;

public enum PlaceKind
{
    Physical,
    Network,
    VirtualDisk,
    StorageSpaces,
    Unknown
}

/// <summary>어떤 경로가 실제로 놓인 물리 디스크. 모르면 <see cref = "Known"/>이 거짓이고, 거짓이면 쓰지 않는다.</summary>
public sealed record Place(PlaceKind Kind, IReadOnlyList<int> Disks, string FinalPath, string? FileSystem)
{
    public bool Known => Kind == PlaceKind.Physical && Disks.Count > 0;
}

public interface IDiskLocator
{
    /// <summary>아직 없는 경로는 가장 가까운 있는 윗폴더로 판정한다.</summary>
    Place Locate(string path);
    /// <summary>이미 연 핸들로 판정한다. 경로 글자가 아니라 실제로 연 대상을 본다.</summary>
    Place Locate(SafeFileHandle handle);
}

public sealed class DiskLocator : IDiskLocator
{
    public Place Locate(string path)
    {
        string? p;
        try
        {
            p = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Unknown(path);
        }

        if (p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\\?\", StringComparison.Ordinal))
            return Unknown(p);
        for (; p is not null; p = Path.GetDirectoryName(p))
        {
            using var h = Win32.CreateFileW(p, Win32.FILE_READ_ATTRIBUTES, Win32.SHARE_READ | Win32.SHARE_WRITE | Win32.SHARE_DELETE, IntPtr.Zero, Win32.OPEN_EXISTING, Win32.FLAG_BACKUP, IntPtr.Zero);
            if (!h.IsInvalid)
                return Locate(h);
            int e = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            // 없는 이름(2, 3)일 때만 윗폴더로 올라간다. 권한 없음, 끊어진 링크 같은 다른 까닭은 모르는 것으로 둔다.
            if (e is not (2 or 3))
                return Unknown(p);
            if (IsLink(p))
                return Unknown(p); // 대상이 사라진 정션이나 링크
        }

        return Unknown(path);
    }

    static bool IsLink(string p)
    {
        try
        {
            return (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    static Place Unknown(string path, PlaceKind kind = PlaceKind.Unknown) => new(kind, [], path, null);
    public Place Locate(SafeFileHandle handle)
    {
        string? dos = Win32.FinalPath(handle, guid: false);
        string? final = Win32.FinalPath(handle, guid: true);
        string shown = Strip(dos ?? final ?? "");
        if (dos is not null && dos.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return Unknown(shown, PlaceKind.Network);
        const string prefix = @"\\?\Volume{";
        if (final is null || !final.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return Unknown(shown);
        int end = final.IndexOf('}');
        if (end < 0)
            return Unknown(shown);
        using var vol = Win32.OpenForQuery(final[..(end + 1)]);
        if (vol.IsInvalid)
            return Unknown(shown);
        byte[]? raw = Win32.Ioctl(vol, Win32.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, default, 1024);
        if (raw is null || raw.Length < 32)
            return Unknown(shown);
        int count = BinaryPrimitives.ReadInt32LittleEndian(raw);
        var disks = new SortedSet<int>();
        // VOLUME_DISK_EXTENTS: 개수(4) + 맞춤(4) + { 디스크 번호(4), 맞춤(4), 시작(8), 길이(8) } 반복
        for (int i = 0; i < count; i++)
        {
            if (8 + (i + 1) * 24 > raw.Length)
                return Unknown(shown);
            disks.Add(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(8 + i * 24)));
        }

        if (disks.Count == 0)
            return Unknown(shown);
        foreach (int d in disks)
        {
            // 가상 디스크와 저장소 공간은 그 뒤에 어떤 물리 디스크가 있는지 알 수 없으니 막는 쪽으로 판정한다.
            switch (DiskQuery.BusOf(d))
            {
                case null:
                    return Unknown(shown);
                case BusType.FileBackedVirtual or BusType.Virtual:
                    return Unknown(shown, PlaceKind.VirtualDisk);
                case BusType.Spaces:
                    return Unknown(shown, PlaceKind.StorageSpaces);
                case BusType.Raid or BusType.ISCSI or BusType.Fibre:
                    break; // 한 디스크 번호로 보이는 묶음. 번호 비교는 그대로 맞다.
            }
        }

        return new Place(PlaceKind.Physical, [.. disks], shown, Win32.FileSystemOf(handle));
    }

    internal static string Strip(string p) => p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + p[8..] : p.StartsWith(@"\\?\", StringComparison.Ordinal) ? p[4..] : p;
}
