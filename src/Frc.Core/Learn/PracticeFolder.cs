using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;
using Microsoft.Win32.SafeHandles;

namespace HackNyang.Frc.Learn;

/// <summary>설치 점검 전용. 새 폴더 아래만 허용하며 장치를 열거나 나열하지 않는다.</summary>
public sealed class PracticeFolder : IDiskLocator, IDeviceCatalog
{
    readonly string root;
    public PracticeFolder(string path)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Path.IsPathFullyQualified(path) || root.Length < 4 || !char.IsAsciiLetter(root[0]) || root[1] != ':' || Directory.Exists(root) || File.Exists(root))
            throw new IOException("새 로컬 폴더가 필요합니다.");
        for (var d = Directory.GetParent(root); d is not null; d = d.Parent)
            if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("링크 안에서는 점검하지 않습니다.");
    }

    public IReadOnlyList<DiskInfo> List() => [];
    public Place Locate(SafeFileHandle handle) => Locate(DiskLocator.Strip(Win32.FinalPath(handle, guid: false) ?? ""));
    public Place Locate(string path) => path.Length > 0 && (Path.GetFullPath(path) + "\\").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)
        ? new(PlaceKind.Physical, [1], path, null) : new(PlaceKind.Unknown, [], path, null);
}
