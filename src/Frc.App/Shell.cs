using System.ComponentModel;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using HackNyang.Frc.App.Pages;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App;
/// <summary>화면 한 장. Step은 위쪽 여섯 단계 가운데 어디인지(0이면 단계 밖)다.</summary>
public abstract class Page(Shell shell) : UserControl
{
    protected Shell Shell => shell;
    protected AppHost Host => shell.Host;
    public virtual int Step => 0;
    public abstract string Heading { get; }

    public virtual void Enter()
    {
    }

    public virtual void Leave()
    {
    }

    protected static StackPanel Body(params UIElement?[] kids)
    {
        var c = Ui.Col(kids);
        c.MaxWidth = 980;
        c.HorizontalAlignment = HorizontalAlignment.Stretch;
        return c.At(32, 24, 32, 24);
    }
}

public sealed class Shell : Window
{
    static readonly string[] Steps = ["상황", "장치", "방식", "검색", "결과", "저장"];
    readonly ContentControl _body = new()
    {
        Focusable = false
    };
    readonly Grid _over = new()
    {
        Visibility = Visibility.Collapsed
    };
    readonly StackPanel _steps = new()
    {
        Orientation = Orientation.Horizontal,
        VerticalAlignment = VerticalAlignment.Center
    };
    readonly DockPanel _main;
    readonly Button _shelf;
    readonly TextBlock _source = Ui.Say("", 13, bold: true);
    readonly TextBlock _target = Ui.Say("", 13);
    readonly Border _protection;
    bool _closing;
    public AppHost Host { get; }
    public Page Current { get; private set; } = null!;
    public bool DialogOpen => _over.Visibility == Visibility.Visible;

    public Shell(AppHost host)
    {
        Host = host;
        Host.Attach(host.Job);
        Title = "복구냥";
        Width = 1280;
        Height = 800;
        MinWidth = 1024;
        MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Malgun Gothic, Segoe UI");
        FontSize = 14;
        this.Fill("Bg");
        this.Ink("Text");
        AutomationProperties.SetName(this, "복구냥 파일 복구");
        InputMethod.SetPreferredImeState(this, InputMethodState.DoNotCare);
        var logo = Ui.Press(Ui.Row(Mascot.View(34).At(r: 10), Ui.Say("복구냥", 18, bold: true).Middle()), () => _ = Home(), "Link", "복구냥 처음 화면으로");
        _shelf = Ui.Press("작업 목록", () => Go(new ShelfPage(this)), "Link").Id("Shelf");
        var right = Ui.Row(_shelf, Ui.Press("배움터", () => Go(new LearnPage(this)), "Link").Id("Learn"), Ui.Press("설정", () => Go(new SettingsPage(this)), "Link").Id("Settings"), Ui.Press("도움말", () => Go(new HelpPage(this)), "Link").Id("Help")).Middle();
        var bar = new Border
        {
            Padding = new Thickness(16, 8, 16, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = Ui.Grid("", "a * a", logo, _steps.Cell(0, 1), right.Cell(0, 2))
        }.Fill("Panel");
        bar.SetResourceReference(Border.BorderBrushProperty, "Line");
        _steps.HorizontalAlignment = HorizontalAlignment.Center;
        _main = new DockPanel();
        _main.Children.Add(bar.Docked(Dock.Top));
        foreach (var label in new[] { _source, _target })
        {
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        _protection = new Border
        {
            Padding = new Thickness(22, 4, 22, 6),
            Child = Ui.Grid("", "* *", _source.At(r: 10), _target.Cell(0, 1))
        }.Fill("Panel");
        _main.Children.Add(_protection.Docked(Dock.Top));
        _main.Children.Add(_body);
        Content = Ui.Grid("*", "*", _main, _over);
        PreviewKeyDown += Keys;
        Go(new HomePage(this));
    }

    void Keys(object s, KeyEventArgs e)
    {
        if (e.Key == Key.F1 && !DialogOpen)
        {
            Go(new HelpPage(this));
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DialogOpen && _cancel is not null)
        {
            _cancel();
            e.Handled = true;
        }
    }

    public void Go(Page p)
    {
        if (ReferenceEquals(p, Current))
            return;
        Current?.Leave();
        Current = p;
        _body.Content = p;
        Paint();
        p.Enter();
        Title = p.Heading + " - 복구냥";
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (ReferenceEquals(Current, p) && !DialogOpen && IsActive)
                p.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            Ui.Announce(p, p.Heading);
        });
    }

