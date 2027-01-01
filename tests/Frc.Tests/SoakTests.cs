#if SYNTHETIC_ONLY
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Store;
using System.Diagnostics;
using System.Windows.Input;
using System.Runtime.InteropServices;

namespace HackNyang.Frc.Tests;

[Collection("ui")]
public class SoakTests
{
    [DllImport("kernel32.dll")]
    static extern bool GetProcessIoCounters(IntPtr h, [Out] ulong[] counters);

    [EngineFact]
    public Task Navigation() => Ui0.Run(async () =>
    {
        var output = Environment.GetEnvironmentVariable("FRC_TIMINGS") ?? throw new InvalidOperationException();
        int seconds = int.Parse(Environment.GetEnvironmentVariable("FRC_DURATION")!);
        using var log = new StreamWriter(new FileStream(output, FileMode.CreateNew)) { AutoFlush = true };
        log.WriteLine("utc,n,event,ms,queries,private,rss,handles,cpu_ms,read,write,engine_cpu_ms,engine_read,engine_write,engine_peak,disk");
        using var me = Process.GetCurrentProcess();
        var bytes = new ulong[6];
        foreach (int n in new[] { 1000, 10000, 100000 })
        {
            using var t = new Temp();
            var s = Ui0.Open(t, w: 1366, h: 768);
            long disk = 0;
            void Record(string what, double ms = 0, bool size = false)
            {
                me.Refresh();
                if (size) disk = Directory.EnumerateFiles(t.Path, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                GetProcessIoCounters(me.Handle, bytes);
#if BASELINE
                long queries = -1, cpu = -1, read = -1, write = -1, peak = -1;
#else
                long queries = Native.Sqlite.Queries, cpu = EngineProcess.CpuTicks / 10000, read = EngineProcess.BytesIn,
                    write = EngineProcess.BytesOut, peak = EngineProcess.PeakBytes;
#endif
                log.WriteLine(FormattableString.Invariant($"{DateTime.UtcNow:O},{n},{what},{ms:F3},{queries},{me.PrivateMemorySize64},{me.WorkingSet64},{me.HandleCount},{me.TotalProcessorTime.TotalMilliseconds:F0},{bytes[3]},{bytes[4]},{cpu},{read},{write},{peak},{disk}"));
            }

            var photo = LearnPage.Photo(0);
            var img = t["photos.img"];
            using (var f = File.Create(img))
            {
                f.Write(photo);
                f.SetLength(8 << 20);
            }
            File.SetAttributes(img, FileAttributes.ReadOnly);
            s.Host.ImagePath = img;
            Record("before");
            var job = await Task.Run(() => RecoveryJob.Create(Lab.Engines, s.Host.Locator, s.Host.Devices,
                t["job"], JobPlan.ForImage(img, Situation.Deleted, [FileKind.Photo])));
            s.Host.Attach(job);
            await Task.Run(() =>
            {
                job.Store.Add(Enumerable.Range(0, n).Select(i => (new Candidate
                {
                    Name = i < 32 ? $"여행{i:D3}.jpg" : $"사진{i:D6}.xyz", Engine = Engine.Tsk, Kind = FileKind.Photo,
                    NameState = NameState.Guessed, Deleted = true, State = CheckState.CannotCheck,
                    Folder = $"여름/{i / 1000}", Size = i < 32 ? photo.Length : i, Start = i < 32 ? 0 : -1
                }, (IReadOnlyList<Extent>)(i < 32 ? new Extent[] { new(0, photo.Length) } : []))));
                job.Store.Set("quick", "x");
            });
            Record("loaded", size: true);
            var clock = Stopwatch.StartNew();
            var page = new ResultPage(s);
            s.Go(page);
            await Ui0.Until(() => page.Rows.Count == n, "목록", 120);
            await Ui0.Idle();
            Record("first", clock.Elapsed.TotalMilliseconds);
            await Ui0.Click(s, "AsTable");
            var photos = job.View.Many(job.View.Ids(new Filter { Text = "여행" }));
            Assert.Equal(32, photos.Count);
            for (int i = 0; i < 24; i++)
            {
                clock.Restart();
                var result = await Task.Run(() => job.Queries.Ids(new Filter { Text = i % 2 == 0 ? "여행" : "사진" }));
                Assert.Equal(i % 2 == 0 ? 32 : n - 32, result.Length);
                Record("filter", clock.Elapsed.TotalMilliseconds);
                clock.Restart();
                var row = page.Rows[(i * 7319 + 99) % n];
                page.Table.ScrollIntoView(row);
                s.UpdateLayout();
                await Ui0.Idle();
                Record("scroll", clock.Elapsed.TotalMilliseconds);
                clock.Restart();
                Assert.NotNull(await job.Thumbs.GetAsync(photos[i], 360, 0, 1, default));
                Record("preview", clock.Elapsed.TotalMilliseconds);
            }
            var run = Stopwatch.StartNew();
            int loops = 0;
            var duration = n == 100000 ? seconds : 0;
            Record("start", size: true);
            do
            {
                var c = photos[loops % photos.Count];
                clock.Restart();
                var look = new LookPage(s, page, c);
                s.Go(look);
                await Ui0.Idle();
                Assert.NotNull(await job.Thumbs.GetAsync(c, 800, 0, 1, default));
                look.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, System.Windows.PresentationSource.FromVisual(look)!,
                    0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
                await Ui0.Idle();
                Assert.Same(page, s.Current);
                Record("back", clock.Elapsed.TotalMilliseconds, loops++ % 10 == 0);
                if (duration > 0) await Task.Delay(5000);
            } while (loops < (duration > 0 ? 100 : 10) || run.Elapsed.TotalSeconds < duration);
            Record("finish", run.Elapsed.TotalMilliseconds, true);
            s.Go(new HomePage(s));
            for (int i = 0; i < 5; i++)
            {
                var deep = job.DeepAsync([FileKind.Photo]);
                await Task.Delay(40);
                Assert.False(deep.IsCompleted);
                clock.Restart();
                job.StopSearch();
                double signal = clock.Elapsed.TotalMilliseconds;
                CarveEnd end;
                try { end = (await deep).End; }
                catch (OperationCanceledException)
                {
                    Record("cancelException", clock.Elapsed.TotalMilliseconds);
                    end = CarveEnd.Cancelled;
                }
                Record("stopped", clock.Elapsed.TotalMilliseconds);
                Record("signal", signal);
                Assert.Equal(CarveEnd.Cancelled, end);
                Assert.Equal(JobPhase.Idle, job.Phase);
            }
            await s.ReleaseJob();
            s.Close();
            await Ui0.Idle();
            await Task.Delay(300);
            Record("closed", size: true);
        }
    });
}
#endif
