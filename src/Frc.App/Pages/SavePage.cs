using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App.Pages;
/// <summary>S7 저장 위치와 옵션, S8 저장 진행과 완료 요약.</summary>
public sealed class SavePage : Page
{
    public override int Step => 6;
    public override string Heading => "저장";

    readonly ResultPage _back;
    readonly RecoveryJob _job;
    readonly ContentControl _area = new()
    {
        Focusable = false
    };
    bool _folders = true, _names = true, _apart, _once, _saving, _reporting;
    bool? _tidy; // 결과 화면에서 고른 작업 파일 정리 방법. 화면을 다시 그려도 그대로 둔다
    string? _custom;
    string? _folder;
    long[] _requested = [];
    long _bytes;
    (long Count, long Bytes, long Suspect, long Unknown, long Groups) _s;
    bool _large;
    // 고르는 화면을 그릴 때마다 새로 만든다. 한 번 화면에 붙인 것은 다른 자리에 다시 붙일 수 없다.
    TextBlock _where = null!, _why = null!;
    Button _go = null!;
    CancellationTokenSource? _stop;
    public SavePage(Shell shell, ResultPage back) : base(shell)
    {
        _back = back;
        _job = Host.Job!;
        Content = _area;
    }

    public override async void Enter()
    {
        if (_saving || _area.Content is not null)
            return;
        _s = await Task.Run(() => _job.Queries.Selection());
        _large = await Task.Run(() => _job.Queries.CountOf(new Filter { SelectedOnly = true, MinSize = uint.MaxValue }) > 0);
        _bytes = _s.Bytes;
        _apart = _s.Suspect > 0;
        Options();
    }

    void Options()
    {
        _where = Ui.Say("", 15);
        _why = Ui.Say("", 14);
        _go = Ui.Press("저장 시작", Start, "Primary").Id("StartSave");
        var col = Body(Ui.Title($"{Text.Count(_s.Count)}개 파일({Text.Size(_s.Bytes)})을 어디에 저장할까요?").At(b: 18), Ui.Head("저장 위치").At(b: 8), Ui.Card(Ui.Grid("", "* a", Ui.Col(_where, _why.At(t: 6)), Ui.Press("바꾸기", Change, name: "저장 위치 바꾸기").Id("ChangeSave").Middle().Cell(0, 1))).At(b: 18), Ui.Tick("원래 폴더 구조대로 저장", _folders, v => _folders = v).At(b: 6), Ui.Tick("이름 없는 파일은 \"촬영 날짜_카메라_번호\"로 저장", _names, v => _names = v).At(b: 6), Ui.Tick("손상 의심 파일은 별도 폴더(_손상 의심)에 모으기", _apart, v => _apart = v).At(b: 6), Ui.Tick("내용이 같은 파일은 한 번만 저장", _once, v => _once = v).At(b: 14));
        col.Children.Insert(1, Ui.Say($"원본 ▸ {JobReport.SafeText(_job.Plan.SourceName)}   ·   사본은 아래 폴더에만 저장합니다.", 14, "Sub").At(b: 8));
        col.Children.Add(Ui.Press("고른 사진과 문서 다시 보기", () => Shell.Go(_back), "Link").Left());
        if (_s.Suspect > 0)
            col.Children.Add(Ui.Note($"선택한 파일 중 {Text.Count(_s.Suspect)}개는 손상 의심입니다. 저장은 되지만 열리지 않거나 일부가 깨져 있을 수 있습니다.", "Suspect").At(b: 10));
        if (_job.SourceBlocked is { } why)
            col.Children.Add(Ui.Note((_job.Phase == JobPhase.Deep ? "정밀 검색이 도는 동안에는 이름 기록으로 찾은 파일을 원본에서 꺼낼 수 없습니다. 정밀 검색이 끝난 뒤에 저장하면 모두 저장됩니다." : why + " 이미 꺼내 둔 파일만 저장됩니다."), "Suspect").At(b: 10));
        col.Children.Add(Ui.Say("같은 이름이 이미 있으면 덮어쓰지 않고 \"이름 (2)\"로 저장합니다. 원본과 같은 디스크에는 저장할 수 없습니다.", 13, "Sub"));
        _area.Content = Ui.Grid("* a", "*", Ui.Scroll(col), new Border { Padding = new Thickness(32, 12, 32, 16), Child = Ui.Grid("", "a * a", Ui.Press("취소", () => Shell.Go(_back)).Id("CancelSave"), _go.Cell(0, 2)) }.Fill("Panel").Cell(1));
        Place();
    }

