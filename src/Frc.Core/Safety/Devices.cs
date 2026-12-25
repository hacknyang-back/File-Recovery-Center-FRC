using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using HackNyang.Frc.Native;

namespace HackNyang.Frc.Safety;

public enum BusType
{
    Unknown = 0,
    Scsi = 1,
    Atapi = 2,
    Ata = 3,
    Ieee1394 = 4,
    Ssa = 5,
    Fibre = 6,
    Usb = 7,
    Raid = 8,
    ISCSI = 9,
    Sas = 10,
    Sata = 11,
    Sd = 12,
    Mmc = 13,
    Virtual = 14,
    FileBackedVirtual = 15,
    Spaces = 16,
    Nvme = 17,
    Scm = 18,
    Ufs = 19
}

public enum Health
{
    Unknown,
    Good,
    Warning
}

public sealed record VolumeInfo(string Guid, string? Letter, string? Label, string? FileSystem, long Size, long Free, bool Locked, IReadOnlyList<int> Disks);
public sealed record DiskInfo(int Number, string Model, string Serial, BusType Bus, bool Removable, long Size, int SectorSize, bool? SeekPenalty, bool? Trim, Health Health, bool IsSystem, string LayoutHash, IReadOnlyList<VolumeInfo> Volumes)
{
    public const string NoModel = "알 수 없는 장치";
    /// <summary>다른 장치와 구별할 만큼 정보를 읽었는지. 아니면 원본으로도 저장할 곳으로도 쓰지 않는다.</summary>
    public bool Identified => Size > 0 && Model != NoModel;
    public bool External => Bus is BusType.Usb or BusType.Sd or BusType.Mmc or BusType.Ieee1394 || Removable;
    public bool Undeterminable => !Identified || Bus is BusType.Virtual or BusType.FileBackedVirtual or BusType.Spaces;
    public bool LooksSsd => SeekPenalty == false && Bus is not (BusType.Sd or BusType.Mmc);
    /// <summary>같은 장치인지 다시 확인할 때 쓰는 지문. 일련번호, 크기, 파티션 표가 모두 같아야 같다.</summary>
    public string Fingerprint => Hash($"{Model}|{Serial}|{Size}|{LayoutHash}");
    /// <summary>저장을 막을 때 쓰는 느슨한 열쇠. 파티션이 바뀌어도 같은 장치로 보아 막는다.</summary>
    public string BlockKey => Hash($"{Model}|{Serial}|{Size}");

    static string Hash(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    public string KindName => Bus switch
    {
        BusType.Sd or BusType.Mmc => "SD카드",
        BusType.Usb when Removable => "USB 장치",
        BusType.Usb when LooksSsd => "외장 SSD",
        BusType.Usb => "외장하드",
        _ when !Identified => "정보를 읽지 못한 장치",
        _ when Undeterminable => "가상 디스크",
        _ when LooksSsd => "내장 SSD",
        _ => "내장 디스크",
    };
}

public interface IDeviceCatalog
{
    IReadOnlyList<DiskInfo> List();
    /// <summary>번호를 아는 디스크에만 묻는다. 저장할 곳을 확인할 때마다 상관없는 디스크까지 깨우지 않으려고 따로 두었다.</summary>
    IReadOnlyList<DiskInfo> Only(IReadOnlyCollection<int> numbers) => [.. List().Where(d => numbers.Contains(d.Number))];
    /// <summary>이동식 드라이브를 읽기 전용으로 연다. 시험에서는 이미지 파일을 장치인 척 돌려준다.</summary>
    Jobs.SourceReader OpenVolume(char letter, long length, int sector) => Jobs.SourceReader.OpenVolume(letter, length, sector);
}

/// <summary>장치 목록. 속성과 파티션 정보만 묻고 섹터는 읽지 않는다. 관리자 권한도 쓰지 않는다.</summary>
public sealed class DeviceCatalog : IDeviceCatalog
{
    public IReadOnlyList<DiskInfo> List() => Read(Enumerable.Range(0, 64), DiskQuery.Volumes());
    /// <summary>드라이브 글자와 남은 공간은 묻지 않는다. 그것을 물으면 다른 디스크가 깨어난다.</summary>
    public IReadOnlyList<DiskInfo> Only(IReadOnlyCollection<int> numbers) => Read(numbers, []);
    static List<DiskInfo> Read(IEnumerable<int> numbers, List<VolumeInfo> volumes)
    {
        var system = new DiskLocator().Locate(Environment.SystemDirectory).Disks;
        var list = new List<DiskInfo>();
        foreach (int n in numbers)
        {
            using var h = Win32.OpenForQuery($@"\\.\PhysicalDrive{n}");
            if (h.IsInvalid)
                continue;
            var (model, serial, bus, removable) = DiskQuery.Describe(h);
            byte[]? geo = Win32.Ioctl(h, Win32.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, default, 256);
            long size = geo is { Length: >= 32 } ? BinaryPrimitives.ReadInt64LittleEndian(geo.AsSpan(24)) : 0;
            int sector = geo is { Length: >= 24 } ? BinaryPrimitives.ReadInt32LittleEndian(geo.AsSpan(20)) : 512;
            byte[]? layout = Win32.Ioctl(h, Win32.IOCTL_DISK_GET_DRIVE_LAYOUT_EX, default, 8192);
            list.Add(new DiskInfo(n, model, serial, bus, removable, size, sector, DiskQuery.Flag(h, 7), DiskQuery.Flag(h, 8), DiskQuery.HealthOf(h), system.Contains(n), layout is null ? "" : Convert.ToHexStringLower(SHA256.HashData(layout)), [.. volumes.Where(v => v.Disks.Contains(n))]));
        }

        return list;
    }
}

internal static class DiskQuery
{
    public static BusType? BusOf(int disk)
    {
        using var h = Win32.OpenForQuery($@"\\.\PhysicalDrive{disk}");
        if (h.IsInvalid)
            return null;
        byte[]? d = Property(h, 0);
        return d is { Length: >= 32 } ? (BusType)BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(28)) : null;
    }

