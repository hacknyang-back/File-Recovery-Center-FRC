using System.Diagnostics;
using HackNyang.Frc.Safety;
using Microsoft.Win32.SafeHandles;

[assembly: Xunit.CollectionBehavior(MaxParallelThreads = 2)]
namespace HackNyang.Frc.Tests;
/// <summary>시험마다 새 폴더. 시험 폴더 위치는 FRC_TEST_ROOT로 바꿀 수 있고, 없으면 임시 폴더를 쓴다.</summary>
public sealed class Temp : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(Environment.GetEnvironmentVariable("FRC_TEST_ROOT") ?? System.IO.Path.GetTempPath(), "frc-" + Guid.NewGuid().ToString("N")[..10]);

    public Temp() => Directory.CreateDirectory(Path);
    public string this[string name] => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(Path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>관리자 권한 없이 만들 수 있는 폴더 링크(정션).</summary>
    public static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new IOException(p.StandardError.ReadToEnd());
    }
}

/// <summary>정해 준 답을 돌려주는 가짜 저장장치. 진짜 USB 없이 같은 디스크 상황을 만든다.</summary>
public sealed class FakeLocator(Func<string, Place> answer) : IDiskLocator
{
    public Place Locate(string path) => answer(System.IO.Path.GetFullPath(path));
    public Place Locate(SafeFileHandle handle) => answer(Safety.DiskLocator.Strip(Native.Win32.FinalPath(handle, guid: false) ?? throw new IOException()));
    public static Place On(int disk, string path = @"X:\", string fs = "NTFS") => new(PlaceKind.Physical, [disk], path, fs);
}

public sealed class FakeDevices(params DiskInfo[] disks) : IDeviceCatalog
{
    public List<DiskInfo> Disks { get; } = [.. disks];

    public IReadOnlyList<DiskInfo> List() => Disks;
    public static DiskInfo Usb(int number, string serial = "S1", string layout = "L1") => new(number, "시험 USB", serial, BusType.Usb, true, 8_000_000_000, 512, false, false, Health.Unknown, false, layout, []);
}
