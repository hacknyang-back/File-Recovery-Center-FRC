using System.Windows.Threading;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App.Pages;
/// <summary>S5. 빠른 검색과 정밀 검색의 진행. 일시정지와 이어하기는 확실히 된다는 것을 확인하지 못해 버튼이 없다.</summary>
public sealed class SearchPage : Page
{
    public override int Step => 4;
    public override string Heading => "파일을 찾는 중";

    readonly RecoveryJob _job;
    readonly TextBlock _q = Ui.Say("기다리는 중", 15), _d = Ui.Say("아직 시작하지 않았습니다", 15), _dk = Ui.Say("", 14, "Sub"), _space = Ui.Say("", 14, "Sub");
    readonly ProgressBar _qb = new ProgressBar
    {
        Height = 8,
        Maximum = 1,
        IsIndeterminate = true
    }.Named("빠른 검색 진행"), _db = new ProgressBar
    {
        Height = 14,
        Maximum = 1
    }.Named("정밀 검색 진행");
    readonly Button _stop, _see, _deep, _again;
    readonly DispatcherTimer _tick;
    bool _asked;
    public SearchPage(Shell shell) : base(shell)
    {
        _job = Host.Job!;
        _stop = Ui.Press("검색 끝내기", Stop).Id("StopSearch");
        _see = Ui.Press("지금까지 찾은 파일 보기", () => Shell.Go(new ResultPage(Shell)), "Primary").Id("SeeResults");
        _again = Ui.Press("빠른 검색 다시 하기", RunQuick).Id("AgainQuick");
        _deep = Ui.Press("정밀 검색 시작", StartDeep).Id("StartDeep");
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, (_, _) => Paint(), Dispatcher)
        {
            IsEnabled = false
        };
        UIElement Stage(string n, string name, params UIElement[] kids) => Ui.Card(Ui.Grid("", "40 *", Ui.Say(n, 22, "Accent", true), Ui.Col([Ui.Head(name).At(b: 6), .. kids]).Cell(0, 1)));
        Content = Ui.Grid("* a", "*", Ui.Scroll(Body(Ui.Title(_job.Plan.SourceName + "에서 찾습니다").At(b: 18), ((FrameworkElement)Stage("1", "빠른 검색: 지운 파일의 이름 기록을 읽습니다", _q.At(b: 6), _qb, _again.Left().At(t: 8))).At(b: 12), ((FrameworkElement)Stage("2", "정밀 검색: 파일 내용을 직접 훑어 찾습니다", _d.At(b: 6), _db.At(b: 6), _dk, _deep.Left().At(t: 8))).At(b: 14), _space)), new Border { Padding = new Thickness(32, 12, 32, 16), Child = Ui.Grid("", "a * a", _stop, _see.Cell(0, 2)) }.Fill("Panel").Cell(1));
    }

    public override void Leave() => _tick.Stop();
    public override void Enter()
    {
        _tick.Start();
        Paint();
        if (_job.Phase != JobPhase.Idle || _asked)
            return;
        _asked = true;
        if (_job.View.Get("quick") is null)
            RunQuick();
    }

    async void RunQuick()
    {
        if (_job.Phase != JobPhase.Idle)
            return;
        QuickResult r;
        try
        {
            var q = _job.QuickAsync();
            Paint();
            r = await q;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or Native.SqliteException or InvalidOperationException)
        {
            if (!ReferenceEquals(Host.Job, _job))
                return; // 검색하는 사이에 작업을 닫았다
            Shell.Tell("빠른 검색을 하지 못했습니다", e.Message);
            Paint();
            return;
        }

        if (!ReferenceEquals(Host.Job, _job))
            return;
        Paint();
        if (!ReferenceEquals(Shell.Current, this))
            return;
        Ui.Announce(this, r.Message);
        if (r.Lost)
        {
            await Unplugged();
            return;
        }

        if (r.Engine.End == EngineEnd.Cancelled)
            return; // 이 화면에 남아 다시 하거나 정밀 검색을 고를 수 있다
        if (!r.Done && await Shell.Ask("빠른 검색이 끝까지 가지 못했습니다", [r.Message], ["계속", "이 화면에 있기"]) != 0)
            return;
        if (Situations.WantsDeep(_job.Plan.Situation) || r.Found == 0 && (r.NoFileSystem || !r.Done))
        {
            if (r.NoFileSystem)
                await Shell.Ask("이름 기록을 찾지 못했습니다", [r.Message, "원래 이름은 알 수 없지만, 정밀 검색으로 파일 내용을 찾아볼 수 있습니다."], ["계속"]);
            if (await Shell.AskDeep())
                Shell.RunDeep();
        }

        if (r.Found > 0 || _job.Phase == JobPhase.Idle)
            Shell.Go(new ResultPage(Shell));
    }

    /// <summary>찾는 도중에 장치가 사라졌다. 왜 그럴 수 있는지와 할 일을 알린다.</summary>
    async Task Unplugged()
    {
        if (await Shell.Ask("장치 연결이 끊겼습니다", ["찾는 도중에 장치가 사라져 멈췄습니다. 헐겁게 꽂혔거나, 오래 읽어 뜨거워졌거나, 장치가 고장 나고 있을 수 있습니다.", "장치를 뽑아 잠시 식힌 다음, PC 본체에 있는 다른 구멍에 꽂아 주세요. 그런 다음 다시 찾으면 처음부터 찾습니다.", "또 끊기면 그만 읽는 편이 안전합니다. 중요한 자료라면 전문 복구 업체에 문의해 주세요."], ["다시 꽂았습니다. 다시 찾기", "이 화면에 있기"]) == 0)
            RunQuick();
    }

    async void StartDeep()
    {
        if (await Shell.AskDeep())
        {
            Shell.RunDeep();
            Paint();
        }
    }

    async void Stop()
    {
        if (await Shell.Ask("검색을 끝낼까요?", _job.Phase == JobPhase.Quick ? ["빠른 검색은 이름 기록을 끝까지 읽어야 목록을 만들 수 있습니다. 지금 끝내면 이번에 찾은 것은 남지 않고, 나중에 처음부터 다시 할 수 있습니다."] : ["지금까지 찾은 결과는 남습니다.", "정밀 검색을 끝내면 다음에는 처음부터 다시 시작합니다."], ["검색 끝내기", "계속 검색"], 1) == 0)
            _job.StopSearch();
    }

    bool _counting;
    /// <summary>종류별 개수는 모두 세어야 하므로 화면 밖에서 센다.</summary>
    async void CountKinds()
    {
        if (_counting)
            return;
        _counting = true;
        try
        {
            var k = await Task.Run(() => _job.Queries.KindCounts(new Filter { DeletedOnly = true }));
            _dk.Text = string.Join(", ", k.OrderBy(x => x.Key).Select(x => $"{Kinds.Label(x.Key)} {Text.Count(x.Value)}"));
        }
        catch (Exception e) when (e is ObjectDisposedException or Native.SqliteException)
        {
        }
        finally
        {
            _counting = false;
        }
    }

    /// <summary>
    /// 빠른 검색의 진행. 엔진이 진행을 말해 주지 않아 읽은 양으로 어림한다. NTFS는 이름 기록이 한곳에 모여 있어 이보다 훨씬 빨리 끝나므로 "최대"라고 적는다.
    /// </summary>
    internal static (string Line, double Part) QuickLine(TimeSpan took, long found, long read, long length)
    {
        string s = Text.Took(took) + " 지남", f = found > 0 ? $", {Text.Count(found)}개 찾음" : "";
        if (read <= 0 || length <= 0)
            return (s + f, 0);
        if (read >= length)
            return (s + ", 목록을 정리하는 중" + f, 1);
        double part = (double)read / length;
        return ($"{s}, {Text.Size(length)} 가운데 {Text.Size(read)} 읽음{(took.TotalSeconds < 10 ? "" : ", 남은 시간 최대 " + Text.About(took / part - took))}{f}", part);
    }

    void Paint()
    {
        if (!ReferenceEquals(Host.Job, _job) || !ReferenceEquals(Shell.Current, this))
        {
            _tick.Stop();
            return;
        }
        bool quick = _job.Phase == JobPhase.Quick, deep = _job.Phase == JobPhase.Deep;
        string? qdone = _job.View.Get("quick"), ddone = _job.View.Get("deep");
        var (line, part) = QuickLine(DateTime.UtcNow - _job.PhaseStarted, _job.QuickFound, _job.QuickRead, _job.Plan.SourceLength);
        _q.Text = quick ? line : qdone is not null ? (_job.QuickDone ? "✓ " : "") + qdone + (_job.QuickTook > TimeSpan.Zero ? $" ({Text.Took(_job.QuickTook)})" : "") : "기다리는 중";
        _qb.Shown(quick);
        _qb.IsIndeterminate = part is 0 or 1;
        _qb.Value = part;
        _again.Shown(_job.Phase == JobPhase.Idle && qdone is not null && !_job.QuickDone && (_job.HasSource || _job.SourceLost));
        var p = _job.DeepProgress;
        _db.Shown(deep);
        _db.IsIndeterminate = deep && p is null;
        if (p is not null)
            _db.Value = p.Fraction;
        _deep.Shown(!deep && !quick && qdone is not null && (_job.HasSource || _job.SourceLost));
        _d.Text = deep ? p is null ? "준비하는 중" : $"{(p.Pass == CarveProgress.FollowPass ? "마지막 확인 " : "")}{p.Fraction * 100:0}%, {Text.Count(p.Found)}개 찾음, 남은 시간 {(p.Left is { } l && DateTime.UtcNow - _job.PhaseStarted > TimeSpan.FromSeconds(20) ? Text.About(l) : "계산 중")}" : ddone is not null ? (_job.View.Get("deep_end") == nameof(CarveEnd.Completed) ? "✓ " : "") + ddone : "아직 시작하지 않았습니다. 이름이 사라진 파일까지 찾고 싶을 때 씁니다.";
        if (!deep && _job.View.Get("deep_end") == "Running" && _job.View.Get("deep_pass") is { } checkpoint)
            _d.Text += " 마지막 기록 " + checkpoint;
        if (deep)
            CountKinds();
        _dk.Shown(deep);
        _space.Text = $"작업 폴더 남은 공간 {Text.Size(WriteGuard.FreeSpace(_job.Ws.Path) ?? 0)}";
        _stop.Shown(_job.Phase != JobPhase.Idle);
        _see.IsEnabled = _job.View.Count() > 0 || qdone is not null;
    }
}
