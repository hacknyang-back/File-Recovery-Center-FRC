using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HackNyang.Frc.Safety;
/// <summary>
/// 복구한 이름을 저장해도 되는 이름으로 바꾼다. 이름은 믿을 수 없는 디스크에서 온 글자라서
/// 폴더를 빠져나가는 이름, Windows 예약 이름, 보이지 않는 방향 글자, 너무 긴 이름을 여기서 모두 막는다.
/// </summary>
public static class SafeNames
{
    public const int MaxComponent = 150, MaxPath = 240;
    static readonly HashSet<string> Reserved = new(["CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$", .. "123456789¹²³".SelectMany(c => new[] { "COM" + c, "LPT" + c }), "COM0", "LPT0"], StringComparer.OrdinalIgnoreCase);
    public static string Component(string? raw)
    {
        var sb = new StringBuilder();
        string s = raw ?? "";
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                sb.Append(c).Append(s[++i]);
                continue;
            }

            bool bad = c < ' ' || c == 0x7F || "<>:\"/\\|?*".Contains(c) || char.IsSurrogate(c) || c is '\uFFFE' or '\uFFFF' || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator || IsDirectionTrick(c);
            sb.Append(bad ? '_' : c);
        }

        string n = Trim(sb.ToString());
        if (n.Length == 0)
            return "_";
        // "CON.txt", "nul .jpg"도 장치 이름으로 풀리므로 첫 점 앞을 본다.
        if (Reserved.Contains(n.Split('.')[0].TrimEnd(' ')))
            n = "_" + n;
        return Shorten(n, MaxComponent);
    }

    /// <summary>글자 방향을 뒤집어 "gpj.exe"를 "exe.jpg"처럼 보이게 하는 글자와 폭이 없는 글자.</summary>
    static bool IsDirectionTrick(char c) => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F' or '\u061C' or '\uFEFF' or '\u200B';
    static string Trim(string s) => s.TrimStart(' ').TrimEnd(' ', '.');
    static string Shorten(string n, int max)
    {
        if (n.Length <= max)
            return n;
        string ext = Path.GetExtension(n);
        if (ext.Length is < 2 or > 12)
            ext = "";
        string tag = "~" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(n)))[..6];
        int keep = Math.Max(1, max - ext.Length - tag.Length);
        string stem = n[..^ext.Length][..Math.Min(keep, n.Length - ext.Length)];
        if (char.IsHighSurrogate(stem[^1]))
            stem = stem[..^1];
        return stem.TrimEnd(' ', '.') + tag + ext;
    }

    /// <summary>폴더 부분과 이름을 저장 폴더 아래의 상대 경로로 만든다. ".."와 절대 경로는 이름 조각으로만 남아 폴더를 벗어날 수 없다.</summary>
    public static string Relative(string root, string? originalFolder, string name)
    {
        var parts = (originalFolder ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Where(p => p != ".").Select(Component).ToList();
        string file = Component(name);
        int room = Math.Max(40, MaxPath - Path.GetFullPath(root).Length - 1);
        while (parts.Count > 0 && parts.Sum(p => p.Length + 1) + file.Length > room)
        {
            int longest = parts.Select((p, i) => (p.Length, i)).Max().i;
            if (parts[longest].Length > 16)
                parts[longest] = Shorten(parts[longest], Math.Max(16, parts[longest].Length / 2));
            else if (file.Length > 60)
                file = Shorten(file, Math.Max(60, file.Length / 2));
            else
                parts.RemoveAt(parts.Count / 2);
        }

        if (file.Length > room)
            file = Shorten(file, room);
        return Path.Combine([.. parts, file]);
    }

    /// <summary>"이름.jpg"가 이미 있으면 "이름 (2).jpg".</summary>
    public static string Numbered(string relative, int n)
    {
        if (n < 2)
            return relative;
        string dir = Path.GetDirectoryName(relative) ?? "", ext = Path.GetExtension(relative), stem = Path.GetFileNameWithoutExtension(relative);
        return Path.Combine(dir, $"{stem} ({n}){ext}");
    }

    static readonly HashSet<string> Executables = new([".exe", ".com", ".scr", ".pif", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".msi", ".msp", ".msix", ".appx", ".dll", ".sys", ".cpl", ".jar", ".lnk", ".url", ".reg", ".inf", ".chm", ".gadget", ".application", ".xll", ".docm", ".xlsm", ".pptm", ".iso", ".vhd", ".vhdx", ".library-ms", ".settingcontent-ms"], StringComparer.OrdinalIgnoreCase);
    /// <summary>열면 무언가 실행될 수 있는 종류. 저장은 하되 표시를 붙인다.</summary>
    public static bool IsRisky(string name) => Executables.Contains(Path.GetExtension(name.TrimEnd(' ', '.')));
}
