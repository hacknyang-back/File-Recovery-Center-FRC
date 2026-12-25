using System.Diagnostics;
using System.Windows.Controls;
using HackNyang.Frc.App;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.Tests;
/// <summary>
/// 진짜 USB로 처음 켰을 때(2026-12-25) 드러난 일. 잠들어 있던 다른 외장하드가 깨어나는 7초 동안 장치 화면이 멈췄다.
/// 물어보면 1초 뒤에야 대답하는 가짜 목록으로 되풀이한다.
/// </summary>
[Collection("ui")]
public class SleepingDiskTests
{
    sealed class Sleepy(IReadOnlyList<DiskInfo> disks, int ms) : IDeviceCatalog
    {
        public int Lists, OnUi;
        public List<int> Asked { get; } = [];

        public IReadOnlyList<DiskInfo> List()
        {
            Interlocked.Increment(ref Lists);
            if (System.Windows.Application.Current?.Dispatcher.CheckAccess() == true)
                Interlocked.Increment(ref OnUi);
            Thread.Sleep(ms);
            return disks;
        }

        public IReadOnlyList<DiskInfo> Only(IReadOnlyCollection<int> numbers)
        {
            lock (Asked)
                Asked.AddRange(numbers);
            return [.. disks.Where(d => numbers.Contains(d.Number))];
        }
    }

    static (Shell S, Sleepy D) Open(Temp t, int ms)
    {
        var d = new Sleepy([Fakes.System(), .. Fakes.Several], ms);
        var locator = new FakeLocator(p => FakeLocator.On(new[] { Fakes.System() }.Concat(Fakes.Several).First(x => x.Volumes.Any(v => v.Letter == Path.GetPathRoot(p)!.ToUpperInvariant())).Number, p));
        var s = new Shell(new AppHost(Lab.Engines, locator, d, new Settings { FilePath = t["settings.json"], WorkRoot = t["works"] }, t["none.exe"]))
        {
            WindowStartupLocation = System.Windows.WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = 1280,
            Height = 800
        };
        s.Show();
        return (s, d);
    }

    [Fact]
    public Task 장치가_늦게_대답해도_화면은_멈추지_않고_찾는_중이라고_알린다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var (s, d) = Open(t, 1000);
        var c = Stopwatch.StartNew();
        await Ui0.Click(s, "SituationDeleted");
        Assert.True(c.ElapsedMilliseconds < 900, $"화면이 {c.ElapsedMilliseconds}ms 멈춤");
        Assert.Contains("장치를 찾는 중", Ui0.Words(s));
        Assert.DoesNotContain("연결된 외부 장치가 없습니다", Ui0.Words(s));
        await Ui0.Listed(s);
        Assert.DoesNotContain("장치를 찾는 중", Ui0.Words(s));
        Assert.Equal(0, d.OnUi);
        // 새로 고침을 잇달아 눌러도 줄이 두 번 나오지 않는다
        int rows = Ui0.All<RadioButton>(s).Count();
        await Ui0.Click(s, "Refresh");
        await Ui0.Click(s, "Refresh");
        await Ui0.Listed(s);
        await Task.Delay(1500);
        Assert.Equal(rows, Ui0.All<RadioButton>(s).Count());
    });

    [Fact]
    public Task 작업_폴더를_고르는_화면도_멈추지_않는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var (s, d) = Open(t, 1000);
        s.Host.Situation = Situation.Deleted;
        s.Host.Disk = Fakes.Card();
        s.Host.Volume = s.Host.Disk.Volumes[0];
        var c = Stopwatch.StartNew();
        s.Go(new MethodPage(s));
        await Ui0.Idle();
        Assert.True(c.ElapsedMilliseconds < 900, $"화면이 {c.ElapsedMilliseconds}ms 멈춤");
        Assert.False(Ui0.Find(s, "Start")!.IsEnabled);
        Assert.Contains("확인하는 중", Ui0.Words(s));
        await Ui0.Until(() => Ui0.Find(s, "Start")!.IsEnabled, "작업 폴더", 10);
        Assert.Contains(t["works"], Ui0.Words(s));
        Assert.Equal(0, d.OnUi);
    });

    [Fact]
    public void 저장할_곳을_확인할_때는_그_디스크에만_묻는다()
    {
        var d = new Sleepy([Fakes.System(), .. Fakes.Several], 0);
        var guard = new WriteGuard(new FakeLocator(p => FakeLocator.On(p.StartsWith('C') ? 0 : 3, p)), d, SourceRef.Device(Fakes.Card(), "Q:\\"));
        Assert.True(guard.Check(@"C:\x").Ok);
        Assert.Equal(Deny.SameDisk, guard.Check(@"Q:\x").Deny);
        Assert.Equal(0, d.Lists); // 상관없는 디스크를 깨우지 않는다
        Assert.Equal([0, 3], d.Asked);
    }

    [Fact]
    public void 한_디스크에만_물어도_전체_목록과_같은_장치로_알아본다()
    {
        IDeviceCatalog c = new DeviceCatalog();
        var all = c.List().Single(d => d.IsSystem);
        var one = Assert.Single(c.Only([all.Number]));
        Assert.Equal(all.BlockKey, one.BlockKey);
        Assert.Equal(all.Fingerprint, one.Fingerprint);
        Assert.True(one.Identified);
        Assert.Empty(c.Only([63]));
    }
}