    async void Place()
    {
        string sub = SafeNames.Component($"{DateTime.Now:yyyy-MM-dd} {_job.Plan.SourceName}");
        if (sub.Length > 60)
            sub = sub[..60].TrimEnd(' ', '.');
        if (_custom is null)
        {
            string near = Path.Combine(Path.GetPathRoot(_job.Ws.Path)!, Product.ResultRoot, sub);
            var v = _job.Ws.CheckSave(near, _bytes, _large);
            if (v.Ok)
            {
                Set(near);
                return;
            }

            _folder = null;
            _go.IsEnabled = false;
            _where.Text = "저장할 수 있는 디스크를 확인하는 중입니다";
            _why.Text = "";
            var other = (await Task.Run(() => WorkPlaces.List(Host.Devices, _job.Ws.Guard, Product.ResultRoot, _bytes, _large))).FirstOrDefault(p => p.Ok);
            if (_custom is not null)
                return; // 기다리는 사이에 직접 골랐다
            if (other is not null)
            {
                Set(Path.Combine(other.Path, sub));
                return;
            }

            _folder = null;
            _where.Text = "저장할 수 있는 디스크가 없습니다";
            _why.Text = v.Message;
            _why.Ink("Danger");
            _go.IsEnabled = false;
        }
        else
            Set(_custom);
        void Set(string f)
        {
            _folder = f;
            _where.Text = f;
            var v = _job.Ws.CheckSave(f, _bytes, _large);
            _why.Text = v.Ok ? $"✓ {v.Message} 남은 공간 {Text.Size(WriteGuard.FreeSpace(f) ?? 0)}" : v.Message;
            _why.Ink(v.Ok ? "Accent" : "Danger");
            _go.IsEnabled = v.Ok;
            if (ReferenceEquals(Shell.Current, this)) Shell.ShowTarget(f, v.Ok);
        }
    }

    internal void Pick(string folder)
    {
        _custom = folder;
        Place();
    }

    async void Change()
    {
        if (await FolderPick.Ask(Shell, _job.Ws.CheckSave, "저장할 폴더 고르기", Product.ResultRoot, _bytes, _large) is { } p)
        {
            _custom = p;
            Place();
        }
    }

    internal async void Start()
    {
        if (_folder is null || _saving)
            return;
        _saving = true;
        _tidy = null;
        using var stop = _stop = new CancellationTokenSource();
        var bar = new ProgressBar
        {
            Height = 14,
            Maximum = 1
        }.Named("저장 진행");
        var line = Ui.Say("준비하는 중", 15);
        var now = Ui.Say("", 14, "Sub");
        now.TextTrimming = TextTrimming.CharacterEllipsis;
        now.TextWrapping = TextWrapping.NoWrap;
        _area.Content = Ui.Scroll(Body(Ui.Title("저장하는 중").At(b: 16), Ui.Card(Ui.Col(bar.At(b: 10), line.At(b: 4), now)).At(b: 14), Ui.Press("저장 멈추기", async () =>
        {
            if (await Shell.Ask("저장을 멈출까요?", ["지금까지 저장한 파일은 그대로 남습니다."], ["저장 멈추기", "계속 저장"], 1) == 0)
                _stop?.Cancel();
        }).Id("StopSave").Left()));
        SaveResult r;
        try
        {
            var ids = _requested = await Task.Run(() => _job.Queries.SelectedIds());
            r = await _job.SaveAsync(_folder, ids, new SaveOptions(_folders, _names, _apart, _once, Resume: true), new Progress<SaveProgress>(p =>
            {
                bar.Value = p.TotalBytes > 0 ? (double)p.Bytes / p.TotalBytes : (double)p.Done / Math.Max(1, p.Total);
                line.Text = $"{Text.Count(p.Done)} / {Text.Count(p.Total)}개, {Text.Size(p.Bytes)} / {Text.Size(p.TotalBytes)}{(p.Failed > 0 ? $", 저장하지 못함 {Text.Count(p.Failed)}개" : "")}";
                now.Text = JobReport.SafeText(p.Current);
            }), stop.Token);
        }
        catch (Exception) when (!ReferenceEquals(Host.Job, _job))
        {
            return; // 저장을 멈추고 작업을 닫았다
        }
        catch (Exception e) when (Expected(e))
        {
            _saving = false;
            _stop = null;
            Shell.Tell("저장하지 못했습니다", e.Message);
            Options();
            return;
        }

        var (report, problem) = await Report(r);
        _saving = false;
        _stop = null;
        if (!ReferenceEquals(Host.Job, _job))
            return;
        Done(r, report, problem);
        if (!ReferenceEquals(Shell.Current, this))
            Shell.Tell(Titles(r.End), Summary(r, problem), r.Folder);
    }

