using System.Globalization;

namespace HackNyang.Frc;

public static class Text
{
    /// <summary>Windows 탐색기와 같은 1024 기준으로 적는다.</summary>
    public static string Size(long bytes)
    {
        string[] u = ["바이트", "KB", "MB", "GB", "TB", "PB"];
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1)
        {
            v /= 1024;
            i++;
        }

        return i == 0 ? $"{bytes}바이트" : v.ToString(v >= 100 ? "0" : v >= 10 ? "0.#" : "0.##", CultureInfo.InvariantCulture) + u[i];
    }

    public static string Count(long n) => n.ToString("#,0", CultureInfo.InvariantCulture);
    /// <summary>남은 시간은 어림값으로만 말한다.</summary>
    public static string About(TimeSpan t) => t.TotalSeconds < 60 ? "1분 안쪽" : t.TotalMinutes < 60 ? $"약 {Math.Ceiling(t.TotalMinutes):0}분" : t.TotalHours < 24 ? $"약 {t.TotalHours:0.#}시간" : "하루 이상";
    public static string Took(TimeSpan t) => t.TotalSeconds < 60 ? $"{Math.Max(1, t.TotalSeconds):0}초" : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes}분 {t.Seconds}초" : $"{(int)t.TotalHours}시간 {t.Minutes}분";
}
