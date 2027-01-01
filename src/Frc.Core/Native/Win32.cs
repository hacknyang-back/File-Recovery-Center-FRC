using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HackNyang.Frc.Native;
/// <summary>Windows 함수 선언. 원본 장치를 쓰기 권한으로 여는 길은 이 파일 어디에도 두지 않는다.</summary>
internal static class Win32
{
    const string K = "kernel32.dll", A = "advapi32.dll";
    public const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000, FILE_READ_ATTRIBUTES = 0x80, DELETE = 0x10000;
    public const uint SHARE_READ = 1, SHARE_WRITE = 2, SHARE_DELETE = 4;
    public const uint CREATE_NEW = 1, OPEN_EXISTING = 3;
    public const uint FLAG_BACKUP = 0x02000000, FLAG_REPARSE = 0x00200000, FLAG_SEQUENTIAL = 0x08000000, FLAG_NO_BUFFERING = 0x20000000;
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern unsafe bool DeviceIoControl(SafeFileHandle h, uint code, void* input, int inputSize, void* output, int outputSize, out int returned, IntPtr overlapped);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder path, int size, int flags);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeInformationByHandleW(SafeFileHandle h, StringBuilder? label, int labelSize, out uint serial, out uint maxComponent, out uint flags, StringBuilder fs, int fsSize);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumeInformationW(string root, StringBuilder? label, int labelSize, IntPtr serial, IntPtr maxComponent, IntPtr flags, StringBuilder fs, int fsSize);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr FindFirstVolumeW(StringBuilder name, int size);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FindNextVolumeW(IntPtr h, StringBuilder name, int size);
    [DllImport(K)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FindVolumeClose(IntPtr h);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumePathNamesForVolumeNameW(string volume, [Out] char[] names, int size, out int needed);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetDiskFreeSpaceExW(string path, out long freeToCaller, out long total, out long free);
    // FILETIME consists of two DWORDs. Using 8-byte alignment shifts the file ID and link count.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct ByHandleInfo
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetFileInformationByHandle(SafeFileHandle h, out ByHandleInfo info);
    /// <summary>링크를 모두 푼 실제 경로. 볼륨 이름은 GUID로 받는다. 네트워크처럼 GUID가 없으면 null.</summary>
    public static string? FinalPath(SafeFileHandle h, bool guid)
    {
        var sb = new StringBuilder(1024);
        int n = GetFinalPathNameByHandleW(h, sb, sb.Capacity, guid ? 1 : 0);
        if (n > sb.Capacity)
        {
            sb.EnsureCapacity(n + 1);
            n = GetFinalPathNameByHandleW(h, sb, sb.Capacity, guid ? 1 : 0);
        }

        return n == 0 ? null : sb.ToString();
    }

    public static string? FileSystemOf(SafeFileHandle h)
    {
        var fs = new StringBuilder(64);
        return GetVolumeInformationByHandleW(h, null, 0, out _, out _, out _, fs, fs.Capacity) ? fs.ToString() : null;
    }

    public static Win32Exception Last(string what)
    {
        int e = Marshal.GetLastWin32Error();
        return new Win32Exception(e, $"{what} (Windows 오류 {e}: {new Win32Exception(e).Message})");
    }

    // ── 저장장치 조회 (모두 FILE_ANY_ACCESS라 권한 0으로 연 핸들에서 된다. 섹터를 읽지 않는다) ──
    public const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    public const uint IOCTL_STORAGE_PREDICT_FAILURE = 0x002D1100;
    public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;
    public const uint IOCTL_DISK_GET_DRIVE_LAYOUT_EX = 0x00070050;
    public const int FILE_DEVICE_DISK = 7;
    public const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
    public const uint FSCTL_ALLOW_EXTENDED_DASD_IO = 0x00090083;
    public static SafeFileHandle OpenForQuery(string device) => CreateFileW(device, 0, SHARE_READ | SHARE_WRITE | SHARE_DELETE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
    public static unsafe byte[]? Ioctl(SafeFileHandle h, uint code, ReadOnlySpan<byte> input, int outSize = 4096)
    {
        for (; ; outSize *= 4)
        {
            var buf = new byte[outSize];
            fixed (byte* pi = input)
            fixed (byte* po = buf)
            {
                if (DeviceIoControl(h, code, pi, input.Length, po, buf.Length, out int n, IntPtr.Zero))
                    return buf[..n];
                int e = Marshal.GetLastWin32Error();
                if ((e == 234 || e == 122) && outSize < 1 << 20)
                    continue; // 자리가 모자라면 넓혀서 다시
                return null;
            }
        }
    }

    // ── 프로세스와 작업 개체 ──
    [StructLayout(LayoutKind.Sequential)]
    public struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int Inherit;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct StartupInfoEx
    {
        public int cb;
        public IntPtr r1, desktop, title;
        public int x, y, xs, ys, xc, yc, fill, flags;
        public short show, r2;
        public IntPtr r3;
        public IntPtr hIn, hOut, hErr;
        public IntPtr attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInfo
    {
        public IntPtr hProcess, hThread;
        public int pid, tid;
    }

    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes sa, int size);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetHandleInformation(SafeHandle h, int mask, int flags);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr prev, IntPtr ret);
    [DllImport(K)]
    public static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport(A, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string app, StringBuilder cmd, IntPtr pa, IntPtr ta, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, IntPtr env, string cwd, ref StartupInfoEx si, out ProcessInfo pi);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr h);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetExitCodeProcess(SafeProcessHandle h, out uint code);
    [DllImport(K)]
    public static extern uint SetErrorMode(uint mode);
    [DllImport(K, CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateJobObjectW(IntPtr sa, string? name);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetInformationJobObject(SafeFileHandle job, int cls, ref ExtendedLimit info, int size);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetInformationJobObject(SafeFileHandle job, int cls, ref uint info, int size);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryInformationJobObject(SafeFileHandle job, int cls, out ExtendedLimit info, int size, IntPtr ret);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryInformationJobObject(SafeFileHandle job, int cls, out Accounting info, int size, IntPtr ret);
    [DllImport(K, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [StructLayout(LayoutKind.Sequential)]
    public struct IoCounters
    {
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BasicLimit
    {
        public long PerProcessTime, PerJobTime;
        public uint Flags;
        public UIntPtr MinWs, MaxWs;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Accounting
    {
        public long User, Kernel, PeriodUser, PeriodKernel;
        public uint PageFaults, Total, Active, Terminated;
        public IoCounters Io;
    }

    // ── 토큰과 무결성 수준 ──
    [DllImport(A, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);
    [DllImport(K)]
    public static extern IntPtr GetCurrentProcess();
    [DllImport(A, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CreateRestrictedToken(SafeAccessTokenHandle token, uint flags, int disable, IntPtr sids, int deletePriv, IntPtr priv, int restrict, IntPtr restrictSids, out SafeAccessTokenHandle result);
    [StructLayout(LayoutKind.Sequential)]
    public struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [DllImport(A, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetTokenInformation(SafeAccessTokenHandle token, int cls, ref SidAndAttributes info, int size);
    [DllImport(A, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ConvertStringSidToSidW(string text, out IntPtr sid);
    [DllImport(A, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, int rev, out IntPtr sd, IntPtr size);
    [DllImport(A, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetSecurityDescriptorSacl(IntPtr sd, [MarshalAs(UnmanagedType.Bool)] out bool present, out IntPtr acl, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);
    [DllImport(A, CharSet = CharSet.Unicode)]
    public static extern int SetNamedSecurityInfoW(string name, int type, uint info, IntPtr owner, IntPtr group, IntPtr dacl, IntPtr sacl);
    [DllImport(K)]
    public static extern IntPtr LocalFree(IntPtr p);
    // ── 절전 막기 ──
    [DllImport(K)]
    public static extern uint SetThreadExecutionState(uint flags);
}