    public void Again()
    {
        var c = Current;
        Current = null!;
        Go(c);
    }

    internal void ShowTarget(string folder, bool allowed)
    {
        _target.Text = (allowed ? "▣  사본 저장  ·  " : "⊘  저장 불가  ·  ") + JobReport.SafeText(folder);
        _target.ToolTip = _target.Text;
        _target.Ink(allowed ? "Accent" : "Danger");
    }

    void Paint()
    {
        _steps.Children.Clear();
        int now = Current.Step;
        var plan = Host.Job?.Plan;
        _protection.Visibility = now >= 3 && (plan is not null || Host.ImagePath is not null || Host.Disk is not null)
            ? Visibility.Visible : Visibility.Collapsed;
        if (_protection.Visibility == Visibility.Visible)
        {
            var name = JobReport.SafeText(plan?.SourceName ?? Host.SourceName);
            var kind = plan?.Practice == true ? "연습" : (plan?.ImagePath ?? Host.ImagePath) is not null ? "이미지" : Host.Disk?.Bus.ToString() ?? "장치";
            _source.Text = $"▤  읽기 전용  ·  {kind}  ·  {name}" +
                (plan?.ImagePath is not null ? $"  {Text.Size(plan.SourceLength)}" : "");
            _source.ToolTip = _source.Text;
            _target.Text = plan?.Practice == true ? "▣  연습용 작업 폴더  ·  저장 위치는 나중에 선택합니다" :
                Host.Job is { } j ? $"▣  작업 폴더  ·  {JobReport.SafeText(j.Ws.Path)}" : "▣  원본과 다른 디스크에 저장하세요";
            _target.Ink("Text");
            _target.ToolTip = _target.Text;
        }
        if (now == 0)
        {
            AutomationProperties.SetName(_steps, "");
            _steps.Visibility = Visibility.Hidden;
            return;
        }

        _steps.Visibility = Visibility.Visible;
        for (int i = 1; i <= Steps.Length; i++)
        {
            bool here = i == now, past = i < now;
            var dot = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1.5),
                Child = Ui.Say(past ? "✓" : i.ToString(), 12, here ? "OnAccent" : past ? "Accent" : "Sub", true).Center()
            }.Fill(here ? "Accent" : "Panel");
            dot.SetResourceReference(Border.BorderBrushProperty, here || past ? "Accent" : "Line");
            var one = Ui.Row(dot.At(r: 6), Ui.Say(Steps[i - 1], 14, here ? "Text" : "Sub", here).Middle());
            if (i > 1)
                _steps.Children.Add(new Border { Width = 18, Height = 1.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) }.Fill("Line"));
            _steps.Children.Add(one);
        }

        _steps.Named($"{Steps.Length}단계 가운데 {now}단계, {Steps[now - 1]}");
        int kept = 0;
        try
        {
            kept = Host.Shelves().Where(Directory.Exists).Sum(r => Directory.GetDirectories(r).Count(d => File.Exists(Path.Combine(d, "job.db"))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        _shelf.Content = kept > 0 ? $"작업 목록({kept})" : "작업 목록";
        AutomationProperties.SetName(_shelf, (string)_shelf.Content);
    }

    // ── 대화상자: 지금 상태, 그래서 생기는 일, 할 수 있는 일의 세 줄 ──
    Action? _cancel;
    Task _asked = Task.CompletedTask; // 지금 떠 있는 창이 닫히면 끝난다
    public Task<int> Ask(string title, UIElement body, string[] buttons, int primary = 0, bool danger = false)
    {
        var done = new TaskCompletionSource<int>();
        if (DialogOpen)
        {
            done.SetResult(buttons.Length - 1);
            return done.Task;
        }

        _asked = done.Task;
        var before = Keyboard.FocusedElement as UIElement;
        var row = Ui.Row();
        row.HorizontalAlignment = HorizontalAlignment.Right;
        void Close(int n)
        {
            _over.Visibility = Visibility.Collapsed;
            _over.Children.Clear();
            _main.IsEnabled = true;
            _cancel = null;
            before?.Focus();
            done.TrySetResult(n);
        }

        for (int i = 0; i < buttons.Length; i++)
        {
            int n = i;
            var b = Ui.Press(buttons[i], () => Close(n), i == primary ? danger ? "DangerBtn" : "Primary" : "Btn").Id("Dialog" + i);
            b.Margin = new Thickness(10, 0, 0, 0);
            if (i == buttons.Length - 1)
                b.IsCancel = true;
            row.Children.Add(b);
        }

        _cancel = () => Close(buttons.Length - 1);
        var head = Ui.Head(title);
        head.FontSize = 19;
        var card = Ui.Card(Ui.Col(head.At(b: 12), body, row.At(t: 22)), 26);
        card.MaxWidth = 640;
        card.MinWidth = 440;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        card.Margin = new Thickness(24);
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetControlTabNavigation(card, KeyboardNavigationMode.Cycle);
        card.Named(title);
        AutomationProperties.SetIsDialog(card, true);
        var shade = new Border
        {
            Background = Brushes.Black,
            Opacity = 0.45
        };
        _over.Children.Clear();
        _over.Children.Add(shade);
        _over.Children.Add(card);
        _over.Visibility = Visibility.Visible;
        _main.IsEnabled = false;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (row.Children.Count > 0)
                ((Button)row.Children[danger ? row.Children.Count - 1 : Math.Clamp(primary, 0, row.Children.Count - 1)]).Focus();
            Ui.Announce(card, title);
        });
        return done.Task;
    }

    public Task<int> Ask(string title, string[] lines, string[] buttons, int primary = 0, bool danger = false) => Ask(title, Ui.Col([.. lines.Select(l => Ui.Say(l).At(b: 8))]), buttons, primary, danger);
    readonly HashSet<string> _telling = [];
    /// <summary>알리기만 하는 창. 다른 창이 떠 있으면 닫힐 때까지 기다렸다가 보여 준다. 같은 말은 겹쳐 하지 않는다.</summary>
    public async void Tell(string title, params string[] lines)
    {
        string what = string.Join('\n', [title, .. lines]);
        if (!_telling.Add(what))
            return;
        while (DialogOpen)
            await _asked;
        await Ask(title, lines, ["닫기"]);
        _telling.Remove(what);
    }

    public void CloseDialog() => _cancel?.Invoke();
    // ── 흐름 ──
    /// <summary>작업을 연 채로 처음 화면이나 다른 작업으로 가려 할 때. 검색 중이면 먼저 묻는다.</summary>
    public async Task<bool> CloseJob()
    {
        if (Host.Job is not { } j)
            return true;
        if (j.Saving && await Ask("저장하는 중입니다", ["지금 나가면 저장을 멈춥니다. 이미 저장한 파일은 그대로 남고, 쓰던 파일 하나는 지웁니다."], ["멈추고 나가기", "계속 저장"], 1) != 0)
            return false;
        if (j.Phase != JobPhase.Idle && await Ask("검색이 진행 중입니다", j.Phase switch
        {
            JobPhase.Copying => ["지금 멈추면 복사를 처음부터 다시 해야 합니다."],
            JobPhase.Quick => ["지금 멈추면 빠른 검색에서 찾은 것은 남지 않고, 다음에 처음부터 다시 해야 합니다."],
            _ => ["지금 멈추면 정밀 검색은 다음에 처음부터 다시 해야 합니다.", "지금까지 찾은 결과는 작업 목록에 남습니다."]
        }, ["멈추고 나가기", "계속 검색"], 1) != 0)
            return false;
        await ReleaseJob();
        return true;
    }

    public async Task ReleaseJob()
    {
        if (Host.Job is { } j)
        {
            Host.Attach(null);
            j.StopSearch();
            await Task.Run(async () => await j.DisposeAsync());
        }
    }

    public async Task Home()
    {
        if (await CloseJob())
        {
            Host.ImagePath = null;
            Host.Disk = null;
            Host.Volume = null;
            Go(new HomePage(this));
        }
    }

    /// <summary>정밀 검색을 시작하기 전에 필요한 공간과 종류를 확인한다.</summary>
    public async Task<bool> AskDeep()
    {
        var j = Host.Job!;
        if (j.SourceBlocked is { } why && j.Phase == JobPhase.Idle && !j.SourceLost)
        {
            Tell("정밀 검색을 할 수 없습니다", why);
            return false;
        }

        for (; ; )
        {
            long free = Safety.WriteGuard.FreeSpace(j.Ws.Path) ?? 0;
            string drive = Path.GetPathRoot(j.Ws.Path)!.TrimEnd('\\');
            string kinds = Host.Kinds.Count == 6 ? "모든 종류" : string.Join(", ", Host.Kinds.OrderBy(k => k).Select(Kinds.Label));
            int n = await Ask("정밀 검색을 시작할까요?", [$"정밀 검색은 찾은 파일을 작업 폴더에 저장하면서 진행합니다. 약 {Text.Size(j.Plan.SourceLength)}가 필요할 것으로 추정하며, {drive}에 {Text.Size(free)}가 남아 있습니다.", "실제 필요량은 다를 수 있어 검색하는 동안 남은 공간을 계속 확인합니다. 사진이나 영상만 찾으면 더 적게 듭니다.", $"찾을 종류: {kinds}", .. j.View.Count(Engine.PhotoRec) + j.View.Count(Engine.Structure) > 0 ? new[] { "앞서 정밀 검색으로 찾은 목록은 비우고 처음부터 다시 찾습니다." } : []], ["정밀 검색 시작", "찾을 종류 바꾸기", "나중에"]);
            if (n == 0)
                return true;
            if (n == 2)
                return false;
            await AskKinds();
        }
    }

    public async Task AskKinds()
    {
        var picked = new HashSet<FileKind>(Host.Kinds);
        var col = Ui.Col(Ui.Say("고른 종류만 찾으면 시간과 공간이 줄어듭니다.").At(b: 10));
        foreach (var k in Enum.GetValues<FileKind>())
            col.Children.Add(Ui.Tick(Kinds.Label(k), picked.Contains(k), on =>
            {
                if (on)
                    picked.Add(k);
                else
                    picked.Remove(k);
            }).At(b: 4));
        if (await Ask("무엇을 찾을까요?", col, ["이대로 찾기", "취소"]) == 0 && picked.Count > 0)
        {
            Host.Kinds.Clear();
            Host.Kinds.UnionWith(picked);
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closing || Host.Job is null)
        {
            Host.Engines.Dispose();
            return;
        }

        e.Cancel = true;
        if (await CloseJob())
        {
            _closing = true;
            _ = Dispatcher.BeginInvoke(Close);
        }
    }
}

