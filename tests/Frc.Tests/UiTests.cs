using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using HackNyang.Frc.App;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

[Collection("ui")]
public class UiTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public Task 상황과_장치와_방식을_고르면_막을_것은_막고_알맞은_방식을_권한다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t, Fakes.Several);
        await Ui0.Idle();
        Assert.IsType<HomePage>(s.Current);
        Assert.Contains("새 파일을 저장하지 마세요", Ui0.Words(s));
        await Ui0.Click(s, "SituationFormatted");
        Assert.IsType<DevicePage>(s.Current);
        await Ui0.Listed(s);
        var radios = Ui0.All<RadioButton>(s).ToList();
        var card = radios.First(r => AutomationPeerName(r).Contains("SanDisk"));
        Assert.True(card.IsEnabled);
        Assert.False(Ui0.Find(s, "Next")!.IsEnabled);
        foreach (var e in Ui0.All<Expander>(s))
            e.IsExpanded = true;
        await Ui0.Idle();
        var system = Ui0.All<RadioButton>(s).First(r => AutomationPeerName(r).Contains("시험 SSD"));
        Assert.False(system.IsEnabled); // Windows 디스크는 고를 수 없다
        card.IsChecked = true;
        await Ui0.Click(s, "Next");
        Assert.IsType<MethodPage>(s.Current);
        Assert.Equal(Method.Preserve, s.Host.Method);
        Assert.Contains("원본과 다른 디스크", Ui0.Words(s));
    });
    static string AutomationPeerName(UIElement e) => UIElementAutomationPeer.CreatePeerForElement(e).GetName();
    [Fact]
    public Task SSD와_고장_의심_장치는_먼저_묻고_고장이면_검색으로_가지_않는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t, [Fakes.Card(Health.Warning), Fakes.UsbSsd()]);
        await Ui0.Click(s, "SituationDeleted");
        await Ui0.Listed(s);
        Ui0.All<RadioButton>(s).First(r => AutomationPeerName(r).Contains("T7")).IsChecked = true;
        await Ui0.Click(s, "Next");
        Assert.True(s.DialogOpen);
        Assert.Contains("TRIM", Ui0.Words(s));
        await Ui0.Click(s, "Dialog1");
        Assert.IsType<DevicePage>(s.Current);
        Ui0.All<RadioButton>(s).First(r => AutomationPeerName(r).Contains("SanDisk")).IsChecked = true;
        await Ui0.Click(s, "Next");
        Assert.Contains("고장이 의심", Ui0.Words(s));
        await Ui0.Click(s, "Dialog2");
        Assert.IsType<HelpPage>(s.Current);
    });
    [EngineFact]
    public Task 연습부터_저장과_정리까지_화면으로_이어진다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t);
        await Ui0.Click(s, "Learn");
        await Ui0.Click(s, "Lesson_practice");
        await Ui0.Click(s, "StartPractice");
        await Ui0.Click(s, "Dialog0");
        await Ui0.Until(() => s.Current is ResultPage, "결과 화면");
        var page = (ResultPage)s.Current;
        var job = s.Host.Job!;
        await Ui0.Until(() => page.Rows.Count == 5, "지운 파일 다섯");
        await Ui0.Until(() => job.CheckingLeft == 0 && job.View.Counts(true) is { Passed: 2, Suspect: 2, Unknown: 1 }, "검사");
        await Ui0.Click(s, "SelectAll");
        await Ui0.Until(() => Ui0.Words(s).Contains("3개 선택"), "전체 선택은 손상 의심을 뺀다");
        await Ui0.Click(s, "Suspects");
        await Ui0.Until(() => Ui0.Words(s).Contains("5개 선택"), "손상 의심 포함");
        await Ui0.Click(s, "Answers");
        Assert.Contains("처음 내용과 완전히 같습니다", Ui0.Words(s));
        await Ui0.Click(s, "Dialog0");
        await Ui0.Click(s, "Recover");
        await Ui0.Until(() => s.Current is SavePage && Ui0.Find(s, "StartSave") is not null, "저장 화면");
        Assert.Contains("2개는 손상 의심", Ui0.Words(s));
        var save = (SavePage)s.Current;
        save.Pick(t["out"]);
        await Ui0.Click(s, "StartSave");
        await Ui0.Until(() => Ui0.Words(s).Contains("저장을 마쳤습니다"), "저장 끝");
        Assert.Contains("보장은 아닙니다", Ui0.Words(s));
        Assert.Equal(7, Directory.GetFiles(t["out"], "*", SearchOption.AllDirectories).Length);
        string folder = job.Ws.Path;
        await Ui0.Click(s, "Finish");
        await Ui0.Until(() => s.DialogOpen, "삭제 확인");
        await Ui0.Click(s, "Dialog0");
        await Ui0.Until(() => s.Current is HomePage, "처음 화면");
        Assert.False(Directory.Exists(folder));
    });
    /// <summary>
    /// 2026-12-26에 GitHub에서 한 번 실패한 100만 개 시험의 기록은 "전체 선택 14,409ms"였다. 고른 것을 적는 큰 쓰기가 도는 동안 화면 스레드가 목록 파일을 직접 읽고 있었다.
    /// 디스크가 3초 동안 대답하지 않게 해 두고 전체 선택을 눌러, 창이 멈추지 않는지 본다.
    /// </summary>
    [Fact]
    public Task 목록_파일을_읽는_디스크가_대답하지_않아도_전체_선택에서_창이_멈추지_않는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        string img = t["x.img"];
        File.WriteAllBytes(img, new byte[1 << 20]);
        var s = Ui0.Open(t);
        var job = await Task.Run(() => RecoveryJob.Create(Lab.Engines, s.Host.Locator, s.Host.Devices, t["w"], JobPlan.ForImage(img, Situation.Deleted, Enum.GetValues<FileKind>())));
        job.Store.Add(Enumerable.Range(0, 3000).Select(i => (new Candidate { Engine = Engine.Tsk, Name = $"사진_{i:0000}.xyz", Kind = FileKind.Photo, NameState = NameState.Guessed, Deleted = true, Size = i + 1, State = CheckState.CannotCheck, Start = -1 }, (IReadOnlyList<Extent>)[])));
        job.Store.Set("quick", "x");
        s.Host.Attach(job);
        var page = new ResultPage(s);
        s.Go(page);
        await Ui0.Until(() => page.Rows.Count == 3000 && Ui0.All<ListBoxItem>(page.TilesBox).Any() | Ui0.All<ListViewItem>(page.Table).Any(), "목록");
        await Ui0.Idle();
        using var watch = new Watch { Stage = "전체 선택" };
        var stalls = new[] { job.View, job.Queries }.Select(v => Task.Factory.StartNew(() => v.Stall(() => Thread.Sleep(3000)), TaskCreationOptions.LongRunning)).ToArray();
        await Task.Delay(100);
        await Ui0.Click(s, "SelectAll");
        await Task.WhenAll(stalls);
        await Ui0.Until(() => Ui0.Words(s).Contains("3,000개 선택") && page.Rows[0].Selected, "전체 선택");
        double worst = watch.Worst();
        Assert.True(worst < 1000, $"{worst:0}ms\n{watch.Log}");
        // 읽는 사이에 사용자가 바꾼 줄은 옛 값으로 되돌아가지 않고, 그 줄의 검사 결과도 빠지지 않는다
        job.Store.SetCheck(page.Rows[0].C.Id, CheckState.PartlyDamaged, "새 결론", "시험", null, false);
        var late = Task.Factory.StartNew(() => job.Queries.Stall(() => Thread.Sleep(600)), TaskCreationOptions.LongRunning);
        await Task.Delay(100);
        var fresh = page.Refill();
        page.Rows[0].Selected = false;
        await late;
        await fresh;
        Assert.False(page.Rows[0].Selected);
        Assert.Equal("새 결론", page.Rows[0].C.Reason);
        // 앞의 큰 쓰기가 끝나기를 기다리는 사이에 한 줄을 더 골라도 마찬가지다
        var write = Task.Factory.StartNew(() => job.Store.Stall(() => Thread.Sleep(600)), TaskCreationOptions.LongRunning);
        await Task.Delay(100);
        page.Rows[1].Selected = false;
        fresh = page.Refill();
        page.Rows[2].Selected = false;
        await write;
        await fresh;
        Assert.Equal([false, false, false, true], Enumerable.Range(0, 4).Select(i => page.Rows[i].Selected));
        Assert.Equal([false, false, false, true], job.Store.Many(page.Rows.Ids[..4]).Select(c => c.Selected));
    });
    /// <summary>
    /// 엔진의 답이 늦게, 그것도 들쭉날쭉하게 올 때. 사람은 그사이에 다른 화면으로 가고, 거르고, 다시 연다.
    /// 어느 때에 무엇이 끝나든 잡지 못한 오류가 없고, 끝난 뒤의 답은 빠를 때와 같아야 한다.
    /// </summary>
    [EngineFact]
    public Task 엔진이_늦게_답해도_화면이_꼬이지_않고_같은_답을_보인다() => Ui0.Run(async () =>
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            using var t = new Temp();
            var r = new Random(seed);
            var gate = new Lock();
            var seen = new List<string>(); // 화면의 변화를 시간순으로 적어 둔다. 틀리면 이것이 단서다
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var s = Ui0.Open(t);
            void Saw(string what) => seen.Add($"{clock.ElapsedMilliseconds,6}ms {s.Current.GetType().Name} {what}");
            HackNyang.Frc.Engines.EngineProcess.Late.Value = () =>
            {
                lock (gate)
                    return Task.Delay(r.Next(0, 900));
            };
            var wrong = await Ui0.Unhandled(async () =>
            {
                await Ui0.Click(s, "Learn");
                await Ui0.Click(s, "Lesson_practice");
                await Ui0.Click(s, "StartPractice");
                await Ui0.Click(s, "Dialog0");
                await Ui0.Until(() => s.Current is ResultPage, "결과 화면\n" + string.Join("\n", seen));
                Saw("열림");
                var page = (ResultPage)s.Current;
                var job = s.Host.Job!;
                await Ui0.Until(() => page.Rows.Count == 5, "지운 파일 다섯");
                // 검사가 끝나기 전에 이것저것 누른다
                var box = (TextBox)Ui0.Find(s, "Search")!;
                foreach (string word in new[] { "바다", "", "없는 이름", "" })
                {
                    box.Text = word;
                    await Task.Delay(r.Next(0, 400));
                    Saw($"찾기 '{word}' {page.Rows.Count}줄 남은 검사 {job.CheckingLeft}");
                }

                await Ui0.Click(s, "AsTable");
                await Ui0.Click(s, "AsTiles");
                // 도중에 처음 화면으로 갔다가 작업 목록에서 다시 연다
                await s.ReleaseJob();
                await s.Home();
                Saw("처음 화면으로");
                await Ui0.Click(s, "Shelf");
                await Ui0.Until(() => Buttons(s, "결과 열기").Any(b => b.IsEnabled), "작업 목록");
                Invoke(Buttons(s, "결과 열기").First(b => b.IsEnabled));
                await Ui0.Until(() => s.Current is ResultPage { Rows.Count: 5 }, "다시 연 결과");
                job = s.Host.Job!;
                Saw("다시 엶");
                await Ui0.Until(() => job.CheckingLeft == 0 && job.View.Counts(true) is { Passed: 2, Suspect: 2, Unknown: 1 }, "검사\n" + string.Join("\n", seen));
                await Ui0.Until(() => Ui0.Words(s).Contains("검사 통과 2"), "화면의 수");
                Saw("검사 끝");
            });
            HackNyang.Frc.Engines.EngineProcess.Late.Value = null;
            Assert.True(wrong.Count == 0, $"씨앗 {seed}\n{string.Join("\n", wrong)}\n{string.Join("\n", seen)}");
            await s.ReleaseJob();
            s.Close();
        }
    });
    /// <summary>느린 장치를 흉내 낸다. 한 번 읽을 때마다 잠깐 쉰다.</summary>
    internal sealed class Slow(IBlockWalk inner, int ms) : IBlockWalk
    {
        public long Length => inner.Length;

        public int Next(byte[] b, List<Extent> bad)
        {
            Thread.Sleep(ms);
            return inner.Next(b, bad);
        }

        public void Dispose() => inner.Dispose();
    }

    /// <summary>연습 이미지를 "꽂힌 장치"라고 치고 원본 보존 복구 화면을 연다. 진짜 장치는 열지 않는다.</summary>
    internal static async Task<CopyPage> Copying(Shell s, Temp t, int ms)
    {
        string img = t["device.img"];
        if (!File.Exists(img))
            await Task.Run(() => Practice.Create(img, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]));
        long size = new FileInfo(img).Length;
        var h = s.Host;
        h.Situation = Situation.Deleted;
        h.ImagePath = null;
        h.Method = Method.Preserve;
        h.Disk = Fakes.Card();
        h.Volume = h.Disk.Volumes[0] with
        {
            Size = size
        };
        var plan = h.Plan();
        string folder = JobShelf.NewFolder(t["works"], h.SourceName, DateTime.Now);
        h.Attach(await Task.Run(() => RecoveryJob.Create(h.Engines, h.Locator, h.Devices, folder, plan)));
        var page = new CopyPage(s)
        {
            Open = _ => Task.FromResult<IBlockWalk>(new Slow(new BlockWalk(SourceReader.OpenImage(img)), ms))
        };
        s.Go(page);
        return page;
    }

    [EngineFact]
    public Task 원본_보존_복구는_복사하고_찾고_다시_열고_지울_수_있다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t, [Fakes.Card()]);
        await Copying(s, t, 40);
        string first = s.Host.Job!.Ws.Path;
        await Ui0.Until(() => s.Host.Job?.CopyProgress is { Done: > 0 }, "복사 시작");
        await Ui0.Click(s, "CancelCopy");
        await Ui0.Click(s, "Dialog0");
        await Ui0.Until(() => Ui0.Words(s).Contains("복사를 취소했습니다"), "취소");
        await Ui0.Click(s, "Dialog0");
        await Ui0.Until(() => s.Current is HomePage, "처음 화면");
        Assert.Empty(Directory.GetFiles(first, "*.img", SearchOption.AllDirectories));
        await Copying(s, t, 0);
        var job = s.Host.Job!;
        string folder = job.Ws.Path;
        await Ui0.Until(() => Ui0.Words(s).Contains("복사를 마쳤습니다"), "복사 끝");
        Assert.Equal(Lab.ShaFile(t["device.img"]), job.View.Get("image_sha256"));
        await Ui0.Click(s, "Dialog0");
        await Ui0.Until(() => s.Current is ResultPage { Rows.Count: 5 }, "결과");
        await Ui0.Until(() => job.CheckingLeft == 0 && job.View.Counts(true) is { Passed: 2, Suspect: 2 }, "검사");
        await s.ReleaseJob();
        await s.Home();
        await Ui0.Click(s, "Shelf");
        await Ui0.Until(() => Buttons(s, "결과 열기").Any(b => b.IsEnabled), "작업 목록");
        Invoke(Buttons(s, "결과 열기").First(b => b.IsEnabled));
        await Ui0.Until(() => s.Current is ResultPage { Rows.Count: 5 }, "다시 연 결과");
        Assert.Equal(folder, s.Host.Job!.Ws.Path);
        await Ui0.Until(() => Ui0.Words(s).Contains("검사 통과 2"), "저장된 상태");
        await s.ReleaseJob();
        await s.Home();
        await Ui0.Click(s, "Shelf");
        await Ui0.Until(() => Buttons(s, "작업 삭제").Any(), "작업 목록");
        for (int left = Buttons(s, "작업 삭제").Count(); left > 0; left--)
        {
            Invoke(Buttons(s, "작업 삭제").First());
            await Ui0.Until(() => s.DialogOpen, "삭제 확인");
            await Ui0.Click(s, "Dialog0");
            int want = left - 1;
            await Ui0.Until(() => !s.DialogOpen && Buttons(s, "작업 삭제").Count() == want && !Ui0.Words(s).Contains("불러오는 중"), "삭제");
        }

        Assert.Contains("보관 중인 작업이 없습니다", Ui0.Words(s));
        Assert.False(Directory.Exists(folder));
        Assert.False(Directory.Exists(first));
        Assert.True(File.Exists(t["device.img"]));
    });
    static IEnumerable<Button> Buttons(Shell s, string name) => Ui0.All<Button>(s).Where(b => b.IsVisible && AutomationPeerName(b).EndsWith(name, StringComparison.Ordinal));
    static void Invoke(Button b) => ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(b).GetPattern(PatternInterface.Invoke)).Invoke();
    [Fact]
    public Task 결과가_100만_개여도_목록과_격자와_낭독기가_멈추지_않는다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        string img = t["x.img"];
        File.WriteAllBytes(img, new byte[1 << 20]);
        const int N = 1_000_000;
        var s = Ui0.Open(t);
        s.Host.ImagePath = img;
        var job = await Task.Run(() => RecoveryJob.Create(Lab.Engines, s.Host.Locator, s.Host.Devices, t["w"], JobPlan.ForImage(img, Situation.Deleted, Enum.GetValues<FileKind>())));
        await Task.Run(() =>
        {
            for (int b = 0; b < N; b += 50_000)
            {
                int from = b;
                job.Store.Add(Enumerable.Range(from, 50_000).Select(i => (new Candidate { Engine = Engine.Tsk, Name = $"사진_{i:0000000}.xyz", Folder = "DCIM/" + i / 1000, Kind = FileKind.Photo, NameState = NameState.Guessed, Deleted = true, Size = i, State = CheckState.CannotCheck, Start = -1 }, (IReadOnlyList<Extent>)[])));
            }

            job.Store.Set("quick", "x");
        });
        s.Host.Attach(job);
        using var watch = new Watch();
        var page = new ResultPage(s);
        watch.Read = () => page.Rows.Waited;
        s.Go(page);
        await Ui0.Until(() => page.Rows.Count == N, "목록", 90);
        double open = watch.Worst("목록"), table, tiles, peers;
        await Ui0.Click(s, "AsTable");
        foreach (int i in new[]
        {
            10,
            500_000,
            N - 1,
            0,
            250_000
        }

        )
        {
            page.Table.SelectedIndex = i;
            page.Table.ScrollIntoView(page.Rows[i]);
            await Ui0.Idle();
            await Task.Delay(30);
        }

        table = watch.Worst("격자로 바꾸기");
        Assert.Equal("사진_0250000.xyz", ((ResultRow)page.Table.SelectedItem).Name);
        Assert.True(Ui0.All<ListViewItem>(page.Table).Count() < 100);
        await Ui0.Click(s, "AsTiles");
        double swap = watch.Worst("격자");
        var panel = Ui0.All<TilePanel>(page.TilesBox).First();
        foreach (int i in new[]
        {
            10,
            500_000,
            N - 1,
            0,
            250_000
        }

        )
        {
            page.TilesBox.SelectedIndex = i;
            panel.Show(i);
            await Ui0.Idle();
            await Task.Delay(30);
        }

        tiles = watch.Worst("격자에서 고르기");
        Assert.True(Ui0.All<ListBoxItem>(page.TilesBox).Count() < 100);
        Assert.Contains(Ui0.All<ListBoxItem>(page.TilesBox), i => i.DataContext is ResultRow { Name: "사진_0250000.xyz" });
        Ui0.Key(page.TilesBox, Key.Right);
        await Ui0.Idle();
        Assert.Equal(250_001, page.TilesBox.SelectedIndex);
        Ui0.Key(page.TilesBox, Key.Down);
        await Ui0.Idle();
        Assert.Equal(250_001 + panel.Columns, page.TilesBox.SelectedIndex);
        Ui0.Key(page.TilesBox, Key.Space);
        await Ui0.Until(() => Ui0.Words(s).Contains("1개 선택"), "Space로 고르기");
        double pick = watch.Worst("낭독기");
        foreach (var l in new UIElement[]
        {
            page.TilesBox,
            page.Table
        }

        )
            _ = UIElementAutomationPeer.CreatePeerForElement(l).GetChildren()?.Count;
        await Ui0.Idle();
        await Task.Delay(30);
        peers = watch.Worst("전체 선택");
        await Ui0.Click(s, "SelectAll");
        await Ui0.Until(() => Ui0.Words(s).Contains("1,000,000개 선택"), "전체 선택", 60);
        double all = watch.Worst();
        output.WriteLine($"가장 오래 멈춘 시간(ms): 열기 {open:0}, 목록 {table:0}, 격자 {tiles:0}, 낭독기 {peers:0}, 전체 선택 {all:0}, 격자로 바꾸기 {swap:0}, 격자에서 고르기 {pick:0}\n{watch.Log}");
        Assert.True(new[] { open, table, tiles, peers, all, swap, pick }.Max() < 1500, watch.Log);
    });
    /// <summary>
    /// 화면 스레드가 가장 오래 멈춘 시간을 잰다. 0.1초 넘게 멈춘 때는 언제, 어느 단계에서, 화면이 무슨 일을 하다가, 그 가운데 메모리 정리(GC)가 얼마였는지를 시간순으로 적는다.
    /// 가끔 실패할 때 시험 탓인지 화면 탓인지를 이 기록으로 가린다.
    /// </summary>
    sealed class Watch : IDisposable
    {
        readonly System.Windows.Threading.DispatcherTimer _t;
        readonly System.Diagnostics.Stopwatch _c = System.Diagnostics.Stopwatch.StartNew();
        readonly System.Windows.Threading.DispatcherHooks _hooks = System.Windows.Threading.Dispatcher.CurrentDispatcher.Hooks;
        readonly List<string> _log = [];
        readonly Stack<(double At, TimeSpan Gc, TimeSpan Cpu, TimeSpan Read)> _open = new();
        /// <summary>화면 스레드가 목록 파일을 읽느라 기다린 시간.</summary>
        public Func<TimeSpan> Read { get; set; } = () => TimeSpan.Zero;
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern IntPtr GetCurrentThread();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool GetThreadTimes(IntPtr h, out long made, out long ended, out long kernel, out long user);
        static TimeSpan Cpu() => GetThreadTimes(GetCurrentThread(), out _, out _, out long k, out long u) ? TimeSpan.FromTicks(k + u) : TimeSpan.Zero;
        double _last, _worst;
        TimeSpan _gc = GC.GetTotalPauseDuration();
        public string Stage { get; set; } = "열기";
        long _beat = System.Diagnostics.Stopwatch.GetTimestamp();
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern int GetCurrentThreadId();
        readonly int _ui = GetCurrentThreadId();
        readonly string? _stacks = Environment.GetEnvironmentVariable("FRC_STACKS") is { Length: > 0 } f ? f : null;
        readonly System.Collections.Concurrent.ConcurrentQueue<string> _seen = new();
        volatile bool _stop;
        /// <summary>
        /// 화면과 상관없는 스레드 하나가 20ms마다 깨어나 시간을 잰다. 이 스레드까지 함께 늦게 깨어났으면 화면이 아니라 프로그램이나 기계 전체가 멈춘 것이다.
        /// FRC_STACKS에 폴더를 적어 두면(GitHub의 되풀이 시험) 화면이 멈춘 동안 화면 스레드가 무엇을 기다리는지와, 모든 스레드의 호출 경로도 적는다.
        /// </summary>
        void Witness()
        {
            double last = _c.Elapsed.TotalMilliseconds, asked = 0;
            bool bitten = false;
            while (!_stop)
            {
                Thread.Sleep(20);
                double n = _c.Elapsed.TotalMilliseconds, quiet = System.Diagnostics.Stopwatch.GetElapsedTime(Interlocked.Read(ref _beat)).TotalMilliseconds;
                if (n - last > 200)
                    _seen.Enqueue($"{last,7:0}ms부터 {n - last,5:0}ms 화면과 상관없는 스레드도 멈춤");
                if (quiet < 300)
                    bitten = false;
                else if (_stacks != null && n - asked > 300)
                {
                    asked = n;
                    using var me = System.Diagnostics.Process.GetCurrentProcess();
                    var all = me.Threads.Cast<System.Diagnostics.ProcessThread>().Select(t => (t.Id, Doing: Doing(t))).ToList();
                    _seen.Enqueue($"{n,7:0}ms 화면이 {quiet:0}ms째 멈춤. 화면 스레드 {all.FirstOrDefault(t => t.Id == _ui).Doing}, 모두 {string.Join(" ", all.GroupBy(t => t.Doing).Select(g => $"{g.Key}:{g.Count()}"))}");
                    if (quiet > 700 && !bitten)
                    {
                        bitten = true;
                        new Thread(() => Stacks(n)) { IsBackground = true }.Start();
                    }
                }

                last = _c.Elapsed.TotalMilliseconds;
            }
        }

        static string Doing(System.Diagnostics.ProcessThread t)
        {
            try
            {
                return t.ThreadState == System.Diagnostics.ThreadState.Wait ? t.WaitReason.ToString() : t.ThreadState.ToString();
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                return "?";
            }
        }

        void Stacks(double at)
        {
            try
            {
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("dotnet-stack", ["report", "-p", Environment.ProcessId.ToString()]) { RedirectStandardOutput = true, UseShellExecute = false })!;
                double started = _c.Elapsed.TotalMilliseconds;
                string text = p.StandardOutput.ReadToEnd();
                File.WriteAllText(Path.Combine(_stacks!, $"{Environment.ProcessId}-{at:0}.txt"), $"[{Stage}] 알아챔 {at:0}ms, 도구를 켬 {started:0}ms, 다 뜸 {_c.Elapsed.TotalMilliseconds:0}ms\n{text}");
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
            {
            }
        }

        public Watch()
        {
            _log.Add($"시작 {DateTime.UtcNow:HH:mm:ss.fff}(UTC) 멈춘 때를 적는 기준");
            new Thread(Witness) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
            _t = new(TimeSpan.FromMilliseconds(5), System.Windows.Threading.DispatcherPriority.Input, (_, _) =>
            {
                double n = _c.Elapsed.TotalMilliseconds;
                Interlocked.Exchange(ref _beat, System.Diagnostics.Stopwatch.GetTimestamp());
                var gc = GC.GetTotalPauseDuration();
                if (n - _last > 100)
                    _log.Add($"{_last,7:0}ms부터 {n - _last,5:0}ms 멈춤 [{Stage}] GC {(gc - _gc).TotalMilliseconds:0}ms");
                _worst = Math.Max(_worst, n - _last);
                _last = n;
                _gc = gc;
            }, System.Windows.Threading.Dispatcher.CurrentDispatcher);
            _last = _c.Elapsed.TotalMilliseconds;
            _hooks.OperationStarted += Begin;
            _hooks.OperationCompleted += End;
        }

        void Begin(object? _, System.Windows.Threading.DispatcherHookEventArgs e) => _open.Push((_c.Elapsed.TotalMilliseconds, GC.GetTotalPauseDuration(), Cpu(), Read()));
        void End(object? _, System.Windows.Threading.DispatcherHookEventArgs e)
        {
            if (!_open.TryPop(out var o) || _c.Elapsed.TotalMilliseconds - o.At < 100)
                return;
            string name = typeof(System.Windows.Threading.DispatcherOperation).GetProperty("Name", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e.Operation) as string ?? "?";
            _log.Add($"{o.At,7:0}ms부터 {_c.Elapsed.TotalMilliseconds - o.At,5:0}ms 한 가지 일 [{Stage}] {e.Operation.Priority} {name} 계산 {(Cpu() - o.Cpu).TotalMilliseconds:0}ms 목록 읽기 {(Read() - o.Read).TotalMilliseconds:0}ms GC {(GC.GetTotalPauseDuration() - o.Gc).TotalMilliseconds:0}ms");
        }

        public string Log => string.Join("\n", _log.Concat(_seen));
        public double Worst(string next = "")
        {
            double w = _worst;
            _worst = 0;
            if (next.Length > 0)
                Stage = next;
            return w;
        }

        public void Dispose()
        {
            _t.Stop();
            _stop = true;
            _hooks.OperationStarted -= Begin;
            _hooks.OperationCompleted -= End;
        }
    }
}
