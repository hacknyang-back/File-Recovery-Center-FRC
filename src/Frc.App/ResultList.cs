using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.App;
/// <summary>목록 한 줄. 화면에 보일 때만 만들어진다.</summary>
public sealed class ResultRow(ResultList list, int index, Candidate c) : INotifyPropertyChanged
{
    public int Index => index;
    public Candidate C { get; private set; } = c;
    public string Name => C.NameState == NameState.None ? Saver.SuggestedName(C) : JobReport.SafeText(C.Name);
    public FontStyle Slant => C.NameState == NameState.None ? FontStyles.Italic : FontStyles.Normal;
    public string Label => C.DisplayLabel;
    public Geometry Shape => Ui.Shape(C.PhotoOnly ? Shown.Unknown : C.Shown);
    public Brush Ink => (Brush)Application.Current.Resources[Ui.Color(C.PhotoOnly ? Shown.Unknown : C.Shown)];
    public string SizeText => Text.Size(C.Size);
    public string When => C.Modified?.ToString("yyyy-MM-dd HH:mm") ?? "";
    public string Folder => C.NameState == NameState.None ? "" : JobReport.SafeText(C.Folder.Length == 0 ? "/" : C.Folder);
    public string Extra => (C.GroupSize > 1 ? "⧉ " : "") + (C.SameContent > 1 ? $"같은 내용 {C.SameContent}개 " : "") + (C.Marks.HasFlag(Mark.Risky) ? "실행 파일 " : "") + (C.Saved is not null ? "저장함" : "");
    public string Found => C.Engine switch
    {
        Engine.Tsk => "TSK",
        Engine.PhotoRec => "PhotoRec",
        Engine.Structure => "구조",
        _ => "FAT 사슬"
    };
    public string Start => C.Start < 0 ? "" : C.Start.ToString("X");
    public string Spoken => $"{Name}, {Label}, {SizeText}{(Selected ? ", 선택함" : "")}{(C.GroupSize > 1 ? ", 관련 후보 있음" : "")}{(C.Saved is not null ? ", 저장함" : "")}";

    public bool Selected
    {
        get => C.Selected;
        set
        {
            if (C.Selected == value)
                return;
            C.Selected = value;
            list.Toggle(this, value);
            Changed(nameof(Selected));
            Changed(nameof(Spoken));
        }
    }

    ImageSource? _thumb;
    bool _asked;
    /// <summary>격자에서 보일 때 처음 부르며, 그때 뒤에서 만들기 시작한다.</summary>
    public ImageSource? Thumb
    {
        get
        {
            if (!_asked && Media.Thumbs.Can(C) && list.Job.Readable(C))
            {
                _asked = true;
                _ = Load();
            }

            return _thumb;
        }
    }

    public string KindText => Kinds.Label(C.Kind);

