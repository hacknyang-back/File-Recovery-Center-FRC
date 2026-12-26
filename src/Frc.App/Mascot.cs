using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace HackNyang.Frc.App;
/// <summary>
/// 복구냥의 고양이 레스큐(Rescue). HackNyang 홈페이지의 레스큐 카드 그림이다.
/// rescue.png(카드 전체)와 rescue-face.png(얼굴을 가까이 잡은 것)는 tools\brand_crop.py 가 만든다. 출처는 docs\brand\PROVENANCE.md.
/// 설치 프로그램(Frc.Setup)도 이 파일과 두 그림을 함께 넣는다(tools\build.ps1).
/// </summary>
public static class Mascot
{
    /// <summary>카드 그림 전체.</summary>
    public static BitmapSource Card { get; } = Load("rescue.png");

    /// <summary>얼굴을 가까이 잡은 것.</summary>
    public static BitmapSource Face { get; } = Load("rescue-face.png");

    /// <summary>화면에 놓는 그림. 48까지는 얼굴, 그보다 크면 카드 전체.</summary>
    public static Image View(double size)
    {
        var i = new Image { Source = size <= 48 ? Face : Card, Width = size, Height = size };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
        return i;
    }

    static BitmapSource Load(string name)
    {
        using var s = typeof(Mascot).Assembly.GetManifestResourceStream(name)!;
        var f = BitmapFrame.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        f.Freeze();
        return f;
    }
}
