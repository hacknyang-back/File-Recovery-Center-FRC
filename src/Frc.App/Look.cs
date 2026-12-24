using Microsoft.Win32;

namespace HackNyang.Frc.App;
/// <summary>색과 글자 모양. 초록, 주황, 회색은 파일 상태에만 쓰고 빨강은 막을 때와 지울 때만 쓴다.</summary>
public static class Look
{
    static readonly Dictionary<string, (string Light, string Dark)> Colors = new()
    {
        ["Bg"] = ("#F3F6F6", "#10191C"),
        ["Panel"] = ("#FFFFFF", "#18242A"),
        ["Line"] = ("#CBD5D7", "#3A4C53"),
        ["Text"] = ("#14333A", "#E9F1F1"),
        ["Sub"] = ("#4B6067", "#AEBFC3"),
        ["Accent"] = ("#17786C", "#5CCDBD"),
        ["OnAccent"] = ("#FFFFFF", "#06201C"),
        ["Soft"] = ("#E1F0ED", "#1C3936"),
        ["Pass"] = ("#2A7A2F", "#84CF87"),
        ["Suspect"] = ("#A84B00", "#F5A855"),
        ["Unknown"] = ("#596A70", "#B3BFC3"),
        ["Danger"] = ("#B3261E", "#FF9A8D"),
        ["Hover"] = ("#E9EFEF", "#22323A"),
    };
    /// <summary>Fluent 테마는 Windows 강조 색(보통 파랑)을 쓴다. 복구냥 색으로 바꿀 자리만 적었다.</summary>
    static readonly string[] AccentKeys = [..new[]
    {
        "Checked",
        "CheckedPointerOver",
        "CheckedPressed"
    }.SelectMany(s => new[] { "CheckBoxCheckBackgroundFill" + s, "CheckBoxCheckBackgroundStroke" + s }), "RadioButtonOuterEllipseCheckedFill", "RadioButtonOuterEllipseCheckedStroke", "RadioButtonCheckOuterEllipseCheckedFillPointerOver", "RadioButtonOuterEllipseCheckedStrokePointerOver", "RadioButtonCheckOuterEllipseCheckedFillPressed", "RadioButtonCheckOuterEllipseCheckedStrokePressed", "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentTextFillColorPrimaryBrush", "SystemAccentColorBrush", "ProgressBarForeground", "ProgressBarIndeterminateForeground"];
    public static bool Dark { get; private set; }

    public static bool SystemDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception e) when (e is IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static void Apply(Application app, ThemeChoice choice)
    {
        Dark = choice == ThemeChoice.Dark || choice == ThemeChoice.System && SystemDark();
        bool contrast = SystemParameters.HighContrast;
        app.ThemeMode = contrast ? ThemeMode.System : Dark ? ThemeMode.Dark : ThemeMode.Light;
        foreach (var (name, (light, dark)) in Colors)
        {
            var c = contrast ? name switch
            {
                "Bg" or "Panel" or "Soft" or "Hover" => SystemColors.WindowColor,
                "Accent" => SystemColors.HighlightColor,
                "OnAccent" => SystemColors.HighlightTextColor,
                _ => SystemColors.WindowTextColor
            } : (Color)ColorConverter.ConvertFromString(Dark ? dark : light);
            var b = new SolidColorBrush(c);
            b.Freeze();
            app.Resources[name] = b;
            if (name == "Accent")
                foreach (string k in AccentKeys)
                    app.Resources[k] = b;
            if (name == "Line")
                app.Resources["ProgressBarBackground"] = b;
        }

        if (!app.Resources.MergedDictionaries.Any(d => d.Source?.OriginalString.Contains("Styles.xaml") == true))
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Bokgunyang;component/Styles.xaml", UriKind.Relative) });
    }
}
