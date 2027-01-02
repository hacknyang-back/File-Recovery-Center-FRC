using HackNyang.Frc.Jobs;

namespace HackNyang.Frc.App.Pages;
/// <summary>S12 도움말. 모두 프로그램 안에 들어 있고 인터넷을 열지 않는다.</summary>
public sealed class HelpPage : Page
{
    public override string Heading => "도움말";

    public HelpPage(Shell shell, string? open = null) : base(shell)
    {
        var col = Body(Ui.Title(Heading).At(b: 14));
        void Topic(string id, string title, params object[] body)
        {
            var c = new StackPanel();
            foreach (object o in body)
                c.Children.Add(o is string s ? Ui.Say(s).At(4, 6, 4, 4) : (UIElement)o);
            var e = new Expander
            {
                Header = Ui.Say(title, 15, bold: true),
                Content = c,
                IsExpanded = open == id
            }.Named(title);
            if (open == id)
                e.Loaded += (_, _) => e.BringIntoView();
            col.Children.Add(e.At(b: 8));
        }

        Topic("first", "가장 먼저 할 일", "파일을 잃어버린 장치의 사용을 바로 멈춰 주세요. 사진을 더 찍거나, 파일을 복사하거나, 그 장치에 프로그램을 설치하면 지워진 자리가 덮어쓰입니다.", "아주 중요한 자료라면 원본 보존 복구를 권합니다. 장치 전체를 한 번만 읽어 복사본을 만들고, 그 뒤로는 복사본에서만 찾습니다.");
        Topic("missing", "장치가 목록에 안 보여요", "케이블이나 카드 리더기를 바꿔 꽂고 새로 고침을 눌러 주세요. Windows의 디스크 관리에도 보이지 않으면 소프트웨어로는 읽을 수 없습니다.", "인식이 아예 안 되거나 소리가 나면 전원을 끄고 전문 복구 업체에 문의해 주세요.");
        Topic("broken", "장치에서 이상한 소리가 나거나 연결이 자꾸 끊겨요", "물리적인 고장일 수 있습니다. 계속 읽으면 상태가 더 나빠질 수 있으니 전원을 끄고 연결을 뽑아 주세요.", "중요한 자료라면 다른 프로그램도 돌리지 말고 전문 복구 업체에 문의해 주세요. 복구냥은 고장 난 장치를 위한 프로그램이 아닙니다.");
        Topic("repair", "파일이 깨져서 안 열려요", "복구냥은 지워진 파일을 찾는 프로그램이고, 이미 깨진 파일을 고치지는 못합니다. 다만 그 파일이 한 번 지워졌다가 복구된 것이라면, 원본 장치를 다시 검색해 더 온전한 결과를 찾을 수 있습니다.", Ui.Press("파일을 지웠어요로 시작하기", () =>
        {
            Host.Situation = Situation.Deleted;
            Host.ImagePath = null;
            Shell.Go(new DevicePage(Shell));
        }).Left());
        Topic("state", "검사 통과, 손상 의심, 확인 못 함은 무슨 뜻인가요", Ui.Row(Ui.Badge(Store.Shown.Passed).At(4, 4, 12, 4), Ui.Say("검사에서 문제를 찾지 못했습니다.").Middle()), Ui.Row(Ui.Badge(Store.Shown.Suspect).At(4, 4, 12, 4), Ui.Say("일부나 전체가 깨졌을 가능성이 있습니다.").Middle()), Ui.Row(Ui.Badge(Store.Shown.Unknown).At(4, 4, 12, 4), Ui.Say("전체를 검사하지 않았거나 검사할 수 없는 형식입니다.").Middle()), "사진만 판독은 큰 사진을 끝까지 읽었지만 제조사 자료는 확인하지 못했다는 뜻입니다. 검사 통과도 지워지기 전과 완전히 같다는 보장은 아닙니다. 사진(JPEG)에는 내용이 맞는지 확인할 값이 들어 있지 않아, 거의 똑같은 사진 조각이 섞이면 드물게 통과할 수 있습니다. 중요한 파일은 직접 열어 확인해 주세요.");
        Topic("ssd", "SSD에서 지운 파일은 왜 찾기 어려운가요", "SSD는 지운 자리를 미리 비워 두는 기능(TRIM)이 있어, 이름은 남아도 내용이 0으로 비어 있을 수 있습니다. 배움터에서 그림으로 볼 수 있습니다.", Ui.Press("배움터 열기", () => Shell.Go(new LearnPage(Shell, "ssd"))).Left());
        Topic("same", "왜 같은 파일이 두 번 보이나요", "이름 기록으로 찾은 것과 내용으로 찾은 것을 따로 보여 주기 때문입니다. 복구냥은 두 결과를 합치지 않습니다. 잘못 합친 파일 하나가 확실하지 않은 파일 둘보다 나쁘기 때문입니다. ⧉ 표시가 있으면 나란히 볼 수 있습니다.");
        Topic("where", "왜 저장할 곳을 마음대로 고를 수 없나요", "찾는 장치와 같은 디스크에 저장하면 아직 되찾지 않은 파일을 덮어쓸 수 있습니다. 그래서 같은 디스크와, 어느 디스크인지 알 수 없는 위치(네트워크 드라이브, 저장소 공간 등)는 막습니다. 이 규칙은 끌 수 없습니다.");
        Topic("no", "이 판에서 하지 못하는 일", "Windows가 설치된 디스크를 켜 둔 채로 복구하기, 고장 난 디스크 읽기, 깨진 영상 고치기, 휴대폰 안의 저장 공간 읽기, 암호로 잠긴 드라이브 읽기, 멈춘 검색 이어하기는 하지 못합니다.", "HEIC와 카메라 RAW 사진은 찾을 수는 있지만 전체 검사와 미리보기를 하지 못해 \"확인 못 함\"으로 보입니다.");
        Topic("keys", "키보드로 쓰기", "Tab으로 옮기고 Enter나 Space로 누릅니다. 결과 목록에서는 방향키로 옮기고, Space로 고르고, Shift+Space로 앞서 고른 곳부터 이어 고르고, Enter로 크게 봅니다. Ctrl+A는 지금 거른 파일 전체를 고르고, Ctrl+F는 이름 검색으로 갑니다. F1은 도움말입니다.");
        Content = Ui.Scroll(col);
    }
}
