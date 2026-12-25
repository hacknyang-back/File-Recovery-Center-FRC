using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App.Pages;
/// <summary>S3. 복구 방식과 작업 폴더. 작업 폴더는 원본과 다른 디스크에서만 고를 수 있다.</summary>
public sealed class MethodPage : Page
{
    public override int Step => 3;
    public override string Heading => Host.ImagePath is null ? "어떤 방식으로 찾을까요?" : "이미지 파일에서 찾습니다";

    readonly TextBlock _where = Ui.Say("", 15), _why = Ui.Say("", 14), _need = Ui.Say("", 14, "Sub");
    readonly StackPanel _table = new();
    readonly Button _go;
    WorkPlace? _place;
    string? _custom;
    public MethodPage(Shell shell) : base(shell)
    {
        _go = Ui.Press("검색 시작", Start, "Primary").Id("Start");
        var col = Body(Ui.Title(Heading).At(b: 4), Ui.Say(Host.SourceName, 15, "Sub").At(b: 16));
        if (Host.ImagePath is null)
        {
            var d = Host.Disk!;
            var (rec, reason) = DeviceText.Recommend(d, Host.Situation);
            bool direct = DeviceText.CanDirect(d, Host.Volume);
            Host.Method = direct ? rec : Method.Preserve;
            UIElement Card(string name, string text, string space, bool on) => Ui.Col(Ui.Grid("", "* a", Ui.Say(name, 17, bold: true), new Border { Child = Ui.Say("권장", 13, "Accent", true), Padding = new Thickness(8, 1, 8, 1), CornerRadius = new CornerRadius(4) }.Fill("Soft").Shown(on).Cell(0, 1)).At(b: 6), Ui.Say(text).At(b: 8), Ui.Say(space, 13, "Sub"));
            var a = Ui.Choice(Card("일반 복구", direct ? "장치를 바로 읽어 찾습니다. 빠르게 시작합니다." : "이 장치에서는 쓸 수 없습니다. 이 판에서는 드라이브 문자가 있는 USB와 SD카드만 바로 읽습니다.", "필요 공간: 약 1GB부터", rec == Method.Direct && direct), "method", Host.Method == Method.Direct, _ =>
            {
                Host.Method = Method.Direct;
                Refresh();
            }, "일반 복구");
            a.IsEnabled = direct;
            var b = Ui.Choice(Card("원본 보존 복구", "장치 전체를 먼저 복사해 두고 그 복사본에서 찾습니다. 장치를 한 번만 읽어 더 안전합니다. 다시 구할 수 없는 자료라면 이 방식을 권합니다.", $"필요 공간: {Text.Size(Host.SourceLength)} + 약 1GB부터", rec == Method.Preserve), "method", Host.Method == Method.Preserve, _ =>
            {
                Host.Method = Method.Preserve;
                Refresh();
            }, "원본 보존 복구");
            col.Children.Add(Ui.Grid("", "* 14 *", a, b.Cell(0, 2)).At(b: 10));
            col.Children.Add(Ui.Say("권장 이유: " + reason, 14, "Sub").At(b: 20));
        }
        else
        {
            Host.Method = Method.Direct;
            col.Children.Add(Ui.Note("이미지 파일은 읽기 전용으로 엽니다. 여는 동안 다른 프로그램도 이 파일을 고칠 수 없습니다.").At(b: 20));
        }

        var kinds = Ui.Wrap();
        void Preset(string label, FileKind[] set) => kinds.Children.Add(Ui.Choice(Ui.Say(label), "kinds", Host.Kinds.SetEquals(set), _ =>
        {
            Host.Kinds.Clear();
            Host.Kinds.UnionWith(set);
            Refresh();
        }, "찾을 종류: " + label).At(r: 8, b: 8));
        Preset("전체", Enum.GetValues<FileKind>());
        Preset("사진", [FileKind.Photo]);
        Preset("영상", [FileKind.Video]);
        Preset("문서", [FileKind.Document]);
        col.Children.Add(Ui.Head("찾을 종류").At(b: 8));
        col.Children.Add(kinds);
        col.Children.Add(Ui.Say("종류를 줄이면 정밀 검색의 시간과 공간이 줄어듭니다. 빠른 검색은 언제나 전부 찾습니다.", 13, "Sub").At(b: 20));
        col.Children.Add(Ui.Head("작업 폴더 (찾은 파일과 임시 파일을 두는 곳)").At(b: 8));
        col.Children.Add(Ui.Card(Ui.Col(Ui.Grid("", "* a", _where.Middle(), Ui.Press("바꾸기", Change, name: "작업 폴더 바꾸기").Id("ChangeWork").Cell(0, 1)), _why.At(t: 6), _need.At(t: 4))).At(b: 10));
        col.Children.Add(new Expander { Header = Ui.Say("필요한 공간 자세히 보기"), Content = _table }.Named("필요한 공간 자세히 보기"));
        col.Children.Add(Ui.Say("이 작업 동안 복구냥은 작업 폴더 밖에는 쓰지 않도록 설계되어 있습니다. 원본과 같은 디스크는 작업 폴더로 고를 수 없습니다.", 13, "Sub").At(t: 12));
        var back = Ui.Press("이전", () => Shell.Go(Host.ImagePath is null ? new DevicePage(Shell) : new HomePage(Shell)));
        Content = Ui.Grid("* a", "*", Ui.Scroll(col), new Border { Padding = new Thickness(32, 12, 32, 16), Child = Ui.Grid("", "a * a", back, _go.Cell(0, 2)) }.Fill("Panel").Cell(1));
    }

