using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HackNyang.Frc.App;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.Tests;

[CollectionDefinition("ui")]
public class UiCollection;
/// <summary>화면 시험. 창은 화면 밖에 두고 앞으로 나오지 않게 하며, 마우스와 키보드는 건드리지 않는다. 누르기는 접근성 기능으로 한다.</summary>
static class Ui0
{
    static readonly Lazy<Dispatcher> Lazy = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new Thread(() =>
        {
            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown
            };
            Look.Apply(app, ThemeChoice.Light);
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = "ui-tests"
        };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    });
    public static Task Run(Func<Task> f) => Lazy.Value.InvokeAsync(async () =>
    {
        try
        {
            await f();
        }
        finally
        {
            foreach (Window w in Application.Current.Windows)
                if (w is Shell s)
                {
                    await s.ReleaseJob();
                    s.Close();
                }
        }
    }).Task.Unwrap();
    /// <summary>가짜 장치 목록으로 만든 창. C: 하나만 진짜 경로를 쓰고, 나머지 드라이브는 이름뿐이다.</summary>
    public static Shell Open(Temp t, IReadOnlyList<DiskInfo>? extra = null, double w = 1280, double h = 800, Func<string, bool>? unwritable = null)
    {
        var devices = new FakeDevices([Fakes.System(), .. extra ?? []]);
        var locator = new FakeLocator(p =>
        {
            string root = Path.GetPathRoot(p)!.ToUpperInvariant();
            var d = devices.Disks.FirstOrDefault(d => d.Volumes.Any(v => v.Letter == root));
            return d is null || unwritable?.Invoke(p) == true ? new Place(PlaceKind.Unknown, [], p, null) : FakeLocator.On(d.Number, p, d.Volumes.First(v => v.Letter == root).FileSystem ?? "NTFS");
        });
        var s = new Settings
        {
            FilePath = t["settings.json"],
            WorkRoot = t["works"]
        };
        var shell = new Shell(new AppHost(Lab.Engines, locator, devices, s, t["none.exe"]))
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000,
            Top = -32000,
            ShowActivated = false,
            ShowInTaskbar = false,
            Width = w,
            Height = h
        };
        shell.Show();
        return shell;
    }

    /// <summary>장치 화면은 목록을 뒤에서 물으므로 줄이 나올 때까지 기다린다.</summary>
    public static Task Listed(Shell s) => Until(() => All<RadioButton>(s).Any(), "장치 목록");
    public static async Task Idle() => await Dispatcher.CurrentDispatcher.InvokeAsync(() =>
    {
    }, DispatcherPriority.ContextIdle);
    public static async Task Until(Func<bool> ok, string what, int seconds = 60)
    {
        for (int i = 0; i < seconds * 20; i++)
        {
            if (ok())
            {
                await Idle();
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("기다리던 일이 일어나지 않음: " + what);
    }

    public static IEnumerable<T> All<T>(DependencyObject o)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c is T t)
                yield return t;
            foreach (var d in All<T>(c))
                yield return d;
        }
    }

    public static FrameworkElement? Find(Shell s, string id) => All<FrameworkElement>(s).FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id && e.IsVisible);
    public static async Task Click(Shell s, string id)
    {
        await Until(() => Find(s, id) is { IsEnabled: true }, "단추 " + id);
        var p = UIElementAutomationPeer.CreatePeerForElement(Find(s, id)!);
        if (p.GetPattern(PatternInterface.Invoke) is IInvokeProvider i)
            i.Invoke();
        else
            ((IToggleProvider)p.GetPattern(PatternInterface.Toggle)).Toggle();
        await Idle();
        await Idle();
    }

    /// <summary>화면에서 아무도 잡지 않은 예외를 모은다. 진짜 프로그램에서는 "예상하지 못한 문제" 창이 된다.</summary>
    public static async Task<List<Exception>> Unhandled(Func<Task> f)
    {
        var all = new List<Exception>();
        void On(object _, DispatcherUnhandledExceptionEventArgs e)
        {
            all.Add(e.Exception);
            e.Handled = true;
        }

        Application.Current.DispatcherUnhandledException += On;
        try
        {
            await f();
        }
        finally
        {
            Application.Current.DispatcherUnhandledException -= On;
        }

        return all;
    }

    public static string Words(DependencyObject o) => string.Join("\n", All<TextBlock>(o).Where(t => t.IsVisible).Select(t => t.Text));
    public static void Key(UIElement e, System.Windows.Input.Key k) => e.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(e)!, 0, k) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
    public static async Task Shot(Shell s, string path)
    {
        await Idle();
        s.UpdateLayout();
        await Idle();
        var v = (FrameworkElement)VisualTreeHelper.GetChild(s, 0);
        var b = new RenderTargetBitmap((int)(v.ActualWidth * 1.5), (int)(v.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        b.Render(v);
        var e = new PngBitmapEncoder();
        e.Frames.Add(BitmapFrame.Create(b));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = File.Create(path);
        e.Save(f);
    }
}

static class Fakes
{
    static VolumeInfo V(string l, string fs, long size, long free, int disk) => new(@"\\?\Volume{" + l + "}", l + @":\", null, fs, size, free, false, [disk]);
    public static DiskInfo System() => new(0, "시험 SSD 1TB", "S0", BusType.Nvme, false, 1L << 40, 512, false, true, Health.Good, true, "L0", [V("C", "NTFS", 1L << 40, 350L << 30, 0)]);
    public static DiskInfo Card(Health h = Health.Unknown) => new(3, "SanDisk Extreme", "S3", BusType.Usb, true, 128L << 30, 512, null, null, h, false, "L3", [V("Q", "exFAT", 119L << 30, 20L << 30, 3)]);
    public static DiskInfo UsbSsd() => new(4, "Samsung T7", "S4", BusType.Usb, false, 1000L << 30, 512, false, true, Health.Good, false, "L4", [V("R", "NTFS", 931L << 30, 400L << 30, 4)]);
    public static DiskInfo Second() => new(1, "WD Blue", "S1", BusType.Sata, false, 2000L << 30, 512, true, false, Health.Good, false, "L1", [V("P", "NTFS", 1863L << 30, 900L << 30, 1)]);
    public static DiskInfo[] Several => [Second(), Card(), UsbSsd()];
}
