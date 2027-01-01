using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.App.Pages;
/// <summary>배움터. 짧은 글과 만져 볼 수 있는 그림, 그리고 진짜 USB 없이 해 보는 연습.</summary>
public sealed class LearnPage : Page
{
    sealed record Lesson(string Id, string Title, Func<LearnPage, UIElement> Make);
    static readonly Lesson[] All = [new("delete", "파일을 지우면 무엇이 남을까요", p => p.Delete()), new("two", "이름으로 찾기와 내용으로 찾기", p => p.Two()), new("pieces", "조각난 파일은 왜 어려운가요", p => p.Pieces()), new("ssd", "왜 SSD는 어려운가요", p => p.Ssd()), new("trust", "이름이 맞아도 내용이 틀릴 수 있습니다", p => p.Trust()), new("copy", "복사본을 먼저 만드는 까닭", p => p.CopyFirst()), new("backup", "다시 잃지 않으려면", p => p.Backup()), new("practice", "연습 USB로 직접 해 보기", p => p.Practise()),];
    public override string Heading => "배움터";

    readonly ContentControl _area = new()
    {
        Focusable = false
    };
    readonly StackPanel _menu = new();
    string _at;
    public LearnPage(Shell shell, string? open = null) : base(shell)
    {
        _at = open ?? All.FirstOrDefault(l => !Host.Settings.LessonsDone.Contains(l.Id))?.Id ?? All[0].Id;
        Content = Ui.Grid("*", "316 *", new Border { Child = Ui.Scroll(Ui.Col(Ui.Title(Heading).At(16, 20, 12, 4), Ui.Say("한 가지에 1분이면 됩니다.", 13, "Sub").At(16, 0, 12, 12), _menu)) }.Fill("Panel"), Ui.Scroll(_area).Cell(0, 1));
        Open(_at);
    }

    void Open(string id)
    {
        _at = id;
        _menu.Children.Clear();
        foreach (var l in All)
        {
            bool done = Host.Settings.LessonsDone.Contains(l.Id), here = l.Id == id;
            var b = Ui.Press(Ui.Row(Ui.Say(done ? "✓" : "·", 14, "Accent", true).At(r: 8), Ui.Say(l.Title, 14, here ? "Accent" : "Text", here)), () => Open(l.Id), "Link", l.Title + (done ? ", 다 봄" : "")).Id("Lesson_" + l.Id);
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            _menu.Children.Add(b.At(8, 0, 8, 2));
        }

        var now = All.First(l => l.Id == id);
        int n = Array.IndexOf(All, now);
        var body = Body(Ui.Title(now.Title).At(b: 12), now.Make(this));
        if (id != "practice")
            body.Children.Add(Ui.Press("다 봤습니다, 다음으로", () =>
            {
                Host.Settings.LessonsDone.Add(id);
                Host.Settings.Save();
                Open(All[Math.Min(n + 1, All.Length - 1)].Id);
            }, "Primary").Id("LessonDone").Left().At(t: 18));
        _area.Content = body;
    }

    static TextBlock P(string s) => Ui.Say(s, 15).At(b: 10);
    static Border Know(string s) => Ui.Note(Ui.Col(Ui.Say("알게 된 것", 13, "Accent", true).At(b: 2), Ui.Say(s, 15))).At(t: 14);
    static WrapPanel Buttons(params Button[] b)
    {
        var w = Ui.Wrap();
        foreach (var x in b)
            w.Children.Add(x.At(r: 8, b: 8));
        return w.At(t: 12);
    }

