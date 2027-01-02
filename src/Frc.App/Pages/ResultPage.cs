using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App.Pages;
/// <summary>왼쪽 나무의 한 칸. 고르면 거르는 조건이 하나 더 붙는다.</summary>
public sealed class Node(string label, long count, Func<Filter, Filter> narrow)
{
    public string Label => count > 0 ? $"{label} ({Text.Count(count)})" : label;
    public string Spoken => count > 0 ? $"{label}, {Text.Count(count)}개" : label;
    public Func<Filter, Filter> Narrow => narrow;
    public List<Node> Children { get; } = [];
    public bool IsExpanded { get; set; }
}

/// <summary>S6. 결과 확인. 왼쪽은 보는 기준, 가운데는 목록, 오른쪽은 미리보기다. 큰 질의는 모두 화면 밖에서 돌린다.</summary>
public sealed class ResultPage : Page
{
    enum View
    {
        Folder,
        Kind,
        Taken
    }

    public override int Step => 5;
    public override string Heading => "찾은 파일을 확인해 주세요";

    readonly RecoveryJob _job;
    readonly CancellationTokenSource _life = new();
    internal ResultList Rows { get; }

    readonly TextBox _search;
    readonly TreeView _tree;
    internal ListView Table { get; }
    internal ListBox TilesBox { get; }

