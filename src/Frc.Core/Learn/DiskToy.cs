namespace HackNyang.Frc.Learn;
/// <summary>배움터의 장난감 디스크. 칸 48개에 파일을 담고 지우며 무엇이 남는지 눈으로 본다. 진짜 디스크와는 아무 관계가 없다.</summary>
public sealed class DiskToy
{
    public const int Cells = 48;
    /// <summary>칸에 실제로 남아 있는 내용. 파일 번호와 몇 번째 조각인지.</summary>
    public readonly record struct Cell(int File, int Part)
    {
        public bool Empty => File == 0;
    }

    public sealed record Entry(int File, string Name, IReadOnlyList<int> Where, bool Deleted);
    public sealed record Found(string Name, int File, int Right, int Total, bool ByName)
    {
        public string Verdict => Right == Total ? "처음 내용 그대로" : Right == 0 ? "모두 다른 내용" : $"{Total}칸 중 {Total - Right}칸이 다른 내용";
        public bool Same => Right == Total;
    }

    readonly Cell[] _cells = new Cell[Cells];
    readonly bool[] _used = new bool[Cells];
    readonly List<Entry> _names = [];
    int _next = 1;
    public IReadOnlyList<Cell> Content => _cells;
    public IReadOnlyList<Entry> Names => _names;

    public bool Used(int i) => _used[i];
    public bool Ssd { get; init; }

    /// <summary>앞에서부터 빈칸에 담는다. 이어진 자리가 없으면 조각난다. 자리가 모자라면 false.</summary>
    public bool Save(string name, int size)
    {
        var free = Enumerable.Range(0, Cells).Where(i => !_used[i]).ToList();
        if (free.Count < size || size < 1)
            return false;
        var at = free.Take(size).ToList();
        int id = _next++;
        _all[id] = size;
        for (int i = 0; i < size; i++)
        {
            _cells[at[i]] = new Cell(id, i);
            _used[at[i]] = true;
        }

        _names.Add(new Entry(id, name, at, false));
        return true;
    }

    /// <summary>지우기는 이름표에 줄을 긋고 자리를 "빈칸"이라고 적는 일이다. 내용은 건드리지 않는다. SSD는 잠시 뒤 스스로 비운다.</summary>
    public void Delete(int file)
    {
        int i = _names.FindIndex(n => n.File == file && !n.Deleted);
        if (i < 0)
            return;
        _names[i] = _names[i] with
        {
            Deleted = true
        };
        foreach (int c in _names[i].Where)
            _used[c] = false;
    }

    public void Trim()
    {
        for (int i = 0; i < Cells; i++)
            if (!_used[i])
                _cells[i] = default;
    }

    public void Format()
    {
        foreach (var n in _names.ToList())
            Delete(n.File);
        _names.Clear();
    }

    /// <summary>빠른 검색: 지운 이름표가 가리키는 자리를 그대로 읽는다.</summary>
    public List<Found> Quick() => [.. _names.Where(n => n.Deleted).Select(n => new Found(n.Name, n.File, n.Where.Select((c, i) => _cells[c] == new Cell(n.File, i)).Count(ok => ok), n.Where.Count, true))];
    /// <summary>정밀 검색: 이름표는 보지 않고, 파일의 첫 조각을 찾아 그 뒤가 이어져 있다고 보고 읽는다.</summary>
    public List<Found> Deep()
    {
        var list = new List<Found>();
        for (int i = 0; i < Cells; i++)
        {
            if (_cells[i].Empty || _cells[i].Part != 0)
                continue;
            int id = _cells[i].File, size = _sizes(id), right = 0;
            for (int k = 0; k < size && i + k < Cells; k++)
                if (_cells[i + k] == new Cell(id, k))
                    right++;
            list.Add(new Found($"이름 없음 {list.Count + 1}", id, right, size, false));
        }

        return list;
        int _sizes(int id) => _all.GetValueOrDefault(id, _names.FirstOrDefault(n => n.File == id)?.Where.Count ?? _cells.Where(c => c.File == id).Max(c => c.Part) + 1);
    }

    readonly Dictionary<int, int> _all = []; // 이름표를 비운 뒤에도 정답을 매기려고 처음 크기를 적어 둔다
}