static class Placing
{
    public static T Middle<T>(this T e)
        where T : FrameworkElement
    {
        e.VerticalAlignment = VerticalAlignment.Center;
        return e;
    }

    public static T Center<T>(this T e)
        where T : FrameworkElement
    {
        e.VerticalAlignment = VerticalAlignment.Center;
        e.HorizontalAlignment = HorizontalAlignment.Center;
        return e;
    }

    public static T Left<T>(this T e)
        where T : FrameworkElement
    {
        e.HorizontalAlignment = HorizontalAlignment.Left;
        return e;
    }

    public static T Right<T>(this T e)
        where T : FrameworkElement
    {
        e.HorizontalAlignment = HorizontalAlignment.Right;
        return e;
    }
}

public static class DeepFlow
{
    /// <summary>정밀 검색을 뒤에서 돌리고, 끝나면 까닭과 함께 한 번 알린다.</summary>
    public static async void RunDeep(this Shell shell)
    {
        var j = shell.Host.Job!;
        CarveResult r;
        try
        {
            r = await j.DeepAsync([.. shell.Host.Kinds]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or Native.SqliteException)
        {
            if (ReferenceEquals(shell.Host.Job, j))
                shell.Tell("정밀 검색을 하지 못했습니다", e.Message);
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (!ReferenceEquals(shell.Host.Job, j))
            return;
        Ui.Announce(shell.Current, r.Message);
        if (r.End == CarveEnd.OutOfSpace)
            shell.Tell("작업 폴더의 공간이 거의 찼습니다", r.Message, "멈춘 정밀 검색은 이어할 수 없습니다. 찾을 종류를 줄이거나 공간이 더 있는 디스크를 작업 폴더로 골라 다시 검색해 주세요.");
        else if (r.End == CarveEnd.EngineFailed)
            shell.Tell("정밀 검색이 끝까지 가지 못했습니다", r.Found > 0 ? [r.Message, "지금까지 찾은 파일은 저장할 수 있습니다."] : [r.Message]);
        else if (r.End == CarveEnd.Completed && r.Gaps.Length > 0 && shell.Current is not SearchPage) // 검색 화면에 있었으면 바로 결과 화면으로 가고, 거기 계속 적혀 있다
            shell.Tell("정밀 검색을 마쳤지만 보지 못한 곳이 있습니다", r.Gaps);
        if (shell.Current is SearchPage)
            shell.Go(new ResultPage(shell));
    }
}