    readonly Border _notes;
    readonly WrapPanel _chips = Ui.Wrap();
    readonly StackPanel _status = Ui.Row(), _side = new();
    readonly TextBlock _sum = Ui.Say("", 15, bold: true), _sub = Ui.Say("", 13, "Sub"), _busy = Ui.Say("불러오는 중", 13, "Sub");
    readonly Button _go, _check, _fresh;
    readonly CheckBox _suspects;
    readonly StackPanel _empty = new();
    readonly DispatcherTimer _tick, _typed;
    readonly ComboBox _kind, _size, _date, _shape, _duration;
    readonly DatePicker _from = new() { Width = 144 }, _until = new() { Width = 144 };
    readonly CheckBox _deleted, _carved, _groups;
    readonly ToggleButton _asTiles, _asTable;
    View _view;
    Shown? _shown;
    bool _photoOnly;
    Node? _node;
    Sort _sort = Sort.Found;
    bool _desc, _tiles, _made;
    int _seq, _tally;
    long _version = -1, _anchor = -1;
    Filter? _bulk;
    Candidate? _now;
    CancellationTokenSource? _look, _full;
    Task _writes = Task.CompletedTask;
    JobPhase _phase;
    public ResultPage(Shell shell) : base(shell)
    {
        _job = Host.Job!;
        Rows = new ResultList(_job, _life.Token)
        {
            Toggled = Tally,
            Write = Write
        };
        var plan = _job.Plan;
        bool media = plan.Kinds.All(k => k is FileKind.Photo or FileKind.Video);
        _view = plan.Situation is Situation.Formatted ? media ? View.Taken : View.Kind : View.Folder;
        _tiles = media;
        ComboBox Combo(string name, params string[] items)
        {
            var c = new ComboBox
            {
                ItemsSource = items,
                SelectedIndex = 0,
                MinWidth = 104,
                FontSize = 14,
                Margin = new Thickness(0, 0, 8, 6)
            }.Named(name);
            c.SelectionChanged += (_, _) =>
            {
                if (_made)
                    Reload();
            };
            return c;
        }

        _kind = Combo("종류", ["종류: 전체", .. Enum.GetValues<FileKind>().Select(Kinds.Label)]);
        _size = Combo("크기", "크기: 전체", "1MB 미만", "1MB~10MB", "10MB~100MB", "100MB~1GB", "1GB 이상");
        _date = Combo("날짜", "날짜: 전체", "최근 7일", "최근 30일", "최근 1년", "1년보다 전", "날짜 모름");
        _shape = Combo("사진 방향", "방향 전체", "세로", "가로");
        _duration = Combo("재생 시간", "길이 전체", "2분 초과", "10분 초과", "1시간 초과");
        _from.Named("시작 날짜").Id("FromDay");
        _until.Named("마지막 날짜").Id("UntilDay");
        foreach (var picker in new[] { _from, _until })
            picker.SelectedDateChanged += (_, _) => { if (_made) Reload(); };
        CheckBox Tick(string t, bool on) => Ui.Tick(t, on, _ =>
        {
            if (_made)
                Reload();
        }).At(0, 0, 12, 6);
        _deleted = Tick("지워진 파일만", plan.Situation != Situation.WontOpen);
        _carved = Tick("내용으로 찾은 파일도 보기", true);
        _groups = Tick("관련 후보만", false);
        _search = new TextBox
        {
            Width = 220,
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 14
        }.Named("이름 검색", "Ctrl+F로 바로 올 수 있습니다").Id("Search");
        _typed = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) =>
        {
            _typed!.Stop();
            Reload();
        }, Dispatcher)
        {
            IsEnabled = false
        };
        _search.TextChanged += (_, _) =>
        {
            _typed.Stop();
            _typed.Start();
        };
        _asTiles = Ui.Chip("▦ 격자", _tiles, _ => Swap(true), "격자로 보기").Id("AsTiles");
        _asTable = Ui.Chip("☰ 목록", !_tiles, _ => Swap(false), "목록으로 보기").Id("AsTable");
        _tree = new TreeView
        {
            BorderThickness = new Thickness(0)
        }.Named("보는 기준").Id("Tree");
        _tree.SetResourceReference(ItemsControl.ItemTemplateProperty, "NodeRow");
        _tree.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "NodeItem");
        VirtualizingPanel.SetIsVirtualizing(_tree, true);
        VirtualizingPanel.SetVirtualizationMode(_tree, VirtualizationMode.Recycling);
        _tree.SelectedItemChanged += (_, e) =>
        {
            if (!_made || e.NewValue is not Node n || ReferenceEquals(n, _node))
                return;
            _node = n;
            Reload(false);
        };
        RadioButton Basis(string t, View v)
        {
            var r = new RadioButton
            {
                Content = Ui.Say(t),
                GroupName = "basis",
                IsChecked = _view == v,
                Margin = new Thickness(0, 0, 0, 4)
            }.Named(t);
            r.Checked += (_, _) =>
            {
                if (!_made)
                    return;
                _view = v;
                _node = null;
                Reload();
            };
            return r;
        }

        var left = Ui.Grid("a *", "*", Ui.Col(Ui.Head("보기").At(b: 6), Basis("원래 폴더", View.Folder), Basis("파일 종류", View.Kind), Basis("촬영 날짜", View.Taken)).At(b: 8), _tree.Cell(1)).At(16, 12, 8, 8);
        Table = new ListView
        {
            SelectionMode = SelectionMode.Single,
            BorderThickness = new Thickness(0)
        }.Named("찾은 파일 목록").Id("Table");
        Table.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "Rows");
        Virtual(Table);
        Table.View = Columns();
        TilesBox = new ListBox
        {
            SelectionMode = SelectionMode.Single,
            BorderThickness = new Thickness(0)
        }.Named("찾은 파일 격자").Id("Tiles");
        TilesBox.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "Tiles");
        TilesBox.SetResourceReference(ItemsControl.ItemTemplateProperty, "TileCell");
        TilesBox.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(TilePanel)));
        Virtual(TilesBox);
        foreach (var l in new Selector[]
        {
            Table,
            TilesBox
        }

        )
        {
            l.Fill("Bg");
            l.SelectionChanged += (_, _) =>
            {
                if (l.SelectedItem is ResultRow r && r.C.Id != _now?.Id)
                    Look(r.C);
            };
            l.PreviewKeyDown += ListKey;
            l.MouseDoubleClick += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject o && Inside<CheckBox>(o) is null && (Inside<ListViewItem>(o) ?? (object?)Inside<ListBoxItem>(o)) is not null)
                    Big();
            };
        }

        Table.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(HeaderClick));
        _fresh = Ui.Press("", () => Reload(), "Link").Id("Fresh");
        var memory = new Expander
        {
            Header = Ui.Say("날짜 범위 · 방향 · 길이", 14, "Accent", true),
            Content = Ui.Col(Ui.Wrap(_from, Ui.Say(" ~ ").Middle(), _until, _shape, _duration),
                Ui.Say("날짜를 고르면 촬영일, 없으면 수정일을 씁니다. 날짜를 모르는 파일도 남겨 둡니다.", 13, "Sub"))
        }.Id("MemoryFilters");
        var filters = Ui.Wrap(_kind, _size, _date, _deleted, _carved, _groups, memory);
        var bar = Ui.Grid("", "* a", filters, Ui.Row(_asTiles, _asTable).Cell(0, 1));
        ((FrameworkElement)bar.Children[1]).VerticalAlignment = VerticalAlignment.Top;
        var mid = Ui.Grid("a a *", "*", bar, Ui.Row(_busy, _fresh).Cell(1), Ui.Grid("*", "*", Table, TilesBox, _empty).Cell(2)).At(8, 12, 8, 8);
        var split1 = Splitter();
        var split2 = Splitter();
        var main = Ui.Grid("*", "230 5 * 5 320", left, split1.Cell(0, 1), mid.Cell(0, 2), split2.Cell(0, 3), new Border { Child = Ui.Scroll(_side.At(16, 14, 16, 14)) }.Fill("Panel").Cell(0, 4));
        main.ColumnDefinitions[0].MinWidth = 150;
        main.ColumnDefinitions[2].MinWidth = 380;
        main.ColumnDefinitions[4].MinWidth = 240;
        _notes = new Border();
        var top = new Border
        {
            Padding = new Thickness(16, 10, 16, 8),
            Child = Ui.Col(Ui.Grid("", "* a a", _chips, _status.Middle().At(r: 14).Cell(0, 1), Ui.Row(Ui.Say("이름 검색", 13, "Sub").Middle().At(r: 6), _search).Cell(0, 2)), _notes)
        };
        _suspects = Ui.Tick("손상 의심 파일도 포함", false, IncludeSuspects).Id("Suspects");
        _check = Ui.Press("선택한 파일 전체 검사", CheckSelected).Id("CheckSelected");
        _go = Ui.Press("복구하기", Save, "Primary").Id("Recover");
        var all = Ui.Press("전체 선택", SelectAll, name: "지금 거른 파일 전체 선택").Id("SelectAll");
        var none = Ui.Press("선택 해제", () =>
        {
            _bulk = null;
            Bulk(s => s.Select(new Filter { SelectedOnly = true }, false, true));
        }).Id("SelectNone");
        var foot = new Border
        {
            Padding = new Thickness(16, 10, 16, 12),
            Child = Ui.Grid("", "a a * a a a", all.At(r: 8), none.At(r: 16).Cell(0, 1), Ui.Col(_sum, _sub).Middle().Cell(0, 2), _suspects.Middle().At(r: 14).Cell(0, 3), _check.At(r: 10).Cell(0, 4), _go.Cell(0, 5))
        }.Fill("Panel");
        Content = Ui.Grid("a * a", "*", top, main.Cell(1), foot.Cell(2));
        _tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Beat(), Dispatcher)
        {
            IsEnabled = false
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _search.Focus();
                _search.SelectAll();
                e.Handled = true;
            }
        };
        Swap(_tiles);
        _made = true;
        Details(null);
        Reload();
    }

    static GridSplitter Splitter() => new GridSplitter
    {
        Width = 5,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        Focusable = true
    }.Fill("Line").Named("너비 조절");
    static void Virtual(ItemsControl c)
    {
        VirtualizingPanel.SetIsVirtualizing(c, true);
        VirtualizingPanel.SetVirtualizationMode(c, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(c, true);
    }

    static T? Inside<T>(DependencyObject? o)
        where T : DependencyObject
    {
        while (o is not null and not T)
            o = o is Visual ? VisualTreeHelper.GetParent(o) : LogicalTreeHelper.GetParent(o);
        return o as T;
    }

    GridView Columns()
    {
        var g = new GridView();
        void Col(string head, double w, string template, Sort? sort)
        {
            var h = new GridViewColumnHeader
            {
                Content = head,
                Tag = sort,
                HorizontalContentAlignment = HorizontalAlignment.Left
            }.Named(sort is null ? head : head + " 순으로 정렬");
            var c = new GridViewColumn
            {
                Header = h,
                Width = w,
                CellTemplate = (DataTemplate)Application.Current.FindResource(template)
            };
            g.Columns.Add(c);
        }

        Col("선택", 62, "CellTick", null);
        Col("이름", 260, "CellName", Sort.Name);
        Col("상태", 112, "CellState", Sort.Shown);
        Col("크기", 82, "CellSize", Sort.Size);
        Col("수정 날짜", 136, "CellWhen", Sort.Modified);
        Col("원래 위치", 220, "CellFolder", Sort.Folder);
        if (Host.Settings.Expert)
        {
            Col("찾은 방법", 90, "CellFound", null);
            Col("디스크 위치(16진)", 130, "CellStart", null);
        }

        Col("표시", 150, "CellExtra", null);
        return g;
    }

    void HeaderClick(object s, RoutedEventArgs e)
    {
        if (e.OriginalSource is GridViewColumnHeader { Tag: Sort by } h)
        {
            _desc = _sort == by && !_desc;
            _sort = by;
            foreach (var c in ((GridView)Table.View).Columns)
                if (c.Header is GridViewColumnHeader x)
                {
                    string t = ((string)x.Content).TrimEnd(' ', '▲', '▼');
                    x.Content = ReferenceEquals(x, h) ? t + (_desc ? " ▼" : " ▲") : t;
                }

            Reload(false);
        }
    }

    bool _swapping;
    void Swap(bool tiles)
    {
        if (_swapping)
            return;
        _swapping = true;
        try
        {
            Turn(tiles);
        }
        finally
        {
            _swapping = false;
        }
    }

    void Turn(bool tiles)
    {
        _tiles = tiles;
        _asTiles.IsChecked = tiles;
        _asTable.IsChecked = !tiles;
        Table.ItemsSource = tiles ? null : Rows;
        TilesBox.ItemsSource = tiles ? Rows : null;
        Table.Shown(!tiles);
        TilesBox.Shown(tiles);
    }

    // ── 거르기와 다시 읽기 ──
    Filter Base()
    {
        const long M = 1 << 20;
        var now = DateTime.Now;
        (long?, long?) s = _size.SelectedIndex switch
        {
            1 => (null, M),
            2 => (M, 10 * M),
            3 => (10 * M, 100 * M),
            4 => (100 * M, 1024 * M),
            5 => (1024 * M, null),
            _ => (null, null)
        };
        (DateTime?, DateTime?) d = _date.SelectedIndex switch
        {
            1 => (now.AddDays(-7), null),
            2 => (now.AddDays(-30), null),
            3 => (now.AddYears(-1), null),
            4 => (null, now.AddYears(-1)),
            _ => (null, null)
        };
        return new Filter
        {
            Shown = _shown,
            PhotoOnly = _shown == Shown.Passed ? _photoOnly : null,
            Kind = _kind.SelectedIndex > 0 ? (FileKind)(_kind.SelectedIndex - 1) : null,
            Text = _search.Text,
            DeletedOnly = _deleted.IsChecked == true,
            HideCarved = _carved.IsChecked != true,
            GroupsOnly = _groups.IsChecked == true,
            MinSize = s.Item1,
            MaxSize = s.Item2,
            From = _from.SelectedDate ?? (_until.SelectedDate is null ? d.Item1 : null),
            To = _until.SelectedDate is { } last ? (last.Date == DateTime.MaxValue.Date ? null : last.AddDays(1)) : _from.SelectedDate is null ? d.Item2 : null,
            KeepUndated = true,
            Portrait = _shape.SelectedIndex switch { 1 => true, 2 => false, _ => null },
            MinSeconds = _duration.SelectedIndex switch { 1 => 120, 2 => 600, 3 => 3600, _ => 0 },
            NoDate = _date.SelectedIndex == 5 && _from.SelectedDate is null && _until.SelectedDate is null
        };
    }

    Filter Full()
    {
        var f = Base();
        return _node is null ? f : _node.Narrow(f);
    }

    internal async void Reload(bool tree = true)
    {
        int n = ++_seq;
        var f = Full();
        var b = Base();
        var view = _view;
        var sort = _sort;
        bool desc = _desc;
        _busy.Text = "불러오는 중";
        _version = _job.Version;
        long? keep = _now?.Id;
        await _writes;
        try
        {
            var r = await Task.Run(() =>
            {
                var q = _job.Queries;
                return (Ids: q.Ids(f, sort, desc), Counts: q.DisplayCounts(b.DeletedOnly), Tree: tree ? Plant(q, b, view) : null, Guess: q.Get("guessed_names") == "1", Zero: q.AllZero(), Total: q.Count(), Gaps: _job.Phase == JobPhase.Deep ? null : RecoveryJob.Unseen(q));
            });
            if (n != _seq)
                return;
            Rows.Replace(r.Ids);
            _busy.Text = $"{Text.Count(r.Ids.Length)}개";
            if (r.Tree is not null)
            {
                _node = null;
                _tree.ItemsSource = r.Tree;
            }

            Chips(r.Counts);
            Notes(r.Guess, r.Zero, r.Counts, r.Gaps);
            Empty(r.Ids.Length, r.Total);
            _fresh.Shown(false);
            if (keep is { } k && Array.IndexOf(r.Ids, k) is >= 0 and var at)
            {
                Selector l = _tiles ? TilesBox : Table;
                l.SelectedIndex = at;
                Reveal(at);
            }

            Tally();
        }
        catch (Exception e) when (e is ObjectDisposedException or Native.SqliteException)
        {
        }
    }

    static List<Node> Plant(JobStore q, Filter f, View v)
    {
        var top = new List<Node>();
        if (v == View.Kind)
        {
            foreach (var g in q.ExtCounts(f).GroupBy(x => x.Kind))
            {
                var kind = g.Key;
                var n = new Node(Kinds.Label(kind), g.Sum(x => x.Count), b => b with { Kind = kind });
                foreach (var (ext, _, c) in g)
                    n.Children.Add(new Node(ext.Length == 0 ? "확장자 없음" : ext.TrimStart('.').ToUpperInvariant(), c, b => b with { Kind = kind, Ext = ext }));
                top.Add(n);
            }
        }
        else if (v == View.Taken)
        {
            foreach (var g in q.TakenCounts(f).GroupBy(x => x.Day))
            {
                string day = g.Key;
                var n = new Node(day.Length == 0 ? "촬영 날짜 모름" : day, g.Sum(x => x.Count), b => b with { TakenDay = day });
                if (g.Count() > 1 || g.First().Camera.Length > 0)
                    foreach (var (_, cam, c) in g)
                        n.Children.Add(new Node(cam.Length == 0 ? "카메라 모름" : JobReport.SafeText(cam), c, b => b with { TakenDay = day, Camera = cam }));
                if (day.Length == 0)
                    top.Add(n);
                else
                    top.Insert(top.Count, n);
            }

            top = [.. top.Where(n => !n.Label.StartsWith("촬영", StringComparison.Ordinal)), .. top.Where(n => n.Label.StartsWith("촬영", StringComparison.Ordinal))];
        }
        else
        {
            var made = new Dictionary<string, Node>();
            var counts = q.FolderCounts(f).ToDictionary(x => x.Folder, x => x.Count);
            Node Make(string path)
            {
                if (made.TryGetValue(path, out var had))
                    return had;
                int cut = path.LastIndexOf('/');
                var n = new Node(JobReport.SafeText(cut < 0 ? path : path[(cut + 1)..]), counts.GetValueOrDefault(path), b => b with { Folder = path });
                made[path] = n;
                if (cut <= 0)
                    top.Add(n);
                else
                    Make(path[..cut]).Children.Add(n);
                return n;
            }

            foreach (string p in counts.Keys)
                if (p.Length > 0)
                    Make(p);
            if (counts.GetValueOrDefault("") is > 0 and var root)
                top.Insert(0, new Node("맨 위 폴더", root, b => b with { RootOnly = true }));
            if (q.NamelessCount(f) is > 0 and var none)
            {
                var n = new Node("이름 없는 파일", none, b => b with { NamelessOnly = true })
                {
                    IsExpanded = true
                };
                foreach (var (k, c) in q.KindCounts(f with { NamelessOnly = true }).OrderBy(x => x.Key))
                    n.Children.Add(new Node(Kinds.Label(k), c, b => b with { NamelessOnly = true, Kind = k }));
                top.Add(n);
            }
        }

        top.Insert(0, new Node("전체", 0, b => b));
        return top;
    }

    void Chips((long P, long S, long U, long Photos) c)
    {
        _chips.Children.Clear();
        void One(Shown s, long n, bool photoOnly = false)
        {
            var ink = photoOnly ? Shown.Unknown : s;
            string label = photoOnly ? "사진만 판독" : Candidate.Label(s);
            var chip = Ui.Chip(Ui.Row(Ui.Mark(ink).At(r: 6), Ui.Say($"{label} {Text.Count(n)}", 14, Ui.Color(ink), true)), _shown == s && _photoOnly == photoOnly, on =>
            {
                _shown = on ? s : null;
                _photoOnly = on && photoOnly;
                Reload();
            }, $"{label} {Text.Count(n)}개. 누르면 이 상태만 봅니다").Id(photoOnly ? "ChipPhotoOnly" : "Chip" + s);
            _chips.Children.Add(chip);
        }

        One(Shown.Passed, c.P);
        if (c.Photos > 0 || _photoOnly) One(Shown.Passed, c.Photos, true);
        One(Shown.Suspect, c.S);
        One(Shown.Unknown, c.U);
    }

    void Notes(bool guess, long zero, (long P, long S, long U, long Photos) c, string? gaps)
    {
        var col = new StackPanel();
        long all = c.P + c.S + c.U + c.Photos;
        if (_job.Plan.Practice)
        {
            var row = Ui.Wrap(Ui.Say("연습 중입니다. 미리보기와 상태를 살펴본 다음 정답과 견주어 보세요.").Middle(), Ui.Press("정답 보기", Answers, "Link").Id("Answers"));
            col.Children.Add(Ui.Note(row).At(t: 8));
        }

        if (zero > 0 && zero * 10 >= all * 3)
            col.Children.Add(Ui.Note($"찾은 파일 중 {Text.Count(zero)}개는 이름만 있고 내용이 모두 0입니다. " + (_job.Plan.Ssd ? "SSD가 지운 자리를 이미 정리했을 가능성이 있습니다. 그렇다면 정밀 검색으로도 찾기 어렵습니다." : "그 자리가 이미 비워졌을 가능성이 있습니다."), "Suspect").At(t: 8));
        if (gaps is { Length: > 0 })
            col.Children.Add(Ui.Note("정밀 검색이 다 보지 못했습니다. " + gaps, "Suspect").At(t: 8));
        if (guess)
            col.Children.Add(Ui.Say("이 장치에서는 파일 이름과 내용의 연결이 추정입니다. 중요한 파일은 열어서 확인해 주세요.", 13, "Sub").At(t: 6));
        _notes.Child = col;
    }

    void Empty(int shown, long total)
    {
        _empty.Children.Clear();
        _empty.Shown(shown == 0);
        if (shown > 0)
            return;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.MaxWidth = 460;
        bool deep = _job.DeepTried;
        _empty.Children.Add(Mascot.View(88).At(b: 10));
        if (total > 0 && (_node is not null || _shown is not null || _search.Text.Length > 0 || _kind.SelectedIndex + _size.SelectedIndex + _date.SelectedIndex + _shape.SelectedIndex + _duration.SelectedIndex > 0 || _from.SelectedDate is not null || _until.SelectedDate is not null || _groups.IsChecked == true))
        {
            _empty.Children.Add(Ui.Say("이 조건에 맞는 파일이 없습니다. 거르는 조건을 바꿔 보세요."));
            return;
        }

        if (_job.Phase == JobPhase.Deep)
            _empty.Children.Add(Ui.Say("정밀 검색이 돌고 있습니다. 찾는 대로 여기에 나타납니다."));
        else if (RecoveryJob.Unseen(_job.View) is not null || !_job.QuickDone && !deep)
            _empty.Children.Add(Ui.Say("확인하지 못한 범위가 남았습니다. 아직 파일이 없다고 판단할 수 없습니다. 진행 화면에서 멈춘 단계를 확인하세요."));
        else if (!deep)
        {
            _empty.Children.Add(Ui.Say("빠른 검색에서는 찾지 못했습니다. 정밀 검색은 시간이 더 걸리지만 파일 내용을 직접 훑어 찾습니다.").At(b: 12));
            if (_job.HasSource)
                _empty.Children.Add(Ui.Press("정밀 검색 시작", StartDeep, "Primary").Id("EmptyDeep"));
        }
        else
            _empty.Children.Add(Ui.Say("정밀 검색으로도 찾지 못했습니다. 지운 자리에 새 파일이 이미 쓰였거나, SSD가 스스로 정리했거나, 다른 장치에 있던 파일일 수 있습니다. 찾을 종류를 줄였다면 전체로 바꿔 다시 찾아볼 수 있습니다."));
    }

    // ── 1초마다: 바뀐 것만 조용히 고친다 ──
    public override void Enter()
    {
        _tick.Start();
        Beat();
    }

    public override void Leave()
    {
        _tick.Stop();
        _look?.Cancel();
    }

    void Beat()
    {
        if (!ReferenceEquals(Host.Job, _job))
        {
            _tick.Stop();
            return;
        }

        var p = _job.Phase;
        _status.Children.Clear();
        if (p == JobPhase.Deep)
        {
            double f = _job.DeepProgress?.Fraction ?? 0;
            _status.Children.Add(Ui.Say($"정밀 검색 {f * 100:0}%", 14, "Sub").Middle().At(r: 8));
            _status.Children.Add(new ProgressBar { Width = 90, Height = 8, Maximum = 1, Value = f }.Named("정밀 검색 진행").Middle());
            _status.Children.Add(Ui.Press("진행 보기", () => Shell.Go(new SearchPage(Shell)), "Link"));
        }
        else
        {
            if (_job.CheckingLeft > 0)
                _status.Children.Add(Ui.Say($"사진과 문서를 검사하는 중, 남은 {Text.Count(_job.CheckingLeft)}개", 13, "Sub").Middle());
            if (_job.HasSource)
                _status.Children.Add(Ui.Press(!_job.DeepTried ? "정밀 검색으로 더 찾기" : "정밀 검색 다시 하기", StartDeep, "Link").Id("MoreDeep"));
            else if (_job.SourceLost)
            {
                _status.Children.Add(Ui.Say("장치 연결이 끊겨 이미 꺼내 둔 파일만 볼 수 있습니다", 13, "Suspect").Middle());
                _status.Children.Add(Ui.Press("다시 연결", Reconnect, "Link").Id("Reconnect"));
            }
            else
                _status.Children.Add(Ui.Say("원본이 연결돼 있지 않아 이미 꺼내 둔 파일만 볼 수 있습니다", 13, "Suspect").Middle());
        }

        if (_phase != p)
        {
            bool ended = _phase == JobPhase.Deep && p == JobPhase.Idle;
            _phase = p;
            if (ended && Rows.Count > 0)
            {
                _fresh.Content = "검색 결과 반영하기";
                _fresh.Shown(true);
                Quiet();
                return;
            }
            if (ended)
            {
                Reload();
                return;
            }
        }

        if (_version == _job.Version)
            return;
        _version = _job.Version;
        Quiet();
    }

    async void Reconnect()
    {
        try
        {
            await Task.Run(_job.Reconnect);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Shell.Tell("아직 연결하지 못했습니다", e.Message, "장치를 다시 꽂고 탐색기에 나타난 다음 눌러 주세요.");
            return;
        }

        Beat();
    }

    async void Quiet()
    {
        try
        {
            var f = Full();
            int n = _seq;
            long? looking = _now?.Id;
            await Refill();
            var r = await Task.Run(() => (Counts: _job.Queries.DisplayCounts(f.DeletedOnly), Now: _job.Queries.CountOf(f), Fresh: looking is { } id ? _job.Queries.Find(id) : null));
            if (n != _seq)
                return;
            Chips(r.Counts);
            long more = r.Now - Rows.Count;
            if (more > 0)
            {
                if (Rows.Count == 0)
                    Reload();
                else
                {
                    _fresh.Content = $"새로 찾은 파일 {Text.Count(more)}개를 목록에 넣기";
                    AutomationProperties.SetName(_fresh, (string)_fresh.Content);
                    _fresh.Shown(true);
                }
            }

            if (_now is { } c && r.Fresh is { } fresh && fresh.Id == c.Id && (fresh.State != c.State || fresh.Saved != c.Saved || fresh.GroupSize != c.GroupSize))
                Details(_now = fresh);
            Tally();
        }
        catch (Exception e) when (e is ObjectDisposedException or Native.SqliteException)
        {
        }
    }

    async void StartDeep()
    {
        if (await Shell.AskDeep())
        {
            Shell.RunDeep();
            Beat();
        }
    }

    // ── 고르기 ──
    /// <summary>고른 것을 적는 일은 차례대로, 화면 밖에서 한다.</summary>
    void Write(Action<JobStore> a) => _writes = _writes.ContinueWith(_ =>
    {
        try
        {
            a(_job.Store);
        }
        catch (Exception e) when (e is ObjectDisposedException or Native.SqliteException)
        {
        }
    }, TaskScheduler.Default);
    readonly SemaphoreSlim _refill = new(1);
    /// <summary>
    /// 보이는 줄을 목록 파일의 값으로 맞춘다. 고른 것이 모두 적힌 다음에 읽고, 읽는 사이에 또 골랐으면 다시 읽는다. 그래야 옛 선택이 되살아나 보이지 않는다.
    /// 한 번에 하나씩 돌아서, 먼저 읽은 옛 값이 나중에 화면에 놓이는 일도 없다.
    /// </summary>
    internal async Task Refill()
    {
        await _refill.WaitAsync();
        try
        {
            while (true)
            {
                var w = _writes;
                await w;
                if (w == _writes && await Rows.Freshen(() => w == _writes))
                    return;
            }
        }
        finally
        {
            _refill.Release();
        }
    }

    async void Bulk(Action<JobStore> a)
    {
        Write(a);
        _sum.Text = "고르는 중";
        await _writes;
        try
        {
            await Refill();
        }
        catch (Exception e) when (e is ObjectDisposedException or Native.SqliteException)
        {
            return; // 그사이 작업이 닫혔다
        }

        Tally();
    }

    void SelectAll()
    {
        var f = _bulk = Full();
        bool s = _suspects.IsChecked == true;
        Bulk(x => x.Select(f, true, s));
    }

    void IncludeSuspects(bool on)
    {
        if (on)
        {
            if (_bulk is { } f)
                Bulk(s => s.Select(f with { Shown = Shown.Suspect }, true, true));
        }
        else
            Bulk(s => s.Select(new Filter { SelectedOnly = true, Shown = Shown.Suspect }, false, true));
    }

    async void Tally()
    {
        int n = ++_tally;
        await _writes;
        try
        {
            var s = await Task.Run(() => _job.Queries.Selection());
            if (n != _tally)
                return;
            _sum.Text = s.Count == 0 ? "고른 파일이 없습니다" : $"{Text.Count(s.Count)}개 선택, {Text.Size(s.Bytes)}";
            _sub.Text = s.Count == 0 ? "목록에서 Space로 고르고 Enter로 크게 봅니다." : string.Join(" ", new[] { s.Suspect > 0 ? $"손상 의심 {Text.Count(s.Suspect)}개 포함." : "", s.Groups > 0 ? $"관련 후보 묶음 {Text.Count(s.Groups)}개 포함(용량이 겹칠 수 있음)." : "", s.Unknown > 0 && _full is null ? "확인 못 한 파일은 저장 전에 전체 검사를 할 수 있습니다." : "" }.Where(x => x.Length > 0));
            _go.IsEnabled = s.Count > 0;
            if (_full is null)
                _check.Shown(s.Unknown > 0);
        }
        catch (Exception e) when (e is ObjectDisposedException or Native.SqliteException)
        {
        }
    }

    void Save() => Shell.Go(new SavePage(Shell, this));
    async void CheckSelected()
    {
        if (_full is not null)
        {
            _full.Cancel();
            return;
        }

        if (_job.SourceBlocked is { } why && _job.Phase != JobPhase.Idle)
        {
            Shell.Tell("지금은 전체 검사를 할 수 없습니다", why);
            return;
        }

        _full = new CancellationTokenSource();
        _check.Content = "전체 검사 멈추기";
        try
        {
            var ids = await Task.Run(() => _job.Queries.Ids(new Filter { SelectedOnly = true, Shown = Shown.Unknown }));
            int done = await _job.CheckFullyAsync(ids, new Progress<(int D, int T, double P)>(p =>
            {
                if (_full is not null)
                    _sub.Text = $"전체 검사 중 {Text.Count(Math.Min(p.D + 1, p.T))} / {Text.Count(p.T)}{(p.P > 0 ? $" ({p.P * 100:0}%)" : "")}";
            }), _full.Token);
            Ui.Announce(this, "전체 검사를 마쳤습니다");
            if (done == 0)
                Shell.Tell("전체 검사를 할 파일이 없습니다", "고른 파일 가운데 \"확인 못 함\"은 복구냥이 속까지 검사할 수 없는 형식입니다.", "저장한 뒤 직접 열어 확인해 주세요.");
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException)
        {
        }
        finally
        {
            _full = null;
            _check.Content = "선택한 파일 전체 검사";
            try
            {
                await Refill();
            }
            catch (Exception e) when (e is ObjectDisposedException or Native.SqliteException)
            {
            }

            Tally();
            if (_now is { } c)
                Refresh(c.Id);
        }
    }

    // ── 키보드 ──
    void ListKey(object sender, KeyEventArgs e)
    {
        var l = (Selector)sender;
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SelectAll();
            e.Handled = true;
            return;
        }

        int i = l.SelectedIndex;
        if (e.OriginalSource is GridViewColumnHeader)
            return;
        if (e.Key == Key.Space && i >= 0)
        {
            var r = Rows[i];
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0 && _anchor >= 0)
            {
                int a = (int)Math.Min(_anchor, i), z = (int)Math.Max(_anchor, i);
                var ids = Rows.Ids[a..Math.Min(z + 1, Rows.Count)];
                Bulk(s => s.Select(ids, true));
            }
            else
            {
                r.Selected = !r.Selected;
                Ui.Announce(l, r.Selected ? "선택함" : "선택 해제");
            }

            _anchor = i;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && i >= 0)
        {
            Big();
            e.Handled = true;
        }
        else if (l == TilesBox && Rows.Count > 0 && Panel() is { } p)
        {
            int j = e.Key switch
            {
                Key.Left => i - 1,
                Key.Right => i + 1,
                Key.Up => i - p.Columns,
                Key.Down => i + p.Columns,
                Key.PageUp => i - p.Page,
                Key.PageDown => i + p.Page,
                Key.Home => 0,
                Key.End => Rows.Count - 1,
                _ => int.MinValue
            };
            if (j == int.MinValue)
                return;
            e.Handled = true;
            if (j < 0 && i >= 0 && e.Key is Key.Up or Key.Left)
                return;
            j = Math.Clamp(j, 0, Rows.Count - 1);
            l.SelectedIndex = j;
            Reveal(j);
        }
    }

    TilePanel? Panel() => Find<TilePanel>(TilesBox);
    static T? Find<T>(DependencyObject o)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++)
        {
            var c = VisualTreeHelper.GetChild(o, i);
            if (c is T t)
                return t;
            if (Find<T>(c) is { } d)
                return d;
        }

        return null;
    }

    void Reveal(int i)
    {
        if (_tiles)
        {
            if (Panel() is { } p)
                p.Show(i);
            if (TilesBox.IsKeyboardFocusWithin)
                (TilesBox.ItemContainerGenerator.ContainerFromIndex(i) as UIElement)?.Focus();
        }
        else
        {
            Table.ScrollIntoView(Rows[i]);
            if (Table.IsKeyboardFocusWithin)
                (Table.ItemContainerGenerator.ContainerFromIndex(i) as UIElement)?.Focus();
        }
    }

    // ── 오른쪽 미리보기 ──
    internal void Refresh(long id)
    {
        try
        {
            if (_job.View.Find(id) is { } c && _now?.Id == id)
                Details(_now = c);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    void Look(Candidate c) => Details(_now = c);
    void Big()
    {
        if (_now is { } c)
            Shell.Go(new LookPage(Shell, this, c));
    }

    void Details(Candidate? c)
    {
        _look?.Cancel();
        var ct = (_look = new CancellationTokenSource()).Token;
        _side.Children.Clear();
        if (c is null)
        {
            _side.Children.Add(Ui.Head("미리보기").At(b: 8));
            _side.Children.Add(Ui.Say("목록에서 파일을 고르면 여기에 보입니다.", 14, "Sub"));
            return;
        }

        var pic = new Border
        {
            Height = 200,
            CornerRadius = new CornerRadius(6),
            Child = Ui.Say("미리보기를 준비하는 중", 13, "Sub").Center()
        }.Fill("Bg");
        _side.Children.Add(pic);
        LookPage.Fill(pic, _job, c, 480, ct);
        _side.Children.Add(LookPage.Facts(Shell, _job, c, () => Refresh(c.Id), o => Shell.Go(new LookPage(Shell, this, c, o)), ct));
        _side.Children.Add(Ui.Wrap(Ui.Press("크게 보기", Big).Id("Big"), RecoveryJob.NeedsFull(c) && _job.Readable(c) ? Ui.Press("전체 검사", () => LookPage.CheckOne(Shell, _job, c, () => Refresh(c.Id))).At(l: 8).Id("CheckOne") : null).At(t: 12));
    }

    async void Answers()
    {
        if (System.Text.Json.JsonSerializer.Deserialize<List<PracticeAnswer>>(_job.View.Get("practice") ?? "[]") is not { Count: > 0 } list)
            return;
        var col = new StackPanel();
        var got = _job.View.Many(_job.View.Ids(new Filter { DeletedOnly = true, HideCarved = true }));
        foreach (var a in list)
        {
            var c = got.FirstOrDefault(x => x.Name == a.Name && (a.Folder is null || x.Folder.Trim('/') == a.Folder));
            bool same = c?.Sha256 == a.Sha256;
            col.Children.Add(Ui.Card(Ui.Col(Ui.Row(Ui.Say(a.Folder is null ? a.Name : a.Folder + " / " + a.Name, 15, bold: true).At(r: 12), c is null ? Ui.Say("찾지 못함", 14, "Sub") : Ui.Badge(c.PhotoOnly ? Shown.Unknown : c.Shown, c.DisplayLabel)), Ui.Say(a.What).At(t: 4), Ui.Say(a.Expect, 14, "Sub").At(t: 2), c is null ? null : Ui.Say(c.Sha256 is null ? "아직 꺼내 보지 않아 견줄 수 없습니다." : same ? "실제로 견주면: 처음 내용과 완전히 같습니다." : "실제로 견주면: 처음 내용과 다릅니다.", 14, "Accent", true).At(t: 4)), 10).At(b: 8));
        }

        var box = Ui.Scroll(col);
        box.MaxHeight = 460;
        await Shell.Ask("연습 정답", box, ["닫기"]);
    }
}