    /// <summary>다른 화면을 보는 사이에 저장이 끝났을 때 알리는 말.</summary>
    internal static string Summary(SaveResult r, string? problem) => string.Join(' ', new[] { $"{Text.Count(r.Items.Count(i => i.Relative is not null))}개를 저장했습니다.", r.Failed > 0 ? $"저장하지 못한 파일이 {Text.Count(r.Failed)}개 있습니다." : null, r.Message, r.UnmarkedNote, problem is null ? null : "작업 보고서는 만들지 못했습니다." }.OfType<string>());

    static bool Expected(Exception e) => e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException or Native.SqliteException;

    async void VerifyAgain(SaveResult r)
    {
        if (_reporting) return;
        _reporting = true;
        try
        {
            int matched = await Task.Run(() =>
            {
                if (!Directory.Exists(r.Folder)) throw new IOException("저장 폴더를 찾을 수 없습니다.");
                using var root = new SafeRoot(_job.Ws.Guard, r.Folder);
                return r.Items.Count(i => i.Relative is not null && SaveReceipt.Read(_job.Store, root, i.Id) is { } receipt &&
                    receipt.Hash == i.Sha256 && receipt.Relative == i.Relative && receipt.Verify(root, default));
            });
            Shell.Tell("저장한 결과 다시 확인", $"사본 {r.Confirmed + r.Partial}개 중 {matched}개의 위치와 바이트가 저장 기록과 같습니다. 일부만 읽힌 사본도 포함됩니다.");
        }
        catch (Exception e) when (Expected(e) || e is ObjectDisposedException) { Shell.Tell("재확인을 마치지 못했습니다", e.Message); }
        finally { _reporting = false; }
    }

    void Share(SaveResult r)
    {
        try
        {
            using var root = new SafeRoot(_job.Ws.Guard, r.Folder);
            var (file, name) = root.CreateUnique("공유용 요약.txt");
            using (file)
            using (var writer = new StreamWriter(file, System.Text.Encoding.UTF8))
                writer.Write(JobReport.Share(r));
            Shell.Tell("공유용 요약을 저장했습니다", "이름과 경로가 빠진 이 파일만 공유하세요. 개인용 HTML과 CSV에는 원래 경로가 포함됩니다.", name);
        }
        catch (Exception e) when (Expected(e)) { Shell.Tell("요약을 저장하지 못했습니다", e.Message); }
    }

    /// <summary>보고서 오류는 저장 오류와 따로 말한다. 보고서만 실패해도 저장한 파일은 그대로 있다.</summary>
    async Task<(string? Html, string? Problem)> Report(SaveResult r)
    {
        if (!Directory.Exists(r.Folder))
            return (null, "저장한 폴더를 찾을 수 없습니다. 저장 장치가 연결돼 있는지 확인해 주세요.");
        try
        {
            return await Task.Run(() =>
            {
                using var root = new SafeRoot(_job.Ws.Guard, r.Folder);
                return ((string?)JobReport.Write(root, _job.Plan, _job.Store, r, DateTime.Now, Host.Settings.Expert).Html, (string?)null);
            });
        }
        catch (Exception e) when (Expected(e) || !ReferenceEquals(Host.Job, _job))
        {
            return (null, e.Message);
        }
    }

