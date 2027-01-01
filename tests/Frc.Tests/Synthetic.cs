#if SYNTHETIC_ONLY
using HackNyang.Frc.Safety;
using Microsoft.Win32.SafeHandles;

namespace HackNyang.Frc.Tests;

// Test assembly only. Never compile these providers into the application.
sealed class DiskLocator : IDiskLocator
{
    public Place Locate(string path) => FakeLocator.On(0, Path.GetFullPath(path));
    public Place Locate(SafeFileHandle h) => Locate(Safety.DiskLocator.Strip(Native.Win32.FinalPath(h, false) ?? throw new IOException()));
}

sealed class DeviceCatalog : IDeviceCatalog
{
    public IReadOnlyList<DiskInfo> List() => throw new InvalidOperationException("No real devices in synthetic tests");
    public Jobs.SourceReader OpenVolume(char letter, long length, int sector) => throw new InvalidOperationException();
}
#endif
