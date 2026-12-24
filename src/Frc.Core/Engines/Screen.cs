using System.Text;

namespace HackNyang.Frc.Engines;
/// <summary>
/// PhotoRec은 진행률을 터미널 그림으로만 알려 준다. 바뀐 글자만 골라 다시 그리므로 줄 단위로 읽으면 숫자가 깨진다.
/// 그래서 커서 이동과 지우기만 아는 아주 작은 터미널을 흉내 내 화면을 되살린 뒤 읽는다.
/// </summary>
public sealed class Screen(int rows = 25, int cols = 80)
{
    readonly char[,] _c = Blank(rows, cols);
    int _r, _x;
    readonly StringBuilder _esc = new();
    int _mode; // 0 글자, 1 ESC 뒤, 2 CSI 안
    static char[,] Blank(int r, int c)
    {
        var a = new char[r, c];
        for (int i = 0; i < r; i++)
            for (int j = 0; j < c; j++)
                a[i, j] = ' ';
        return a;
    }

    public void Feed(ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            if (_mode == 1)
            {
                if (b == '[')
                {
                    _mode = 2;
                    _esc.Clear();
                }
                else
                    _mode = 0;
                continue;
            }

            if (_mode == 2)
            {
                if (b is >= 0x40 and <= 0x7E)
                {
                    Csi((char)b);
                    _mode = 0;
                }
                else if (_esc.Length < 32)
                    _esc.Append((char)b);
                continue;
            }

            switch (b)
            {
                case 0x1B:
                    _mode = 1;
                    break;
                case (byte)'\r':
                    _x = 0;
                    break;
                case (byte)'\n':
                    _r = Math.Min(rows - 1, _r + 1);
                    break;
                case 8:
                    _x = Math.Max(0, _x - 1);
                    break;
                case < 32:
                    break;
                default:
                    if (_x >= cols)
                    {
                        _x = 0;
                        _r = Math.Min(rows - 1, _r + 1);
                    }

                    _last = (char)b;
                    _c[_r, _x++] = _last;
                    break;
            }
        }
    }

    char _last = ' ';
    void Csi(char f)
    {
        var p = _esc.ToString().TrimStart('?').Split(';').Select(s => int.TryParse(s, out int v) ? Math.Clamp(v, 0, 1000) : -1).ToArray();
        int P(int i, int d) => i < p.Length && p[i] > 0 ? p[i] : d;
        int x = Math.Min(_x, cols - 1);
        switch (f)
        {
            case 'H' or 'f':
                _r = Math.Clamp(P(0, 1) - 1, 0, rows - 1);
                _x = Math.Clamp(P(1, 1) - 1, 0, cols - 1);
                break;
            case 'A':
                _r = Math.Max(0, _r - P(0, 1));
                break;
            case 'B' or 'e':
                _r = Math.Min(rows - 1, _r + P(0, 1));
                break;
            case 'C' or 'a':
                _x = Math.Min(cols - 1, x + P(0, 1));
                break;
            case 'D':
                _x = Math.Max(0, x - P(0, 1));
                break;
            case 'G' or '`':
                _x = Math.Clamp(P(0, 1) - 1, 0, cols - 1);
                break;
            case 'd':
                _r = Math.Clamp(P(0, 1) - 1, 0, rows - 1);
                break;
            case 'E':
                _r = Math.Min(rows - 1, _r + P(0, 1));
                _x = 0;
                break;
            case 'J':
                {
                    int m = Math.Max(0, p[0]);
                    for (int i = 0; i < rows; i++)
                        for (int j = 0; j < cols; j++)
                            if (m >= 2 || (m == 0 ? i > _r || i == _r && j >= x : i < _r || i == _r && j <= x))
                                _c[i, j] = ' ';
                    break;
                }

            case 'K':
                {
                    int m = Math.Max(0, p[0]);
                    for (int j = 0; j < cols; j++)
                        if (m == 2 || (m == 0 ? j >= x : j <= x))
                            _c[_r, j] = ' ';
                    break;
                }

            case 'X':
                for (int j = x; j < Math.Min(cols, x + P(0, 1)); j++)
                    _c[_r, j] = ' ';
                break;
            case '@':
                {
                    int n = Math.Min(P(0, 1), cols - x);
                    for (int j = cols - 1; j >= x + n; j--)
                        _c[_r, j] = _c[_r, j - n];
                    for (int j = x; j < x + n; j++)
                        _c[_r, j] = ' ';
                    break;
                }

            case 'P':
                {
                    int n = Math.Min(P(0, 1), cols - x);
                    for (int j = x; j < cols; j++)
                        _c[_r, j] = j + n < cols ? _c[_r, j + n] : ' ';
                    break;
                }

            case 'b':
                for (int i = 0, n = Math.Min(P(0, 1), cols); i < n && _x < cols; i++)
                    _c[_r, _x++] = _last;
                break;
            case 'L':
                {
                    int n = Math.Min(P(0, 1), rows - _r);
                    for (int i = rows - 1; i >= _r; i--)
                        for (int j = 0; j < cols; j++)
                            _c[i, j] = i - n >= _r ? _c[i - n, j] : ' ';
                    break;
                }

            case 'M':
                {
                    int n = Math.Min(P(0, 1), rows - _r);
                    for (int i = _r; i < rows; i++)
                        for (int j = 0; j < cols; j++)
                            _c[i, j] = i + n < rows ? _c[i + n, j] : ' ';
                    break;
                }
        }
    }

    public string Text()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < rows; i++)
        {
            for (int j = 0; j < cols; j++)
                sb.Append(_c[i, j]);
            while (sb.Length > 0 && sb[^1] == ' ')
                sb.Length--;
            sb.Append('\n');
        }

        return sb.ToString();
    }
}
