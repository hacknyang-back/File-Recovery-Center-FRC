using HackNyang.Frc.Engines;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.App.Pages;
/// <summary>S11 설정. 원본과 같은 디스크를 막는 규칙은 여기에도 끄는 곳이 없다.</summary>
public sealed class SettingsPage : Page
{
    public override string Heading => "설정";

    public SettingsPage(Shell shell) : base(shell)
    {
        var s = Host.Settings;
        var theme = Ui.Wrap();
        foreach (var (t, name) in new[]
        {
            (ThemeChoice.System, "Windows 설정 따름"),
            (ThemeChoice.Light, "밝게"),
            (ThemeChoice.Dark, "어둡게")
        }

        )
            theme.Children.Add(Ui.Choice(Ui.Say(name), "theme", s.Theme == t, _ =>
            {
                s.Theme = t;
                s.Save();
                Look.Apply(Application.Current, t);
            }, "화면 색: " + name).At(r: 8, b: 8));
        var root = Ui.Say(s.WorkRoot ?? "자동으로 고름 (남은 공간이 가장 넓은 디스크)", 14);
        var work = Ui.Grid("", "* a a", root.Middle(), Ui.Press("바꾸기", async () =>
        {
            var guard = new WriteGuard(Host.Locator, Host.Devices, new SourceRef(null, null, []));
            if (await FolderPick.Ask(Shell, (d, n, big) => guard.Check(d, n, big), "작업 폴더 기본 위치", Product.WorkRoot, 1L << 30, false) is { } p)
            {
                s.WorkRoot = p;
                s.Save();
                root.Text = p;
            }
        }, name: "작업 폴더 기본 위치 바꾸기").At(r: 8).Cell(0, 1), Ui.Press("자동으로", () =>
        {
            s.WorkRoot = null;
            s.Save();
            root.Text = "자동으로 고름 (남은 공간이 가장 넓은 디스크)";
        }, name: "작업 폴더를 자동으로 고르기").Cell(0, 2));
        var expert = Ui.Tick("전문가 모드", s.Expert, v =>
        {
            s.Expert = v;
            s.Save();
        }).Id("Expert");
        Content = Ui.Scroll(Body(Ui.Title(Heading).At(b: 18), Ui.Head("화면 색").At(b: 8), theme.At(b: 16), Ui.Head("작업 폴더 기본 위치").At(b: 8), Ui.Card(work).At(b: 6), Ui.Say("찾는 장치와 같은 디스크이면 이 설정과 관계없이 다른 디스크를 고릅니다.", 13, "Sub").At(b: 20), Ui.Head("전문가 모드").At(b: 8), expert.At(b: 4), Ui.Say("장치의 자세한 정보, 찾은 프로그램 이름, 디스크 위치, 검사 도구의 원문, 파일의 SHA-256을 함께 보여 줍니다. 원본과 같은 디스크에 저장하지 못하게 막는 규칙은 전문가 모드에서도 풀리지 않습니다.", 13, "Sub").At(b: 20), Ui.Head("인터넷").At(b: 8), Ui.Say("복구냥은 인터넷에 연결하지 않습니다. 회원가입, 사용 기록 수집, 업데이트 확인이 없습니다.").At(b: 20), Ui.Press("정보와 오픈소스 고지", () => Shell.Go(new AboutPage(Shell))).Id("About").Left()));
    }
}

/// <summary>S13 정보와 오픈소스 고지. 함께 넣은 프로그램의 판, 소스 받는 곳, 라이선스 전문을 보여 준다.</summary>
public sealed class AboutPage : Page
{
    public override string Heading => "정보와 오픈소스 고지";

    public AboutPage(Shell shell) : base(shell)
    {
        var col = Body(Ui.Row(new Image { Source = Mascot.Image, Width = 72, Height = 72 }.At(r: 16), Ui.Col(Ui.Title("복구냥 " + Product.Version), Ui.Say("HackNyang File Recovery Center. 복구냥의 코드는 MIT 라이선스입니다.", 14, "Sub")).Middle()).At(b: 16), Ui.Say("실제로 파일을 찾는 일은 아래의 공개 소프트웨어가 합니다. 복구냥은 이 프로그램들을 따로 실행하고, 결과를 모아 검사하고 보여 줍니다.").At(b: 16));
        foreach (var p in EngineCatalog.Manifest.Packages)
        {
            var pkg = p;
            col.Children.Add(Ui.Card(Ui.Col(Ui.Say($"{p.Name} {p.Version}", 16, bold: true), Ui.Say(p.Note, 14, "Sub").At(t: 2), Ui.Say("라이선스: " + p.License).At(t: 6), Ui.Say("소스 받는 곳: " + p.SourceUrl).At(t: 2), Ui.Press("라이선스 전문 보기", () => Read(pkg)).Left().At(t: 8))).At(b: 10));
        }

        col.Children.Add(Ui.Card(Ui.Col(Ui.Say("그 밖의 부품", 16, bold: true), Ui.Say("엔진에 딸려 온 부품(OpenSSL, libewf, Cygwin 등), .NET 10(MIT, Microsoft), Windows에 들어 있는 SQLite(퍼블릭 도메인)입니다.", 14, "Sub").At(t: 2), Ui.Press("부품 목록과 라이선스 전문 보기", ReadParts).Left().At(t: 8))).At(b: 10));
        Content = Ui.Scroll(col);
    }

    async void Read(EnginePackage p) => await ShowText(p.Name, p.Files.Where(f => f.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && !f.Path.StartsWith("VERSION", StringComparison.Ordinal)).Select(f => Path.Combine(Host.Engines.Root, p.Id, f.Path)));

    async void ReadParts()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "licenses");
        string index = Path.Combine(dir, "README.txt");
        await ShowText("부품", Directory.Exists(dir) ? Directory.GetFiles(dir, "*.txt").Where(f => f != index).Order(StringComparer.Ordinal).Prepend(index) : [index]);
    }

    async Task ShowText(string name, IEnumerable<string> files)
    {
        string text;
        try
        {
            text = string.Join("\n\n────────\n\n", files.Select(File.ReadAllText));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            text = "라이선스 파일을 찾을 수 없습니다. 복구냥을 다시 설치해 주세요.";
        }

        await Shell.Ask(name + " 라이선스", new TextBox { Text = text, IsReadOnly = true, Height = 440, Width = 560, FontFamily = new FontFamily("Consolas, Malgun Gothic"), FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }.Named(name + " 라이선스 전문"), ["닫기"]);
    }
}
