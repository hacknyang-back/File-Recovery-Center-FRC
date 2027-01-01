using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App;
/// <summary>화면이 함께 쓰는 것들. 시험에서는 가짜 장치 목록을 넣는다.</summary>
public sealed class AppHost(EngineCatalog engines, IDiskLocator locator, IDeviceCatalog devices, Settings settings, string readerExe)
{
    public EngineCatalog Engines => engines;
    public IDiskLocator Locator => locator;
    public IDeviceCatalog Devices => devices;
    public Settings Settings => settings;
    public string ReaderExe => readerExe;
    // ── 지금 고르고 있는 것 ──
    public Situation Situation { get; set; } = Situation.NotSure;
    public DiskInfo? Disk { get; set; }
    public VolumeInfo? Volume { get; set; }
    public string? ImagePath { get; set; }
    public Method Method { get; set; }
    public HashSet<FileKind> Kinds { get; } = [.. Enum.GetValues<FileKind>()];
    public RecoveryJob? Job { get; set; }

    public SourceRef Source() => ImagePath is { } i ? SourceRef.Image(i, null) : SourceRef.Device(Disk ?? throw new InvalidOperationException("장치를 고르지 않았습니다."), Volume?.Letter);
    public WriteGuard Guard() => new(locator, devices, Source());
    public long SourceLength => ImagePath is { } i ? new FileInfo(i).Length : Volume?.Size ?? Disk?.Size ?? 0;

    public JobPlan Plan() => ImagePath is { } i ? JobPlan.ForImage(i, Situation, [.. Kinds]) : JobPlan.ForDevice(Disk!, Volume, Situation, Method, [.. Kinds]);
    public string SourceName => ImagePath is { } i ? Path.GetFileName(i) : Disk is { } d ? DeviceText.Name(d, Volume) : "";

    public IEnumerable<string> Shelves()
    {
        var roots = new List<string>(settings.WorkRoots);
        if (settings.WorkRoot is { } w)
            roots.Add(w);
        return roots.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public void Remember(string root)
    {
        if (!settings.WorkRoots.Contains(root, StringComparer.OrdinalIgnoreCase))
        {
            settings.WorkRoots.Add(root);
            settings.Save();
        }
    }

    /// <summary>작업을 여는 동안에는 원본과 같은 디스크에 설정도 쓰지 않는다.</summary>
    public void Attach(RecoveryJob? job)
    {
        Job = job;
        settings.MayWrite = f => Job is { } active ? active.Ws.Guard.Check(f).Ok :
            Disk is null && ImagePath is null || Guard().Check(f).Ok;
    }
}
