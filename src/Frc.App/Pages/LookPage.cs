using HackNyang.Frc.Jobs;
using HackNyang.Frc.Media;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App.Pages;
/// <summary>S10. 한 파일을 크게 보거나 관련 후보 둘을 나란히 본다. 어느 쪽이 맞는지는 골라 주지 않는다.</summary>
public sealed class LookPage : Page
{
    public override int Step => 5;
    public override string Heading => _b is null ? "크게 보기" : "나란히 보기";

    readonly ResultPage _back;
    readonly Candidate? _b;
    readonly CancellationTokenSource _life = new();
    public LookPage(Shell shell, ResultPage back, Candidate a, Candidate? b = null) : base(shell)
    {
        _back = back;
        _b = b;
        var job = Host.Job!;
        UIElement One(Candidate c)
        {
            var box = new Border
            {
                CornerRadius = new CornerRadius(8),
                Child = Ui.Say("미리보기를 준비하는 중", 14, "Sub").Center()
            }.Fill("Panel");
            Fill(box, job, c, 1280, _life.Token);
            var facts = new Border
            {
                MaxHeight = 260,
                Child = Ui.Scroll(Facts(Shell, job, c, () =>
                {
                }, null, _life.Token))
            };
            return Ui.Grid("* a", "*", box, facts.At(t: 12).Cell(1));
        }

        var body = b is null ? Ui.Grid("*", "*", One(a)) : Ui.Grid("*", "* 24 *", One(a), One(b).Cell(0, 2));
        var head = Ui.Grid("", "* a", Ui.Title(Heading), Ui.Press("목록으로", Back, "Primary").Id("Back").Cell(0, 1));
        string? hint = b is null ? null : Compare(a, b);
        Content = Ui.Grid("a a *", "*", head.At(b: 10), (hint is null ? new Border() : Ui.Note(hint).At(b: 12)).Cell(1), body.Cell(2)).At(28, 18, 28, 18);
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                Back();
                e.Handled = true;
            }
        };
    }

    void Back() => Shell.Go(_back);
    public override void Leave() => _life.Cancel();
    static string Compare(Candidate a, Candidate b)
    {
        static string One(string side, Candidate c) => $"{side}은 {(c.NameState == NameState.None ? "원래 이름이 없고" : "원래 이름이 있고")} \"{c.DisplayLabel}\"입니다.";
        if (a.Start != b.Start || a.Start < 0)
            return a.Size == b.Size && a.Sha256 is { Length: 64 } && a.Sha256 == b.Sha256
                ? "크기와 SHA-256이 같습니다. 서로 다른 위치와 이름은 그대로 남습니다."
                : "이름이 같아도 내용은 다를 수 있습니다. 촬영일과 사진을 비교하세요.";
        return $"{(a.Size == b.Size ? "같은 자리, 같은 크기의 두 결과입니다." : "같은 자리에서 시작하는 두 결과입니다.")} {One("왼쪽", a)} {One("오른쪽", b)} 복구냥은 어느 쪽이 맞는지 정하지 않습니다. 둘 다 저장할 수 있습니다.";
    }

    /// <summary>미리보기를 채운다. 그림은 격리된 프로그램이 풀어 준 점들만 받아 그린다.</summary>
    public static async void Fill(Border box, RecoveryJob job, Candidate c, int side, CancellationToken ct)
    {
        void Words(string s) => box.Child = Ui.Say(s, 14, "Sub").Center().At(12, 12, 12, 12);
        try
        {
            if (!job.Readable(c))
            {
                Words(job.SourceBlocked ?? "미리 볼 수 없습니다.");
                return;
            }

            if (c.Size == 0)
            {
                Words("내용이 없는 파일입니다.");
                return;
            }

            if (c.Marks.HasFlag(Mark.AllZero))
            {
                Words("내용이 모두 0으로 비어 있습니다.");
                return;
            }

            if ((c.Kind == FileKind.Video || c.Extension == ".gif") && Thumbs.Can(c))
            {
                int Parts = c.Extension == ".gif" && side < 1000 ? 1 : 6;
                var film = new System.Windows.Controls.Primitives.UniformGrid
                {
                    Columns = Parts == 1 ? 1 : 3
                };
                int got = 0;
                for (int i = 0; i < Parts && !ct.IsCancellationRequested; i++)
                {
                    var p = await job.Thumbs.GetAsync(c, side >= 1000 ? 480 : 200, i, Parts, ct);
                    if (p is null)
                    {
                        if (c.Extension == ".gif") break;
                        continue;
                    }
                    got++;
                    film.Children.Add(new Image { Source = Ui.Image(p), Margin = new Thickness(2) }.Named($"영상 장면 {got}"));
                    if (got == 1)
                        box.Child = Ui.Grid("* a", "*", film, Ui.Say("장면 미리보기는 일부만 확인한 것입니다.", 12, "Sub").At(6, 2, 6, 4).Cell(1));
                }

                if (got == 0 && !ct.IsCancellationRequested)
                    Words("장면을 보여 줄 수 없습니다.");
                return;
            }

            if (Thumbs.Can(c))
            {
                var p = await job.Thumbs.GetAsync(c, side, 0, 1, ct);
                if (ct.IsCancellationRequested)
                    return;
                if (p is null)
                    Words(c.Extension == ".pdf" ? "문서 판독기가 없거나 보호된 문서, 128MB 초과 또는 손상된 페이지입니다." : "미리 볼 수 없습니다. 호환되는 판독기가 없거나 사진이 손상됐을 수 있습니다.");
                else if (side < 1000)
                {
                    var image = new Image { Source = Ui.Image(p), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }.Named("미리보기 그림");
                    box.Child = Ui.Grid("* a", "*", image, Ui.Say(p.Embedded ? "작은 미리보기만 읽었어요" : "축소 미리보기 · 전체 내용은 별도 확인", 12, "Sub").Cell(1));
                }
                else
                    Viewer(box, job, c, p, side, ct);
                return;
            }

            if (await job.Thumbs.TextAsync(c, ct) is { } text)
            {
                if (!ct.IsCancellationRequested)
                    box.Child = Ui.Scroll(new TextBox { Text = JobReport.SafeLines(text), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), FontSize = 13, Padding = new Thickness(8) }.Named("글자 미리보기"));
                return;
            }

            Words("이 형식은 미리보기를 만들지 않습니다. 저장한 뒤 직접 열어 확인해 주세요.");
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or Engines.EngineMissingException)
        {
            if (!ct.IsCancellationRequested)
                Words("미리보기를 만들지 못했습니다.");
        }
    }

    static void Viewer(Border box, RecoveryJob job, Candidate c, Picture first, int side, CancellationToken ct)
    {
        int page = 0;
        var image = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }.Named("미리보기 그림");
        var scroll = new ScrollViewer { Content = image, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var label = Ui.Say("", 13, "Sub").Middle();
        var controls = Ui.Wrap();
        bool zoom = false;
        async void Load(int next, bool large)
        {
            if (next < 0 || next >= first.Pages || !controls.IsEnabled) return;
            controls.IsEnabled = false;
            try
            {
                var p = await job.Thumbs.GetAsync(c, large ? 4096 : side, next, 1, ct);
                if (ct.IsCancellationRequested) return;
                if (p is null)
                {
                    label.Text = $"{next+1}쪽을 읽지 못했습니다.";
                    image.Source = null;
                    return;
                }
                page = next;
                zoom = large;
                image.Source = Ui.Image(p);
                image.Stretch = zoom ? Stretch.None : Stretch.Uniform;
                scroll.HorizontalScrollBarVisibility = scroll.VerticalScrollBarVisibility = zoom ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
                scroll.ScrollToHome();
                label.Text = (p.Embedded ? "작은 미리보기만 읽었어요 · " : "") + $"{page+1}/{p.Pages}쪽 · 표시 {p.Width} × {p.Height}";
            }
            finally { controls.IsEnabled = true; }
        }
        if (first.Pages > 1)
        {
            controls.Children.Add(Ui.Press("이전 쪽", () => Load(page-1, zoom)));
            controls.Children.Add(Ui.Press("다음 쪽", () => Load(page+1, zoom)));
        }
        controls.Children.Add(Ui.Press("확대 / 맞춤", () => Load(page, !zoom), "Link").Id("ToggleZoom"));
        controls.Children.Add(label);
        box.Child = Ui.Grid("* a", "*", scroll, controls.Cell(1));
        Load(0, false);
    }

    static string Range(Candidate c) => c.State switch
    {
        CheckState.FullPassed => "전체",
        CheckState.SamplePassed => "여러 구간",
        CheckState.PreviewOnly => "미리보기",
        CheckState.FormatOnly => "형식",
        CheckState.NotChecked => "아직 안 함",
        CheckState.CannotCheck => "검사할 수 없음",
        _ => "오류를 만난 곳까지"
    };
    static string Explain(Candidate c) => c.State switch
    {
        CheckState.NotChecked => "아직 검사하지 않았습니다.",
        CheckState.FormatOnly => "파일 종류만 확인했습니다. 내용이 온전한지는 아직 모릅니다.",
        CheckState.PreviewOnly => "미리보기는 보이지만 일부만 확인한 것입니다. 전체가 온전한지는 아직 모릅니다.",
        CheckState.SamplePassed => "파일의 여러 구간을 골라 검사했고 그 구간에는 오류가 없었습니다. 검사하지 않은 구간은 알 수 없습니다.",
        CheckState.FullPassed => "파일 전체를 검사했고 오류가 없었습니다. 다만 지워지기 전과 완전히 같은지는 알 수 없습니다.",
        CheckState.PartlyDamaged => "파일의 일부가 깨졌을 가능성이 있습니다.",
        CheckState.CannotOpen => "파일을 열 수 없습니다. 저장해도 쓸 수 없을 가능성이 높습니다.",
        _ => "복구냥이 검사할 수 없는 종류의 파일입니다. 저장한 뒤 직접 열어 확인해 주세요."
    };
    public static StackPanel Facts(Shell shell, RecoveryJob job, Candidate c, Action again, Action<Candidate>? compare, CancellationToken ct)
    {
        var row = new ResultRow(null!, 0, c);
        var col = new StackPanel();
        void F(string k, string? v)
        {
            if (!string.IsNullOrEmpty(v))
                col.Children.Add(Ui.Grid("", "92 *", Ui.Say(k, 13, "Sub"), Ui.Say(v, 13).Cell(0, 1)).At(t: 3));
        }

        var name = Ui.Say(row.Name, 16, bold: true).At(t: 10, b: 4);
        name.FontStyle = row.Slant;
        if (c.NameState == NameState.None)
            name.ToolTip = "원래 이름을 찾지 못해 복구냥이 지은 이름입니다.";
        col.Children.Add(name);
        col.Children.Add(Ui.Badge(c.PhotoOnly ? Shown.Unknown : c.Shown, c.DisplayLabel).At(b: 4));
        col.Children.Add(Ui.Say(c.Shown switch
        {
            Shown.Passed when c.PhotoOnly => "사진은 읽었지만 제조사 자료는 확인하지 못했어요.",
            Shown.Passed => "내용을 끝까지 읽었어요",
            Shown.Suspect => "손상 징후가 있어요",
            _ => c.State is CheckState.SamplePassed or CheckState.PreviewOnly ? "일부만 확인돼요" : "확인이 더 필요해요"
        }, 14, "Sub").At(b: 6));
        F("이름 근거", c.NameState switch { NameState.None => "내용에서 찾아 새로 붙인 이름", NameState.Guessed => "지운 목록에서 추정", _ => "파일시스템 기록" });
        if (c.Extension == ".pdf" && c.Carved)
            col.Children.Add(Ui.Note("열리는 이전 판일 수 있어요. 마지막 페이지와 수정 내용을 확인하세요.", "Suspect").At(b: 6));
        F("시작 위치", c.Start >= 0 ? $"{c.Start:N0}바이트" : "알 수 없음");
        F("크기", Text.Size(c.Size));
        F("촬영 날짜", c.Taken?.ToString("yyyy-MM-dd HH:mm"));
        F("카메라", c.Camera is null ? null : JobReport.SafeText(c.Camera));
        F("해상도", c.Width > 0 ? $"{c.Width} × {c.Height}" : null);
        F("재생 시간", c.Duration > 0 ? TimeSpan.FromSeconds(c.Duration).ToString(c.Duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss") : null);
        F("코덱", c.Codec);
        F("수정 날짜", row.When);
        if (DateTime.TryParse(job.View.Get("created"), out var started))
            F("복구 작업 시작", started.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        F("원래 위치", row.Folder);
        F("찾은 방법", shell.Host.Settings.Expert ? row.Found : c.Carved ? "내용으로 찾음" : "이름 기록으로 찾음");
        F("저장한 곳", c.Saved is null ? null : File.Exists(c.Saved) ? c.Saved : "저장했지만 그 위치에 지금은 없습니다");
        if (c.Marks.HasFlag(Mark.Risky))
            col.Children.Add(Ui.Note("실행할 수 있는 파일입니다. 저장한 뒤 열기 전에 백신으로 검사해 주세요.", "Suspect").At(t: 8));
        var why = Ui.Col(Ui.Say(Explain(c)).At(t: 6), c.Reason is null ? null : Ui.Say(JobReport.SafeText(c.Reason)).At(t: 4), Ui.Say("검사한 범위: " + Range(c), 13, "Sub").At(t: 4), c.Marks.HasFlag(Mark.ChecksumOk) ? Ui.Say("내부 확인 값 일치: 파일 속에 든 확인 값과 내용이 맞습니다.", 13, "Sub").At(t: 2) : null, c.NameState == NameState.Guessed ? Ui.Say("이름과 내용의 연결: 추정", 13, "Sub").At(t: 2) : null, Ui.Say("\"검사 통과\"도 지워지기 전과 완전히 같다는 보장은 아닙니다.", 13, "Sub").At(t: 2));
        if (shell.Host.Settings.Expert)
        {
            why.Children.Add(Ui.Say($"내부 상태 {c.State}, 도구 {c.Tool ?? "없음"}, 표시 {c.Marks}", 12, "Sub").At(t: 4));
            if (c.RawMessage is not null)
                why.Children.Add(Ui.Say(JobReport.SafeText(c.RawMessage), 12, "Sub"));
            if (c.Sha256 is not null)
                why.Children.Add(Ui.Say("SHA-256 " + c.Sha256, 12, "Sub"));
        }

        col.Children.Add(new Expander { Header = Ui.Say("왜 이렇게 판단했나요"), Content = why, IsExpanded = c.Shown != Shown.Unknown || c.Reason is not null }.Named("왜 이렇게 판단했나요").At(t: 10));
        try
        {
            if (compare is not null)
            {
                var matches = job.View.WithSameName(c).Concat(job.View.SameBytes(c)).DistinctBy(x => x.Id);
                foreach (var other in matches.Where(o => c.Group == 0 || o.Group != c.Group).Take(4))
                {
                    bool equal = other.Size == c.Size && c.Sha256 is { Length: 64 } && other.Sha256 == c.Sha256;
                    col.Children.Add(Ui.Note(Ui.Col(Ui.Say((equal ? "같은 내용" : "같은 이름") + " · " + JobReport.SafeText(other.Folder + "/" + other.Name), 13),
                        Ui.Press("나란히 비교", () => compare(other), "Link").Left())).At(t: 6));
                }
            }
            if (compare is not null && c.GroupSize > 1)
                foreach (var o in job.View.Related(c).Take(3))
                {
                    var (other, same) = (o, o.Size == c.Size);
                    col.Children.Add(Ui.Note(Ui.Col(Ui.Say(same ? "⧉ 같은 자리, 같은 크기의 다른 결과가 있습니다." : "⧉ 같은 자리에서 시작하는 다른 결과가 있습니다.", 13), Ui.Press("나란히 보기", () => compare(other), "Link").Left())).At(t: 8));
                }
        }
        catch (ObjectDisposedException)
        {
        }

        if (c.SameContent > 1)
            col.Children.Add(Ui.Say($"내용이 완전히 같은 결과가 {c.SameContent}개 있습니다.", 13, "Sub").At(t: 6));
        return col;
    }

    public static async void CheckOne(Shell shell, RecoveryJob job, Candidate c, Action again)
    {
        using var stop = new CancellationTokenSource();
        var bar = new ProgressBar
        {
            Height = 10,
            Maximum = 1
        }.Named("전체 검사 진행");
        var ask = shell.Ask("전체 검사를 하는 중", Ui.Col(Ui.Say(new ResultRow(null!, 0, c).Name).At(b: 10), bar), ["멈추기"]);
        _ = ask.ContinueWith(_ =>
        {
            try
            {
                stop.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }, TaskScheduler.Default);
        try
        {
            await job.CheckFullyAsync([c.Id], new Progress<(int, int, double P)>(p => bar.Value = p.P), stop.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException)
        {
        }
        finally
        {
            shell.CloseDialog();
        }

        again();
    }
}
