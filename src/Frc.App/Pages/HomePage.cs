using System.Windows.Controls.Primitives;
using HackNyang.Frc.Jobs;

namespace HackNyang.Frc.App.Pages;
/// <summary>S1. 어떤 문제가 발생했나요?</summary>
public sealed class HomePage : Page
{
    public override string Heading => "어떤 문제가 발생했나요?";

    public HomePage(Shell shell) : base(shell)
    {
        var grid = new UniformGrid
        {
            Columns = 3
        };
        void Card(Situation s, string line)
        {
            var b = Ui.Press(Ui.Col(Ui.Say(Situations.Label(s), 18, bold: true).At(b: 6), Ui.Say(line, 14, "Sub")), () =>
            {
                Host.Situation = s;
                Host.ImagePath = null;
                Shell.Go(new DevicePage(Shell));
            }, "CardButton", $"{Situations.Label(s)}. {line}").Id("Situation" + s);
            b.MinHeight = 112;
            b.Margin = new Thickness(0, 0, 14, 14);
            grid.Children.Add(b);
        }

        Card(Situation.Deleted, "실수로 삭제했거나 휴지통을 비웠습니다.");
        Card(Situation.Formatted, "PC나 카메라에서 포맷했습니다.");
        Card(Situation.WontOpen, "\"포맷하시겠습니까\" 하고 묻습니다.");
        Card(Situation.Vanished, "파티션을 지웠거나 목록에 없습니다.");
        Card(Situation.NotSure, "복구냥이 순서대로 찾습니다.");
        var image = Ui.Press(Ui.Col(Ui.Say("이미지 파일에서 찾을래요", 18, bold: true).At(b: 6), Ui.Say("미리 만들어 둔 디스크 복사본이 있습니다.", 14, "Sub")), OpenImage, "CardButton", "이미지 파일에서 찾을래요. 미리 만들어 둔 디스크 복사본이 있습니다.").Id("OpenImage");
        image.MinHeight = 112;
        image.Margin = new Thickness(0, 0, 14, 14);
        grid.Children.Add(image);
        var stop = Ui.Col(Ui.Say("원본에는 새 파일을 저장하지 마세요.", 15, bold: true).At(b: 4), Ui.Say("C 드라이브에서 지웠다면 이 PC 사용을 멈추고 다른 PC에서 진행하세요."));
        var first = Ui.Wrap(Ui.Press("연습해 볼래요", () => Shell.Go(new LearnPage(Shell, "practice")), "Primary").Id("PracticeFirst").At(r: 10),
            Ui.Press("장치가 자꾸 끊겨요", () => Shell.Tell("여기서 멈춰도 괜찮습니다", "반복해서 연결하거나 읽지 마세요. 장치가 불안정하거나 유일한 중요 자료라면 전문 복구 업체에 먼저 문의하세요.")).Id("StopAdvice"));
        var foot = Ui.Wrap(Ui.Say("파일이 깨져서 안 열리나요? 장치에서 이상한 소리가 나나요?", 14, "Sub").Middle(), Ui.Press("도움말 보기", () => Shell.Go(new HelpPage(Shell)), "Link"), Ui.Say("처음이라 연습부터 하고 싶다면", 14, "Sub").Middle().At(l: 12), Ui.Press("배움터에서 연습하기", () => Shell.Go(new LearnPage(Shell)), "Link"));
        var head = Ui.Grid("", "* a", Ui.Col(Ui.Title(Heading).At(b: 6), Ui.Say("Windows v0.3.0 개발 후보 · 합성 이미지로 연습하세요", 15, "Sub")), Mascot.View(92).At(0, -10, 14, 4).Cell(0, 1));
        Content = Ui.Scroll(Body(head.At(b: 12), Ui.Note(stop, "Suspect").At(b: 12), first.At(b: 14), grid.At(r: -14), foot));
    }

    void OpenImage()
    {
        var d = new Microsoft.Win32.OpenFileDialog
        {
            Title = "디스크 이미지 파일 고르기",
            Filter = "디스크 이미지 (*.img;*.dd;*.raw;*.bin;*.vhd)|*.img;*.dd;*.raw;*.bin;*.vhd|모든 파일|*.*",
            CheckFileExists = true,
            ReadOnlyChecked = true
        };
        if (d.ShowDialog(Shell) == true)
            Use(d.FileName);
    }

    /// <summary>이미지 파일을 원본으로 고른다. 읽을 수 없는 형식이면 까닭을 알린다.</summary>
    internal void Use(string path)
    {
        try
        {
            using (SourceReader.OpenImage(path))
            {
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Shell.Tell("이 파일은 열 수 없습니다", e.Message);
            return;
        }

        Host.Situation = Situation.NotSure;
        Host.ImagePath = Path.GetFullPath(path);
        Host.Disk = null;
        Host.Volume = null;
        Host.Method = Method.Direct;
        Shell.Go(new MethodPage(Shell));
    }
}
