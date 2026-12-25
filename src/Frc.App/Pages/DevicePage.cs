using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.App.Pages;
/// <summary>S2. 어느 장치에서 찾을까요? 목록은 이름과 크기만 물어 만들고, 여기서는 장치의 내용을 읽지 않는다.</summary>
public sealed class DevicePage : Page
{
    public override int Step => 2;
    public override string Heading => "어느 장치에서 찾을까요?";

    readonly StackPanel _outer = new(), _inner = new();
    readonly Expander _more;
    readonly Button _next;
    (DiskInfo D, VolumeInfo? V)? _pick;
    public DevicePage(Shell shell) : base(shell)
    {
        _next = Ui.Press("다음", Next, "Primary").Id("Next");
        _next.IsEnabled = false;
        _more = new Expander
        {
            Header = Ui.Say("이 컴퓨터의 디스크", 15, bold: true),
            Content = _inner,
            IsExpanded = false
        }.Named("이 컴퓨터의 디스크");
        var top = Ui.Grid("", "* a", Ui.Title(Heading), Ui.Row(Ui.Say("상황: " + Situations.Label(Host.Situation), 14, "Sub").Middle(), Ui.Press("바꾸기", () => Shell.Go(new HomePage(Shell)), "Link", "상황 바꾸기")).Cell(0, 1));
        var foot = Ui.Grid("", "a a * a", Ui.Press("장치가 목록에 없나요?", () => Shell.Go(new HelpPage(Shell, "missing")), "Link"), Ui.Press("새로 고침", Load).Id("Refresh").Cell(0, 1), _next.Cell(0, 3));
        Content = Ui.Grid("* a", "*", Ui.Scroll(Body(top.At(b: 16), Ui.Head("외부 장치").At(b: 8), _outer.At(b: 16), _more)), new Border { Padding = new Thickness(32, 12, 32, 16), Child = foot }.Fill("Panel").Cell(1));
    }

    public override void Enter() => Load();
    int _load;
    /// <summary>잠든 외장하드가 있으면 대답이 몇 초 늦는다. 그동안 화면이 멈추지 않게 뒤에서 묻는다.</summary>
    async void Load()
    {
        int mine = ++_load;
        _pick = null;
        _next.IsEnabled = false;
        _outer.Children.Clear();
        _inner.Children.Clear();
        _more.Shown(false);
        _outer.Children.Add(Ui.Card(Ui.Say("장치를 찾는 중입니다. 쉬고 있던 외장하드가 있으면 몇 초 걸립니다.", ink: "Sub")));
        IReadOnlyList<DiskInfo> all;
        try
        {
            all = await Task.Run(Host.Devices.List);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception)
        {
            all = [];
        }

        if (mine != _load)
            return; // 기다리는 사이에 새로 고침을 다시 눌렀다
        _outer.Children.Clear();
        bool whole = Host.Situation is Situation.Vanished;
        foreach (var d in all.OrderBy(d => d.Number))
        {
            var box = d.External ? _outer : _inner;
            var vols = d.Volumes.Where(v => v.Letter is not null).ToList();
            if (whole || vols.Count == 0)
                Add(box, d, null);
            else
                foreach (var v in vols)
                    Add(box, d, v);
        }

        if (_outer.Children.Count == 0)
            _outer.Children.Add(Ui.Card(Ui.Say("연결된 외부 장치가 없습니다. USB나 카드 리더기를 연결한 뒤 새로 고침을 눌러 주세요.", ink: "Sub")));
        _more.Shown(_inner.Children.Count > 0);
        if (_inner.Children.Count > 0 && _outer.Children.OfType<RadioButton>().Any() == false)
            _more.IsExpanded = true;
    }

    void Add(Panel box, DiskInfo d, VolumeInfo? v)
    {
        var (why, text) = DeviceText.Judge(d, v);
        string kind = v?.FileSystem ?? (v is null ? "디스크 전체" : "읽을 수 없는 드라이브"), health = "상태 " + DeviceText.HealthLabel(d.Health);
        var lines = Ui.Col(Ui.Grid("", "* a", Ui.Say($"{d.KindName}  {DeviceText.Title(d, v)}", 16, bold: true), Ui.Say($"{(DeviceText.Label(v) is null ? "" : d.Model + ", ")}{kind}, {Text.Size(v?.Size ?? d.Size)}, {health}", 14, "Sub").Cell(0, 1)));
        if (text is not null)
            lines.Children.Add(Ui.Say(text, 14, why == DeviceText.Block.Failing ? "Suspect" : "Sub").At(t: 4));
        else if (d.LooksSsd)
            lines.Children.Add(Ui.Say("SSD: 지운 파일은 찾기 어려울 수 있습니다.", 14, "Suspect").At(t: 4));
        if (d.Health == Health.Unknown && text is null)
            lines.ToolTip = "이 장치는 상태 정보를 알려 주지 않습니다. 양호하다는 뜻도, 나쁘다는 뜻도 아닙니다.";
        if (Host.Settings.Expert)
            lines.Children.Add(Ui.Say($"디스크 {d.Number}, {d.Bus}, TRIM {(d.Trim is { } t ? t ? "지원" : "지원 안 함" : "모름")}, 섹터 {d.SectorSize}", 12, "Sub").At(t: 4));
        var r = Ui.Choice(lines, "device", false, _ =>
        {
            _pick = (d, v);
            _next.IsEnabled = true;
        }, $"{DeviceText.Name(d, v)}, {kind}, {health}{(text is null ? "" : ", " + text)}");
        r.IsEnabled = why is DeviceText.Block.None or DeviceText.Block.Failing;
        r.Margin = new Thickness(0, 0, 0, 8);
        box.Children.Add(r);
    }

    async void Next()
    {
        if (_pick is not { } p)
            return;
        var (d, v) = p;
        if (d.Health == Health.Warning)
        {
            if (await Shell.Ask("이 장치는 고장이 의심됩니다", ["장치가 스스로 상태 경고를 보냈습니다. 복구 프로그램으로 읽으면 상태가 더 나빠질 수 있습니다.", "중요한 자료라면 전원을 끄고 전문 복구 업체에 문의해 주세요.", "장치에서 평소와 다른 소리가 나거나 연결이 자꾸 끊기나요?"], ["다른 장치 고르기", "아니요, 위험을 확인했고 계속합니다", "예, 그렇습니다"]) is var n && n != 1)
            {
                if (n == 2)
                    Shell.Go(new HelpPage(Shell, "broken"));
                return;
            }
        }
        else if (d.LooksSsd && d.Trim != false && await Shell.Ask("SSD에서는 지운 파일을 찾기 어려울 수 있습니다", [d.Trim == true ? "이 장치는 지운 데이터를 스스로 정리하는 기능(TRIM)을 지원한다고 알려 왔습니다(확인함)." : "이 장치가 지운 데이터를 스스로 정리하는지 알려 주지 않았습니다.", "그 기능이 지운 파일에 실제로 적용됐는지는 검색해 봐야 알 수 있습니다. 적용됐다면 이름만 남고 내용은 비어 있을 수 있습니다."], ["검색해 보기", "다른 장치 고르기"]) != 0)
            return;
        Host.Disk = d;
        Host.Volume = v;
        Host.ImagePath = null;
        Shell.Go(new MethodPage(Shell));
    }
}