    UIElement Delete()
    {
        var v = new ToyView();
        int made = 0;
        Button del = null!, fast = null!;
        var say = Ui.Say("먼저 사진을 저장해 보세요.", 15, "Accent", true);
        void Now()
        {
            v.Paint();
            v.ClearFound();
            del.IsEnabled = v.Toy.Names.Any(n => !n.Deleted);
            fast.IsEnabled = v.Toy.Names.Any(n => n.Deleted);
        }

        void Add(string name, int size, string word)
        {
            if (!v.Toy.Save(name, size))
            {
                say.Text = "빈칸이 모자랍니다. 파일을 지우거나 처음부터 다시 해 보세요.";
                return;
            }

            made++;
            Now();
            say.Text = word;
        }

        del = Ui.Press("맨 앞 파일 지우기", () =>
        {
            v.Toy.Delete(v.Toy.Names.First(n => !n.Deleted).File);
            Now();
            say.Text = "이름에 줄이 그어지고 칸이 점선이 됐습니다. 그런데 칸 속 글자는 그대로입니다. 빠른 검색을 눌러 보세요.";
        });
        fast = Ui.Press("빠른 검색", () =>
        {
            v.Show("빠른 검색 결과", v.Toy.Quick());
            say.Text = "줄이 그어진 이름이 가리키는 칸을 다시 읽었습니다. 이제 새 파일을 저장하고 다시 검색해 보세요.";
        }, "Primary");
        Now();
        return Ui.Col(P("파일을 지워도 내용은 바로 사라지지 않습니다. 이름 기록에 줄을 긋고, 그 자리를 \"써도 되는 빈칸\"이라고 적을 뿐입니다. 아래 칸을 직접 눌러 확인해 보세요."), say.At(b: 10), v, Buttons(Ui.Press("사진 저장 (6칸)", () => Add($"사진 {made + 1}", 6, "사진이 여섯 칸에 담겼습니다. 이제 지워 보세요.")), del, fast, Ui.Press("새 파일 저장 (3칸)", () => Add($"새 파일 {made + 1}", 3, "빈칸 가운데 맨 앞부터 채웠습니다. 지운 파일의 칸이 바뀌었나요? 빠른 검색을 다시 눌러 보세요.")), Ui.Press("처음부터", () =>
        {
            v.Reset();
            made = 0;
            Now();
            say.Text = "먼저 사진을 저장해 보세요.";
        })), Know("지운 직후에는 되찾을 수 있지만, 새 파일이 그 칸을 덮으면 되찾을 수 없습니다. 그래서 파일을 잃어버리면 그 장치에 아무것도 저장하지 말아야 합니다."));
    }

    /// <summary>정해진 순서로 한 걸음씩 보여 주는 그림.</summary>
    static UIElement Steps(ToyView v, params (string Button, string Say, Action<ToyView> Do)[] steps)
    {
        int at = 0;
        var say = Ui.Say("아래 단추를 차례로 눌러 보세요.", 15, "Accent", true);
        Button go = null!;
        go = Ui.Press("1. " + steps[0].Button, () =>
        {
            if (at >= steps.Length)
            {
                v.Reset();
                at = 0;
                say.Text = "아래 단추를 차례로 눌러 보세요.";
            }
            else
            {
                v.ClearFound();
                steps[at].Do(v);
                v.Paint();
                say.Text = steps[at].Say;
                at++;
            }

            Label();
            Ui.Announce(v, say.Text);
        }, "Primary").Id("Step");
        void Label()
        {
            string t = at >= steps.Length ? "처음부터 다시" : $"{at + 1}. {steps[at].Button}";
            go.Content = t;
            go.Named(t);
        }

        return Ui.Col(say.At(b: 10), v, go.Left().At(t: 12));
    }

