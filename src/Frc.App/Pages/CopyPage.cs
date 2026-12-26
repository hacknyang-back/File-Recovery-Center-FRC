using System.Windows.Threading;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.App.Pages;
/// <summary>S4. 장치 전체를 복사본으로 만든다. 여기서만 관리자 권한을 묻고, 그 권한은 읽기 도구만 갖는다.</summary>
public sealed class CopyPage : Page
{
    public override int Step => 4;
    public override string Heading => "장치 전체를 복사하는 중";

    readonly RecoveryJob _job;
    readonly ProgressBar _bar = new ProgressBar
    {
        Height = 14,
        Maximum = 1
    }.Named("복사 진행");
    readonly TextBlock _line = Ui.Say("준비하는 중", 15), _bad = Ui.Say("읽지 못한 곳 0", 14, "Sub");
    readonly Button _stop;
    readonly CancellationTokenSource _wait = new();
    readonly DispatcherTimer _tick;
    /// <summary>시험에서 진짜 장치 대신 넣는 원본.</summary>
    internal Func<CancellationToken, Task<IBlockWalk>>? Open { get; set; }

    public CopyPage(Shell shell) : base(shell)
    {
        _job = Host.Job!;
        _stop = Ui.Press("복사 취소", Stop).Id("CancelCopy");
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Normal, (_, _) => Paint(), Dispatcher)
        {
            IsEnabled = false
        };
        Content = Ui.Scroll(Body(Ui.Title(Heading).At(b: 4), Ui.Say(_job.Plan.SourceName, 15, "Sub").At(b: 20), Ui.Card(Ui.Col(_bar.At(b: 10), _line.At(b: 4), _bad)).At(b: 16), Ui.Note("장치를 처음부터 끝까지 한 번만 읽습니다. 끝나면 원본 장치를 빼도 되고, 그 뒤로는 복사본에서만 찾습니다.").At(b: 10), Ui.Say("복사를 취소하면 처음부터 다시 해야 합니다.", 14, "Sub").At(b: 16), _stop.Left()));
    }

    /// <summary>복사를 기다리는 사이에 이 작업을 닫고 다른 작업을 시작했을 수 있다. 그때는 아무것도 하지 않는다.</summary>
    bool Mine => ReferenceEquals(Host.Job, _job);
    public override void Leave() => _tick.Stop();
    void Paint()
    {
        if (_job.CopyProgress is not { } p)
            return;
        _bar.Value = p.Total > 0 ? (double)p.Done / p.Total : 0;
        _bad.Text = $"읽지 못한 곳 {p.BadSpots}";
        _line.Text = $"{Text.Size(p.Done)} / {Text.Size(p.Total)}{(p.PerSecond > 0 ? $", 1초에 {Text.Size((long)p.PerSecond)}" : "")}, 남은 시간 {(p.Left is { } l ? Text.About(l) : "계산 중")}";
    }

    async void Stop()
    {
        if (await Shell.Ask("복사를 취소할까요?", ["만들던 복사본은 지웁니다. 다시 하려면 처음부터 복사해야 합니다."], ["복사 취소", "계속 복사"], 1) == 0)
        {
            _wait.Cancel();
            _job.StopSearch();
        }
    }

    public override async void Enter()
    {
        _tick.Start();
        if (_job.Phase != JobPhase.Idle)
            return;
        ImageResult r;
        try
        {
            if (Open is null)
            {
                if (await Shell.Ask("관리자 권한이 필요합니다", ["장치를 직접 읽으려면 관리자 권한이 필요합니다. 다음에 Windows가 허락을 물으면 \"복구냥 장치 읽기 도구\"인지 확인해 주세요.", "이 도구는 장치를 읽기만 하고 쓰지 않습니다. 복사가 끝나면 스스로 닫힙니다."], ["계속", "그만두기"]) != 0)
                {
                    await Shell.Home();
                    return;
                }

                var disk = (await Task.Run(Host.Devices.List)).FirstOrDefault(d => d.Fingerprint == _job.Plan.Fingerprint) ?? throw new IOException("아까와 다른 장치이거나 장치가 연결돼 있지 않습니다.");
                var vol = disk.Volumes.FirstOrDefault(v => v.Letter is not null && v.Letter == _job.Plan.Letter);
                Open = ct => ElevatedReader.StartAsync(Host.ReaderExe, disk, vol, _job.Plan.SourceLength, ct);
            }

            using var walk = await Open(_wait.Token);
            if (!Mine)
                return;
            r = await _job.CopyAsync(walk);
        }
        catch (Exception) when (!Mine)
        {
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException or System.ComponentModel.Win32Exception or Native.SqliteException)
        {
            _tick.Stop();
            await Shell.Ask("복사를 시작하지 못했습니다", [e is OperationCanceledException ? "취소했습니다." : e.Message], ["처음으로"]);
            await Shell.Home();
            return;
        }

        if (!Mine)
            return;
        _tick.Stop();
        Paint();
        if (r.End == ImageEnd.Completed)
        {
            await Shell.Ask(r.Bad.Count == 0 ? "복사를 마쳤습니다" : "복사를 마쳤지만 읽지 못한 곳이 있습니다", [r.Message, "이제 복사본에서 찾기 시작합니다."], ["찾기 시작"]);
            Shell.Go(new SearchPage(Shell));
            return;
        }

        await Shell.Ask(r.End == ImageEnd.Cancelled ? "복사를 취소했습니다" : r.End == ImageEnd.NotNoted ? "복사는 마쳤지만 이어서 찾을 수 없습니다" : "복사를 멈췄습니다", [r.Message, .. r.End is ImageEnd.ReadErrors or ImageEnd.Disconnected ? new[] { "복구냥은 이 작업을 이어서 하지 않습니다. 중요한 자료라면 장치 사용을 멈추고 전문 복구 업체에 문의해 주세요." } : []], ["처음으로"]);
        await Shell.Home();
    }
}