    /// <summary>파일은 다시 저장하지 않고 보고서만 만든다. 사본이 생기지 않는다.</summary>
    async void RetryReport(SaveResult r)
    {
        if (_reporting)
            return;
        _reporting = true;
        var (report, problem) = await Report(r);
        _reporting = false;
        if (ReferenceEquals(Host.Job, _job))
            Done(r, report, problem);
    }

    static string Titles(SaveEnd end) => end switch
    {
        SaveEnd.Completed => "저장을 마쳤습니다",
        SaveEnd.Cancelled => "저장을 멈췄습니다",
        SaveEnd.OutOfSpace => "저장할 공간이 모자라 멈췄습니다",
        SaveEnd.SourceLost => "장치 연결이 끊겨 일부만 저장했습니다",
        _ => "저장 위치가 바뀌어 다시 확인이 필요합니다"
    };

    internal void Done(SaveResult r, string? report, string? problem)
    {
        string title = Titles(r.End);
        var col = Body(Ui.Grid("", "* a", Ui.Title(title), Mascot.View(72).Cell(0, 1)).At(b: 10));
        col.Children.Add(Ui.Say(r.Totals, 16, bold: true).At(b: 8));
        col.Children.Add(Ui.Say("사본 확인은 저장한 파일을 다시 읽어 꺼낸 내용과 대조한 결과입니다. 아래는 파일 내용의 검사 결과입니다.", 14, "Sub").At(b: 8));
        var counts = Ui.Wrap();
        foreach (var s in Enum.GetValues<Shown>())
            counts.Children.Add(Ui.Badge(s, $"{Candidate.Label(s)} {Text.Count(r.Saved(s))}개", 17).At(r: 28));
        if (r.PhotosOnly > 0)
            counts.Children.Add(Ui.Badge(Shown.Unknown, $"사진만 판독 {Text.Count(r.PhotosOnly)}개", 17));
        col.Children.Add(Ui.Card(Ui.Col(counts.At(b: 8), Ui.Say($"저장하지 못함 {Text.Count(r.Failed)}개, 이름을 바꿔 저장 {Text.Count(r.Renamed)}개{(r.Skipped > 0 ? $", 내용이 같아 건너뜀 {Text.Count(r.Skipped)}개" : "")}, 걸린 시간 {Text.Took(r.Took)}", 14, "Sub"), Ui.Say(r.Folder, 13, "Sub").At(t: 4))).At(b: 12));
        if (r.Message is not null)
            col.Children.Add(Ui.Note(r.Message, "Suspect").At(b: 10));
        if (problem is not null)
        {
            int saved = r.Items.Count(i => i.Relative is not null) + r.UnverifiedMoves;
            string what = saved == 0 ? "작업 보고서를 만들지 못했습니다" : r.End == SaveEnd.Completed && r.Failed == 0 ? "파일은 저장했습니다. 작업 보고서만 만들지 못했습니다" : $"파일 {Text.Count(saved)}개는 저장했지만 작업 보고서를 만들지 못했습니다";
            col.Children.Add(Ui.Note($"{what}: {problem}", "Suspect").At(b: 8));
            col.Children.Add(Ui.Press("보고서만 다시 만들기", () => RetryReport(r)).Id("RetryReport").Left().At(b: 14));
        }
        col.Children.Add(Ui.Note("\"검사 통과\"는 검사에서 문제를 찾지 못했다는 뜻이며, 지워지기 전과 완전히 같다는 보장은 아닙니다. 중요한 파일은 직접 열어 확인해 주세요.").At(b: 10));
        if (r.Risky > 0)
            col.Children.Add(Ui.Note($"저장한 파일 중 실행 파일이 {r.Risky}개 있습니다. 출처를 모르는 실행 파일은 열기 전에 백신으로 검사해 주세요.", "Suspect").At(b: 10));
        if (r.UnmarkedNote is { } unmarked)
            col.Children.Add(Ui.Note(unmarked, "Suspect").At(b: 10));
        if (r.Failed > 0)
        {
            var bad = Ui.Col();
            foreach (var i in r.Items.Where(i => i.Problem is not null).Take(50))
                bad.Children.Add(Ui.Say($"{JobReport.SafeText(i.Name)}: {i.Problem}", 13).At(b: 3));
            col.Children.Add(new Expander { Header = Ui.Say("저장하지 못한 파일 보기"), Content = bad }.Named("저장하지 못한 파일 보기").At(b: 10));
        }

        if (r.Confirmed + r.Partial > 0)
            col.Children.Add(Ui.Wrap(
                Ui.Press("저장한 결과 다시 확인", () => VerifyAgain(r)).Id("RecheckCopies"),
                Ui.Press("공유용 요약만 저장", () => Share(r), "Link").Id("ShareCounts")));
        if (r.Remaining + r.Failed + r.Partial > 0 && _requested.Length > 0)
            col.Children.Add(Ui.Press("다른 위치에 아직 못 저장한 것만 저장", async () =>
            {
                var done = r.Items.Where(i => i.Relative is not null && i.Complete || i.SameAs is not null).Select(i => i.Id);
                var retry = _requested.Except(done).ToArray();
                if (retry.Length == 0) return;
                try
                {
                    await Task.Run(() =>
                    {
                        _job.Store.Select(new Filter { SelectedOnly = true }, false, true);
                        _job.Store.Select(retry, true);
                    });
                    if (ReferenceEquals(Shell.Current, this)) Shell.Go(new SavePage(Shell, _back));
                }
                catch (Exception e) when (Expected(e)) { Shell.Tell("다시 선택하지 못했습니다", e.Message); }
            }).Id("RetryMissing").Left());
        // 복구한 파일은 열지 않는다. 폴더와, 복구냥이 직접 만든 보고서만 연다.
        col.Children.Add(Ui.Wrap(Ui.Press("저장한 폴더 열기", () => Open("explorer.exe", r.Folder), "Primary").Id("OpenFolder").At(r: 10), report is null ? null : Ui.Press("작업 보고서 보기", () => Open(report)).Id("OpenReport").At(r: 10), Ui.Press("더 찾기", () => Shell.Go(_back)).Id("More")).At(b: 22));
        bool drop = _tidy ?? (_job.SuggestDelete && _job.Phase == JobPhase.Idle);
        long size = 0;
        try
        {
            size = JobShelf.Sizes(_job.Ws.Path).Sum(x => x.Bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        col.Children.Add(Ui.Head("작업 파일 정리").At(b: 8));
        var tidy = Ui.Wrap(Ui.Choice(Ui.Say($"임시 파일 삭제 ({Text.Size(size)} 확보)"), "tidy", drop, _ => _tidy = drop = true, "임시 파일 삭제").At(r: 10, b: 8), Ui.Choice(Ui.Say("나중에 다시 열 수 있게 보관"), "tidy", !drop, _ => _tidy = drop = false, "나중에 다시 열 수 있게 보관").At(b: 8));
        col.Children.Add(tidy);
        col.Children.Add(Ui.Press("마침", async () =>
        {
            string folder = _job.Ws.Path;
            if (drop)
            {
                if (!await ShelfPage.ConfirmDelete(Shell, folder))
                    return;
                if (!await Shell.CloseJob())
                    return;
                await ShelfPage.Remove(Shell, folder);
            }

            await Shell.Home();
        }, "Primary").Id("Finish").Left().At(t: 4, b: 16));
        col.Children.Add(Ui.Say("다음을 위해: 중요한 파일은 두 군데 이상에 보관해 두세요.", 14, "Sub"));
        _area.Content = Ui.Scroll(col);
        Ui.Announce(this, title);
    }

    static void Open(string file, string? arg = null)
    {
        try
        {
            var i = arg is null ? new System.Diagnostics.ProcessStartInfo(file)
            {
                UseShellExecute = true
            }

            : new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), file))
            {
                UseShellExecute = false,
                ArgumentList =
                {
                    arg
                }
            };
            System.Diagnostics.Process.Start(i)?.Dispose();
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