    public override void Enter() => Refresh();
    long Need()
    {
        var (b, i, _) = WorkPlaces.Need(Host.SourceLength, Host.Method, false);
        return b + i;
    }

    bool Large => Host.Method == Method.Preserve && Host.SourceLength > uint.MaxValue;

    int _asked;
    async void Refresh()
    {
        if (_go is null)
            return;
        int mine = ++_asked;
        var (b, i, d) = WorkPlaces.Need(Host.SourceLength, Host.Method, true);
        _table.Children.Clear();
        void R(string n, string v) => _table.Children.Add(Ui.Grid("", "* a", Ui.Say(n), Ui.Say(v, bold: true).Cell(0, 1)).At(8, 6, 8, 0));
        R("결과 목록과 미리보기", "약 " + Text.Size(b) + "부터");
        if (i > 0)
            R("장치 전체 복사본", Text.Size(i));
        R("정밀 검색 임시 저장 (정밀 검색을 할 때만)", "약 " + Text.Size(d));
        R("마지막에 저장할 파일", "고른 파일의 합계");
        _table.Children.Add(Ui.Say("추정이며 보장하는 상한이 아닙니다. 실제로 필요한 공간은 이보다 많거나 적을 수 있어, 검색하는 동안 남은 공간을 계속 확인합니다.", 13, "Sub").At(8, 8, 8, 0));
        _place = null;
        _go.IsEnabled = false;
        _where.Text = "쓸 수 있는 디스크를 확인하는 중입니다";
        _why.Text = _need.Text = "";
        var (devices, guard, need, large, prefer) = (Host.Devices, Host.Guard(), Need(), Large, _custom ?? Host.Settings.WorkRoot);
        List<WorkPlace> list;
        try
        {
            list = await Task.Run(() => WorkPlaces.List(devices, guard, Product.WorkRoot, need, large, prefer));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            list = [];
        }

        if (mine != _asked)
            return; // 기다리는 사이에 다른 것을 골랐다
        _place = list.FirstOrDefault(p => p.Ok);
        _go.IsEnabled = _place is not null;
        if (_place is { } w)
        {
            _where.Text = w.Path;
            _why.Text = $"✓ {w.Reason} 남은 공간 {Text.Size(w.Free)}";
            _why.Ink("Accent");
            _need.Text = $"먼저 필요한 공간은 약 {Text.Size(Need())}입니다.";
        }
        else
        {
            _where.Text = "작업 폴더로 쓸 수 있는 디스크가 없습니다";
            _why.Text = string.Join("\n", list.Select(p => $"{p.Root.TrimEnd('\\')} {p.Reason}"));
            _why.Ink("Danger");
            _need.Text = "원본 장치에 저장하면 되찾을 데이터가 덮어쓰입니다. 외장하드나 USB를 연결한 뒤 바꾸기를 눌러 주세요.";
        }
    }

    async void Change()
    {
        if (await FolderPick.Ask(Shell, (p, n, big) => Host.Guard().Check(p, n, big), "작업 폴더 고르기", Product.WorkRoot, Need(), Large) is { } p)
        {
            _custom = p;
            Refresh();
        }
    }

    async void Start()
    {
        if (_place is not { } w)
            return;
        _go.IsEnabled = false;
        try
        {
            var guard = Host.Guard();
            var v = guard.Check(w.Path, Need(), Large, tryWrite: true);
            if (!v.Ok)
            {
                Shell.Tell("이 폴더는 쓸 수 없습니다", v.Message);
                return;
            }

            string folder = JobShelf.NewFolder(w.Path, Host.SourceName, DateTime.Now);
            var plan = Host.Plan();
            var job = await Task.Run(() => RecoveryJob.Create(Host.Engines, Host.Locator, Host.Devices, folder, plan));
            Host.Attach(job);
            Host.Remember(w.Path);
            Shell.Go(job.NeedsCopy ? new CopyPage(Shell) : new SearchPage(Shell));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Shell.Tell("검색을 시작하지 못했습니다", e.Message, Host.ImagePath is null && Host.Method == Method.Direct ? "장치를 바로 읽을 수 없으면 원본 보존 복구를 골라 주세요." : "");
        }
        finally
        {
            _go.IsEnabled = _place is not null;
        }
    }
}