    async Task Load()
    {
        var p = await list.Job.Thumbs.GetAsync(C, 200, 0, 1, list.Life);
        if (p is null)
            return;
        _thumb = Ui.Image(p);
        Changed(nameof(Thumb));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed(string? n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    public void Take(Candidate c)
    {
        C = c;
        Changed(null);
    }

    public override string ToString() => Spoken;
    // 쪽을 버렸다가 다시 읽어도 같은 줄로 알아보게 한다.
    public override bool Equals(object? o) => o is ResultRow r && r.C.Id == C.Id;
    public override int GetHashCode() => C.Id.GetHashCode();
}

/// <summary>
/// 100만 개도 버티는 목록. 번호 배열만 들고 있고, 화면이 달라는 줄만 200개씩 읽는다.
/// WPF가 줄을 열거하려 들면 안 되므로 IList로만 보인다.
/// </summary>
public sealed class ResultList(RecoveryJob job, CancellationToken life) : IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    const int PageSize = 200, KeepPages = 12;
    readonly Dictionary<int, ResultRow[]> _pages = [];
    readonly List<int> _order = [];
    long[] _ids = [];
    /// <summary>화면 스레드가 줄을 읽느라 디스크를 기다린 시간을 모두 더한 것. 창이 멈췄을 때 이 탓인지 가린다.</summary>
    internal TimeSpan Waited { get; private set; }
    public RecoveryJob Job => job;
    public CancellationToken Life => life;
    public Action? Toggled { get; set; }
    public required Action<Action<JobStore>> Write { get; init; }
    public long[] Ids => _ids;
    public int Count => _ids.Length;

    public void Replace(long[] ids)
    {
        _ids = ids;
        _pages.Clear();
        _order.Clear();
        PropertyChanged?.Invoke(this, new("Count"));
        PropertyChanged?.Invoke(this, new("Item[]"));
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>줄의 순서는 두고 내용만 새로 읽는다. 검사 결과가 채워질 때 목록이 튀지 않는다.</summary>
    /// <remarks>
    /// 읽기는 화면 밖에서 한다. 전체 선택처럼 큰 쓰기가 도는 동안에는 디스크가 몇 초씩 대답하지 않을 수 있고, 화면 스레드가 직접 읽으면 창이 그만큼 멈춘다.
    /// (2026-12-26 GitHub의 시험 기계에서 전체 선택 뒤 14.4초 멈춘 기록이 있다.)
    /// </remarks>
    /// <param name="still">읽은 것이 아직 쓸 만한지. 읽는 사이에 사용자가 선택을 바꿨으면 거짓이고, 그때는 화면을 건드리지 않는다.</param>
    /// <returns>화면에 옮겼으면 참.</returns>
    public async Task<bool> Freshen(Func<bool> still)
    {
        long[] ids = [.. _pages.Values.SelectMany(x => x).Select(r => r.C.Id).Distinct()];
        var map = ids.Length == 0 ? [] : await Task.Run(() => ids.Chunk(PageSize).SelectMany(part => job.Queries.Many(part)).ToDictionary(c => c.Id));
        if (!still())
            return false;
        foreach (var r in _pages.Values.SelectMany(x => x))
            if (map.TryGetValue(r.C.Id, out var c) && Differs(r.C, c))
                r.Take(c);
        return true;
    }

    static bool Differs(Candidate a, Candidate b) => a.State != b.State || a.Selected != b.Selected || a.Marks != b.Marks || a.Saved != b.Saved || a.GroupSize != b.GroupSize || a.SameContent != b.SameContent || a.Taken != b.Taken || a.Reason != b.Reason;
    public ResultRow this[int i]
    {
        get
        {
            int p = i / PageSize;
            if (!_pages.TryGetValue(p, out var rows))
            {
                int from = p * PageSize;
                var ids = _ids.AsSpan(from, Math.Min(PageSize, _ids.Length - from)).ToArray();
                long t = System.Diagnostics.Stopwatch.GetTimestamp();
                var got = job.View.Many(ids).ToDictionary(c => c.Id);
                Waited += System.Diagnostics.Stopwatch.GetElapsedTime(t);
                rows = [.. ids.Select((id, k) => new ResultRow(this, from + k, got.GetValueOrDefault(id) ?? new Candidate { Id = id, Name = "(없어짐)" }))];
                _pages[p] = rows;
                _order.Add(p);
                if (_order.Count > KeepPages)
                {
                    _pages.Remove(_order[0]);
                    _order.RemoveAt(0);
                }
            }

            return rows[i % PageSize];
        }
    }

    public void Toggle(ResultRow r, bool on)
    {
        long id = r.C.Id;
        Write(s => s.Select([id], on));
        Toggled?.Invoke();
    }

    object? IList.this[int i] { get => this[i]; set => throw new NotSupportedException(); }

    public int IndexOf(object? o) => o is ResultRow r && r.Index < _ids.Length && _ids[r.Index] == r.C.Id ? r.Index : -1;
    public bool Contains(object? o) => IndexOf(o) >= 0;
    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public IEnumerator GetEnumerator()
    {
        for (int i = 0; i < _ids.Length; i++)
            yield return this[i];
    }

    public int Add(object? v) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int i, object? v) => throw new NotSupportedException();
    public void Remove(object? v) => throw new NotSupportedException();
    public void RemoveAt(int i) => throw new NotSupportedException();
    public void CopyTo(Array a, int at)
    {
        for (int i = 0; i < _ids.Length; i++)
            a.SetValue(this[i], at + i);
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event PropertyChangedEventHandler? PropertyChanged;
}