    UIElement Two() => Ui.Col(P("빠른 검색은 이름 기록을 읽습니다. 이름과 폴더까지 되찾지만, 기록이 사라지면 아무것도 못 찾습니다. 정밀 검색은 이름 기록을 보지 않고 칸을 처음부터 훑어 \"파일의 첫 조각처럼 생긴 것\"을 찾습니다."), Steps(new ToyView(), ("사진 둘 저장", "사진 두 장을 저장했습니다.", v =>
    {
        v.Toy.Save("바다", 6);
        v.Toy.Save("산", 5);
    }
    ), ("빠르게 포맷", "이름 기록이 통째로 비었습니다. 칸 속 내용은 그대로입니다.", v => v.Toy.Format()), ("빠른 검색", "이름 기록이 비어 있어 찾은 것이 없습니다.", v => v.Show("빠른 검색 결과", v.Toy.Quick())), ("정밀 검색", "내용은 찾았지만 이름은 알 수 없습니다.", v => v.Show("정밀 검색 결과", v.Toy.Deep()))), P("실제 시험에서도 같은 일이 일어났습니다. 포맷한 이미지에서 정밀 검색은 사진을 찾아냈지만 원래 이름은 하나도 알 수 없었습니다. 그래서 복구냥은 두 방법을 모두 쓰고 결과를 합치지 않습니다.").At(t: 14), Know("이름을 아는 방법과 내용을 아는 방법은 다릅니다. 두 결과가 같은 자리에서 나와도 같은 파일이라고 단정하지 않습니다."));
    UIElement Pieces() => Ui.Col(P("빈칸이 이어져 있지 않으면 파일은 여러 조각으로 나뉘어 저장됩니다. 쓰고 있을 때는 순서 기록이 있어 괜찮지만, 지우고 나면 그 기록이 사라지는 방식(FAT32, exFAT)이 많습니다."), Steps(new ToyView(), ("파일 셋 저장", "파일 세 개가 나란히 있습니다.", v =>
    {
        v.Toy.Save("메모", 4);
        v.Toy.Save("음악", 6);
        v.Toy.Save("노래", 5);
    }
    ), ("가운데 파일 지우기", "가운데에 여섯 칸이 비었습니다.", v => v.Toy.Delete(2)), ("큰 영상 저장 (12칸)", "앞의 여섯 칸에 먼저 담고 나머지는 뒤에 담았습니다. 두 조각이 됐습니다.", v => v.Toy.Save("영상", 12)), ("영상 지우고 정밀 검색", "정밀 검색은 첫 조각 뒤가 그대로 이어진다고 보고 읽습니다. 그래서 다른 파일(노래)의 칸이 섞였습니다.", v =>
    {
        v.Toy.Delete(4);
        v.Show("정밀 검색 결과", v.Toy.Deep());
    }
    )), P("영상은 커서 조각나기 쉽습니다. 시험 이미지에서도 이어진 파일은 모두 되찾았지만, 조각난 FAT32 파일은 44개 중 21개가 틀린 내용이었습니다.").At(t: 14), Know("파일이 나왔다고 해서 맞는 내용이라는 뜻은 아닙니다. 그래서 복구냥은 파일 속까지 풀어 보고 상태를 따로 적습니다."));
    UIElement Ssd() => Ui.Col(P("SSD는 빈칸을 미리 비워 두어야 빨리 쓸 수 있습니다. Windows는 파일을 지우면 SSD에게 \"이 칸은 이제 안 씁니다\"라고 알려 주는데, 이것을 TRIM이라고 합니다. SSD는 그 말을 듣고 잠시 뒤 스스로 칸을 비웁니다."), Steps(new ToyView(true), ("사진 저장", "사진이 여섯 칸에 담겼습니다.", v => v.Toy.Save("사진", 6)), ("지우기", "아직은 하드디스크와 똑같이 내용이 남아 있습니다.", v => v.Toy.Delete(1)), ("잠시 기다리기 (TRIM)", "SSD가 스스로 칸을 비웠습니다. 아무도 새 파일을 저장하지 않았는데도 사라졌습니다.", v => v.Toy.Trim()), ("빠른 검색", "이름은 남아 있지만 내용은 비었습니다. 정밀 검색으로도 찾을 내용이 없습니다.", v => v.Show("빠른 검색 결과", v.Toy.Quick()))), P("언제 비우는지는 SSD마다 다르고, USB로 연결하면 TRIM이 전해지지 않기도 합니다. 그래서 복구냥은 \"안 됩니다\"라고 단정하지 않고, 찾아본 다음 내용이 비어 있는 파일이 몇 개인지 알려 줍니다.").At(t: 14), Know("이름이 나왔는데 내용이 모두 0이면 이미 비워진 것입니다. 어떤 프로그램으로도 되돌릴 수 없으니, 비싼 프로그램을 사기 전에 이 표시를 확인하세요."));
    UIElement Trust()
    {
        var a = new TextBox
        {
            Text = "바다에서 찍은 사진",
            FontSize = 15,
            Padding = new Thickness(8, 6, 8, 6)
        }.Named("처음 내용").Id("HashA");
        var b = new TextBox
        {
            Text = "바다에서 찍은 사잔",
            FontSize = 15,
            Padding = new Thickness(8, 6, 8, 6)
        }.Named("되찾은 내용").Id("HashB");
        var ha = Ui.Say("", 13, "Sub");
        var hb = Ui.Say("", 13, "Sub");
        var same = Ui.Say("", 15, bold: true).Id("HashSame");
        ha.FontFamily = hb.FontFamily = new FontFamily("Consolas");
        void Calc()
        {
            string S(string t) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(t)));
            ha.Text = S(a.Text);
            hb.Text = S(b.Text);
            bool eq = ha.Text == hb.Text;
            same.Text = eq ? "두 해시가 같습니다. 내용이 한 글자도 다르지 않습니다." : "두 해시가 다릅니다. 어딘가 한 글자라도 다릅니다.";
            same.Ink(eq ? "Accent" : "Suspect");
        }

        a.TextChanged += (_, _) => Calc();
        b.TextChanged += (_, _) => Calc();
        Calc();
        return Ui.Col(P("지운 사진의 이름 기록은 멀쩡한데 그 자리에 다른 파일이 저장됐다면, \"바다.jpg\"라는 이름을 달고 엉뚱한 내용이 나옵니다. 이름, 크기, 폴더가 모두 맞아도 그렇습니다."), Steps(new ToyView(), ("사진 저장하고 지우기", "사진을 저장했다가 지웠습니다.", v =>
        {
            v.Toy.Save("바다.jpg", 6);
            v.Toy.Delete(1);
        }
        ), ("새 파일 저장", "같은 자리에 새 파일이 담겼습니다.", v => v.Toy.Save("새 파일", 4)), ("빠른 검색", "이름은 \"바다.jpg\"지만 여섯 칸 중 네 칸이 다른 파일의 내용입니다.", v => v.Show("빠른 검색 결과", v.Toy.Quick()))), Ui.Head("내용이 같은지는 어떻게 알까요").At(t: 20, b: 6), P("시험에서는 처음 파일의 해시(SHA-256)를 적어 두었다가 견줍니다. 해시는 내용을 짧은 글자로 줄인 지문입니다. 한 글자만 바꿔 보세요."), Ui.Card(Ui.Col(Ui.Say("처음 내용", 13, "Sub"), a, ha.At(t: 2, b: 10), Ui.Say("되찾은 내용", 13, "Sub"), b, hb.At(t: 2, b: 10), same)), P("하지만 진짜로 파일을 잃어버렸을 때는 처음 해시가 없습니다. 그래서 복구냥은 파일을 끝까지 풀어 보고, 말이 안 되는 곳이 없으면 \"검사 통과\"라고 적습니다.").At(t: 14), Ui.Card(Ui.Col(Ui.Row(Ui.Badge(Store.Shown.Passed).At(r: 12), Ui.Say("끝까지 풀어 봤고 문제를 찾지 못함")).At(b: 6), Ui.Row(Ui.Badge(Store.Shown.Suspect).At(r: 12), Ui.Say("깨졌을 가능성이 있음")).At(b: 6), Ui.Row(Ui.Badge(Store.Shown.Unknown).At(r: 12), Ui.Say("전체를 검사하지 않았거나 검사할 수 없음")))), Know("\"검사 통과\"는 \"처음과 똑같다\"가 아니라 \"문제를 찾지 못했다\"입니다. 중요한 파일은 직접 열어 확인해야 합니다."));
    }

    UIElement CopyFirst()
    {
        UIElement Box(string t, string s) => Ui.Card(Ui.Col(Ui.Say(t, 16, bold: true).At(b: 4), Ui.Say(s, 14, "Sub")));
        UIElement Arrow(string t) => Ui.Col(Ui.Say(t, 12, "Sub").Center(), Ui.Say("→", 22, "Accent", true).Center()).Middle();
        return Ui.Col(P("USB를 꽂기만 해도 Windows는 그 장치에 무언가를 적습니다. 시험용 디스크를 평소처럼 연결만 했을 때 내용이 바뀐 곳(섹터)이 35개였습니다. 어떤 프로그램도 실행하지 않았는데도 그랬습니다."), Ui.Grid("", "* 90 * 90 *", Box("원본 USB", "처음부터 끝까지 한 번만 읽습니다."), Arrow("복사").Cell(0, 1), Box("복사본 (이미지)", "해시를 적어 둡니다. 원본은 뽑아 두어도 됩니다.").Cell(0, 2), Arrow("검색").Cell(0, 3), Box("찾은 파일", "몇 번을 다시 찾아도 원본은 그대로입니다.").Cell(0, 4)), P("복사본의 해시를 적어 두면, 나중에 다시 계산해 같은 값이 나오는지로 복사본이 그동안 바뀌지 않았다는 것을 보일 수 있습니다. 디지털 증거를 다루는 사람들도 이렇게 합니다.").At(t: 14), P("대신 원본만큼 큰 빈 공간과 시간이 필요합니다. 그래서 복구냥은 급하지 않은 파일에는 일반 복구를, 다시 구할 수 없는 자료에는 원본 보존 복구를 권합니다."), Know("원본을 덜 건드릴수록 다시 해 볼 기회가 남습니다. 중요한 자료라면 복사본부터 만드세요."));
    }

    UIElement Backup() => Ui.Col(P("복구는 마지막 수단이고, 늘 되는 것도 아닙니다. 가장 확실한 복구는 다른 곳에 있는 같은 파일입니다."), Ui.Grid("", "* 12 * 12 *", Big("3", "같은 파일을 세 벌 둡니다. 원본 하나와 사본 둘입니다."), Big("2", "서로 다른 두 종류의 저장장치에 둡니다. 한 디스크의 두 폴더는 한 벌과 같습니다.").Cell(0, 2), Big("1", "그중 한 벌은 다른 장소에 둡니다. 집에 문제가 생겨도 남습니다.").Cell(0, 4)), P("사본은 가끔 열어 봐야 합니다. 열리지 않는 사본은 없는 것과 같습니다. 카메라 카드는 PC에 옮긴 것을 확인한 뒤에 포맷하세요.").At(t: 14), Know("USB와 SD카드는 옮기는 도구이지 보관하는 곳이 아닙니다."));
    static UIElement Big(string n, string s) => Ui.Card(Ui.Col(Ui.Say(n, 40, "Accent", true), Ui.Say(s)));
    // ── 연습 ──
    UIElement Practise()
    {
        var go = Ui.Press("연습 USB 만들고 찾기", () => StartPractice(false), "Primary").Id("StartPractice");
        return Ui.Col(Ui.Card(Ui.Col(Ui.Head("3분 연습 · 여행 사진 다섯 장"),
            P("같은 이름의 두 사진을 비교하고, 작은 사진만 남은 파일과 덮어쓴 사진을 찾아보세요. 함께 찾은 일정표가 최신 판인지도 생각해 보세요."),
            Ui.Press("여행 사진 찾기", () => StartPractice(true), "Primary").Id("TripPractice").Left())).At(b: 16),
            Ui.Head("기본 연습"), P("진짜 USB 없이 처음부터 끝까지 해 봅니다. 복구냥이 작은 가짜 USB(이미지 파일)를 만들고, 그 안에 사진 네 장과 문서를 저장했다가 다섯 개를 지웁니다. 어떤 것은 조각내고, 어떤 것은 일부를 덮어씁니다."), Ui.Card(Ui.Col(Ui.Say("이렇게 해 보세요", 16, bold: true).At(b: 6), Ui.Say("1. 빠른 검색이 끝나면 파일마다 상태가 어떻게 다른지 봅니다."), Ui.Say("2. 손상 의심 사진을 골라 미리보기와 \"왜 이렇게 판단했나요\"를 읽습니다.").At(t: 4), Ui.Say("3. 위쪽의 정답 보기를 눌러 내 생각과 견줍니다.").At(t: 4), Ui.Say("4. 정밀 검색도 해 보고, 같은 사진이 이름 없이 또 나오는 것을 확인합니다.").At(t: 4), Ui.Say("5. 고른 파일을 저장하고 작업 보고서를 열어 봅니다.").At(t: 4))).At(b: 14), Ui.Say("가짜 USB는 작업 폴더 안의 파일 하나이고, 이 PC의 진짜 USB나 디스크는 읽지 않습니다. 끝나면 작업 목록에서 지울 수 있습니다.", 13, "Sub").At(b: 14), go.Left());
    }

    async void StartPractice(bool trip)
    {
        if (!await Shell.CloseJob())
            return;
        IsEnabled = false;
        string? made = null;
        try
        {
            var guard = new WriteGuard(Host.Locator, Host.Devices, new SourceRef(null, null, []));
            var place = (await Task.Run(() => WorkPlaces.List(Host.Devices, guard, Product.WorkRoot, 1L << 30, false, Host.Settings.WorkRoot))).FirstOrDefault(p => p.Ok) ?? throw new IOException("작업 폴더로 쓸 수 있는 디스크가 없습니다.");
            var v = guard.Check(place.Path, 1L << 30, false, tryWrite: true);
            if (!v.Ok)
                throw new IOException(v.Message);
            string disk = Path.GetPathRoot(Path.GetFullPath(place.Path))!.TrimEnd('\\');
            if (await Shell.Ask("연습 파일을 만들까요?", [$"{disk} 드라이브에 연습용 파일 약 {Text.Size(Practice.Size)}를 새로 씁니다.", $"되찾을 파일이 {disk} 드라이브에 있었다면 연습하지 마세요. 새로 쓰는 자리에 지운 파일이 있었다면 그 파일은 되찾을 수 없습니다.", "만들 곳: " + place.Path], ["만들고 시작", "그만두기"]) != 0)
                return;
            var photos = Enumerable.Range(0, trip ? 5 : 4).Select(Photo).ToList();
            byte[] small = trip ? SmallPhoto() : [];
            string folder = JobShelf.NewFolder(place.Path, "연습 USB", DateTime.Now);
            made = folder;
            using var root = new SafeRoot(guard, folder);

            string image = Path.Combine(folder, Practice.FileName);
            var (job, answers) = await Task.Run(() =>
            {
                root.Recheck();
                var a = trip ? Practice.Trip(image, photos, small) : Practice.Create(image, photos);
                return (RecoveryJob.Create(Host.Engines, Host.Locator, Host.Devices, folder, JobPlan.ForImage(image, Situation.Deleted, Enum.GetValues<Store.FileKind>()) with { Practice = true, SourceName = "연습 USB" }), a);
            });
            made = null;
            job.Store.Set("practice", System.Text.Json.JsonSerializer.Serialize(answers));
            Host.Attach(job);
            Host.ImagePath = image;
            Host.Kinds.UnionWith(Enum.GetValues<Store.FileKind>());
            Host.Remember(place.Path);
            Host.Settings.LessonsDone.Add("practice");
            Host.Settings.Save();
            Shell.Go(new SearchPage(Shell));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or Native.SqliteException)
        {
            Shell.Tell("연습을 시작하지 못했습니다", e.Message);
            if (made is not null)
                try
                {
                    File.Delete(Path.Combine(made, Practice.FileName));
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException)
                {
                }
        }
        finally
        {
            IsEnabled = true;
        }
    }

    /// <summary>연습용 사진을 그 자리에서 그린다. 남의 사진을 넣지 않으려고 그림으로 만든다.</summary>
    static byte[] SmallPhoto()
    {
        using var input = new MemoryStream(Photo(4));
        var frame = BitmapFrame.Create(input);
        var encoder = new JpegBitmapEncoder { QualityLevel = 75 };
        encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(frame, new ScaleTransform(0.2, 0.2))));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    internal static byte[] Photo(int n)
    {
        const int W = 1280, H = 853;
        var v = new DrawingVisual();
        using (var d = v.RenderOpen())
        {
            LinearGradientBrush G(string a, string b) => new((Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), 90);
            Brush B(string c) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
            var r = new Random(n + 1);
            d.DrawRectangle(n switch
            {
                0 => G("#8EC9F0", "#E9F5FB"),
                1 => G("#F6B26B", "#FBE5C8"),
                2 => G("#CFE8E2", "#F7FBF9"),
                _ => G("#2B2F63", "#D96C6C")
            }, null, new Rect(0, 0, W, H));
            void Hill(double y, double amp, string c, double f)
            {
                var g = new StreamGeometry();
                using (var s = g.Open())
                {
                    s.BeginFigure(new Point(0, H), true, true);
                    for (int x = 0; x <= W; x += 20)
                        s.LineTo(new Point(x, y + Math.Sin(x * f + n) * amp + Math.Sin(x * f * 2.7) * amp / 3), true, false);
                    s.LineTo(new Point(W, H), true, false);
                }

                d.DrawGeometry(B(c), null, g);
            }

            if (n == 0)
            {
                d.DrawEllipse(B("#FFE08A"), null, new Point(980, 170), 70, 70);
                Hill(480, 6, "#3D8FBF", 0.02);
                Hill(560, 9, "#2C7AAA", 0.024);
                Hill(660, 12, "#1F6590", 0.018);
                Hill(790, 10, "#E9D3A3", 0.01);
            }
            else if (n == 1)
            {
                d.DrawEllipse(B("#FFF3C4"), null, new Point(320, 230), 60, 60);
                Hill(420, 90, "#8C6A8E", 0.006);
                Hill(540, 70, "#6B4F75", 0.009);
                Hill(680, 40, "#3F3150", 0.012);
            }
            else if (n == 2)
            {
                Hill(720, 14, "#8FBF9F", 0.01);
                d.DrawImage(Mascot.Card, new Rect(390, 170, 500, 500));
            }
            else
            {
                for (int i = 0; i < 90; i++)
                    d.DrawEllipse(Brushes.White, null, new Point(r.Next(W), r.Next(420)), 1 + r.NextDouble() * 1.6, 1 + r.NextDouble() * 1.6);
                Hill(600, 50, "#1B1D3F", 0.008);
                Hill(720, 25, "#101228", 0.013);
            }

            for (int i = 0; i < 2600; i++)
                d.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)r.Next(8, 34), (byte)r.Next(256), (byte)r.Next(256), (byte)r.Next(256))), null, new Point(r.Next(W), r.Next(H)), r.Next(2, 9), r.Next(2, 9)); // 사진처럼 잔무늬를 넣어 조각이 섞였을 때 눈에 띄게 한다
        }

        var bmp = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var e = new JpegBitmapEncoder
        {
            QualityLevel = 88
        };
        e.Frames.Add(BitmapFrame.Create(bmp));
        using var m = new MemoryStream();
        e.Save(m);
        return m.ToArray();
    }
}