    static byte[]? Property(Microsoft.Win32.SafeHandles.SafeFileHandle h, int id)
    {
        Span<byte> q = stackalloc byte[12];
        q.Clear();
        BinaryPrimitives.WriteInt32LittleEndian(q, id); // PropertyId, QueryType = 0(표준)
        return Win32.Ioctl(h, Win32.IOCTL_STORAGE_QUERY_PROPERTY, q, 1024);
    }

    /// <summary>7 = 탐색 지연 있음, 8 = TRIM 지원. 응답이 없으면 모름(null).</summary>
    public static bool? Flag(Microsoft.Win32.SafeHandles.SafeFileHandle h, int id) => Property(h, id) is { Length: >= 9 } d ? d[8] != 0 : null;
    public static Health HealthOf(Microsoft.Win32.SafeHandles.SafeFileHandle h) => Win32.Ioctl(h, Win32.IOCTL_STORAGE_PREDICT_FAILURE, default, 516) is { Length: >= 4 } p ? BinaryPrimitives.ReadInt32LittleEndian(p) == 0 ? Health.Good : Health.Warning : Health.Unknown;
    public static (string Model, string Serial, BusType Bus, bool Removable) Describe(Microsoft.Win32.SafeHandles.SafeFileHandle h)
    {
        byte[]? d = Property(h, 0);
        if (d is not { Length: >= 32 })
            return (DiskInfo.NoModel, "", BusType.Unknown, false);
        string At(int offsetField)
        {
            int o = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(offsetField));
            if (o <= 0 || o >= d.Length)
                return "";
            int e = Array.IndexOf(d, (byte)0, o);
            return Clean(Encoding.ASCII.GetString(d, o, (e < 0 ? d.Length : e) - o));
        }

        string model = $"{At(12)} {At(16)}".Trim();
        return (model.Length == 0 ? "이름 없는 장치" : model, At(24), (BusType)BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(28)), d[10] != 0);
    }

    static string Clean(string s) => new string([.. s.Select(c => c is < ' ' or > '~' ? ' ' : c)]).Trim();
    public static List<VolumeInfo> Volumes()
    {
        var list = new List<VolumeInfo>();
        var name = new StringBuilder(260);
        IntPtr f = Win32.FindFirstVolumeW(name, name.Capacity);
        if (f == new IntPtr(-1))
            return list;
        try
        {
            do
            {
                string guid = name.ToString();
                using var h = Win32.OpenForQuery(guid.TrimEnd('\\'));
                if (h.IsInvalid)
                    continue;
                byte[]? ext = Win32.Ioctl(h, Win32.IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, default, 1024);
                if (ext is not { Length: >= 32 })
                    continue;
                var disks = new SortedSet<int>();
                long size = 0;
                for (int i = 0, n = BinaryPrimitives.ReadInt32LittleEndian(ext); i < n && 8 + (i + 1) * 24 <= ext.Length; i++)
                {
                    disks.Add(BinaryPrimitives.ReadInt32LittleEndian(ext.AsSpan(8 + i * 24)));
                    size += BinaryPrimitives.ReadInt64LittleEndian(ext.AsSpan(8 + i * 24 + 16));
                }

                var names = new char[1024];
                string? letter = null;
                if (Win32.GetVolumePathNamesForVolumeNameW(guid, names, names.Length, out int len) && len > 1)
                    letter = new string(names, 0, len).Split('\0', StringSplitOptions.RemoveEmptyEntries).OrderBy(p => p.Length).FirstOrDefault();
                var label = new StringBuilder(64);
                var fs = new StringBuilder(64);
                bool locked = false;
                bool ok = Win32.GetVolumeInformationW(guid, label, label.Capacity, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, fs, fs.Capacity);
                if (!ok)
                    locked = Marshal.GetLastWin32Error() == unchecked((int)0x80310000); // FVE_E_LOCKED_VOLUME
                Win32.GetDiskFreeSpaceExW(guid, out _, out _, out long free);
                list.Add(new VolumeInfo(guid, letter, ok ? label.ToString() : null, ok ? fs.ToString() : null, size, free, locked, [.. disks]));
            }
            while (Win32.FindNextVolumeW(f, name, name.Capacity));
        }
        finally
        {
            Win32.FindVolumeClose(f);
        }

        return list;
    }
}
