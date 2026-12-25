using HackNyang.Frc.Jobs;

namespace HackNyang.Frc.App.Pages;
/// <summary>S9. 지난 작업을 다시 열거나 지운다. 멈춘 검색을 이어서 하는 기능은 없다.</summary>
public sealed class ShelfPage : Page
{
    public override string Heading => "작업 목록";

    readonly StackPanel _list = new();
    public ShelfPage(Shell shell) : base(shell) => Content = Ui.Scroll(Body(Ui.Title(Heading).At(b: 6), Ui.Say("지난 검색 결과를 다시 엽니다. 멈춘 정밀 검색은 이어할 수 없고, 다시 하면 처음부터 시작합니다.", 14, "Sub").At(b: 16), _list, Ui.Press("다른 폴더의 작업 찾기", Browse, "Link").Left().At(t: 8)));
    public override async void Enter()
    {
        if (Host.Job is { Phase: not JobPhase.Idle })
        {
        }

        await Load();
    }

    async Task Load()
    {
        _list.Children.Clear();
        _list.Children.Add(Ui.Say("불러오는 중", 14, "Sub"));
        string? open = Host.Job?.Ws.Path;
        var items = await Task.Run(() => JobShelf.List(Host.Shelves()));
        _list.Children.Clear();
        if (items.Count == 0)
        {
            _list.Children.Add(Ui.Card(Ui.Say("보관 중인 작업이 없습니다. 검색을 시작하면 여기에 남습니다.", ink: "Sub")));
            return;
        }

        foreach (var i in items)
        {
            bool mine = open is not null && string.Equals(open, i.Folder, StringComparison.OrdinalIgnoreCase);
            string name = i.Plan?.SourceName ?? Path.GetFileName(i.Folder), about = $"{i.Created:yyyy-MM-dd HH:mm}, {(i.Plan is { } p ? Situations.Label(p.Situation) + ", " : "")}{(mine ? "지금 열려 있음" : i.StatusText)}, {Text.Count(i.Found)}개 찾음, {Text.Size(i.Bytes)} 차지";
            var acts = Ui.Row(Ui.Press(mine ? "돌아가기" : "결과 열기", () => Open(i, mine), "Primary", $"{name} 결과 열기").At(r: 8), Ui.Press("삭제", () => Delete(i), "DangerBtn", $"{name} 작업 삭제"));
            ((Button)acts.Children[0]).IsEnabled = mine || i.Problem is null && !i.Busy;
            ((Button)acts.Children[1]).IsEnabled = !mine && i.Problem is null && !i.Busy;
            var col = Ui.Col(Ui.Say(name, 16, bold: true), Ui.Say(about, 14, "Sub").At(t: 3));
            if (i.Problem is not null)
                col.Children.Add(Ui.Say("복구냥이 만든 작업인지 확인할 수 없어 여기서는 지우지 않습니다. 필요 없는 폴더라면 탐색기에서 직접 지워 주세요. " + i.Folder, 13, "Sub").At(t: 4));
            if (i.Status == JobStatus.DeviceStopped)
                col.Children.Add(Ui.Say("장치 문제로 멈춘 작업입니다. 이 장치를 다시 읽지 말고, 중요한 자료라면 전문 복구 업체에 문의해 주세요.", 14, "Suspect").At(t: 4));
            if (i.Status == JobStatus.Unplugged)
                col.Children.Add(Ui.Say("찾는 도중에 장치 연결이 끊긴 작업입니다. 장치를 다시 꽂고 결과 열기를 누르면 다시 찾을 수 있습니다. 또 끊기면 그만 읽고, 중요한 자료라면 전문 복구 업체에 문의해 주세요.", 14, "Suspect").At(t: 4));
            _list.Children.Add(Ui.Card(Ui.Grid("", "* a", col, acts.Middle().Cell(0, 1))).At(b: 10).Named(name));
        }
    }

    async void Open(ShelfItem i, bool mine)
    {
        if (mine)
        {
            Shell.Go(Host.Job!.NeedsCopy ? new CopyPage(Shell) : new ResultPage(Shell));
            return;
        }

        if (!await Shell.CloseJob())
            return;
        IsEnabled = false;
        try
        {
            var j = await Task.Run(() => RecoveryJob.Open(Host.Engines, Host.Locator, Host.Devices, i.Folder));
            Host.Attach(j);
            Host.Kinds.Clear();
            Host.Kinds.UnionWith(j.Plan.Kinds);
            if (j.NeedsCopy)
            {
                await Shell.ReleaseJob();
                Shell.Tell("복사가 끝나지 않은 작업입니다", "복사본이 완성되지 않아 볼 결과가 없습니다.", "같은 장치를 다시 연결하고 처음 화면에서 새로 시작해 주세요.");
                return;
            }

            Shell.Go(!j.QuickDone && j.View.Count() == 0 ? new SearchPage(Shell) : new ResultPage(Shell));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Native.SqliteException)
        {
            Shell.Tell("작업을 열지 못했습니다", e.Message);
        }
        finally
        {
            IsEnabled = true;
        }
    }

    async void Delete(ShelfItem i)
    {
        if (await ConfirmDelete(Shell, i.Folder))
        {
            await Remove(Shell, i.Folder);
            await Load();
        }
    }

    internal static async Task<bool> ConfirmDelete(Shell shell, string folder)
    {
        var sizes = await Task.Run(() =>
        {
            try
            {
                return JobShelf.Sizes(folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        });
        var col = Ui.Col(Ui.Say($"작업 파일 {Text.Size(sizes.Sum(s => s.Bytes))}를 삭제합니다.").At(b: 6));
        foreach (var (what, b) in sizes)
            col.Children.Add(Ui.Say($"{what} {Text.Size(b)}", 13, "Sub").At(l: 12));
        col.Children.Add(Ui.Say("삭제하면 이 검색 결과를 다시 열 수 없고, 다시 찾으려면 처음부터 검색해야 합니다. 이미 저장한 파일은 그대로 남습니다.").At(t: 8));
        col.Children.Add(Ui.Say("작업 파일에는 사진 미리보기와 파일 이름 같은 개인 정보가 들어 있습니다. 이 삭제는 일반 삭제여서 SSD나 USB 메모리에서는 지운 내용이 완전히 사라졌다고 보장할 수 없습니다.", 12, "Sub").At(t: 8));
        return await shell.Ask("작업 파일을 삭제할까요?", col, ["삭제", "보관"], 0, danger: true) == 0;
    }

    internal static async Task Remove(Shell shell, string folder)
    {
        try
        {
            if (!await Task.Run(() => JobShelf.Delete(folder)))
                await shell.Ask("작업 파일을 지웠습니다", ["그 폴더에 복구냥이 만들지 않은 파일이 있어 폴더는 남겨 두었습니다.", folder], ["닫기"]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await shell.Ask("작업 파일을 다 지우지 못했습니다", [e.Message, folder], ["닫기"]);
        }
    }

    void Browse()
    {
        var d = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "작업 폴더가 모여 있는 곳 고르기"
        };
        if (d.ShowDialog(Shell) != true)
            return;
        string root = File.Exists(Path.Combine(d.FolderName, "job.db")) ? Path.GetDirectoryName(d.FolderName)! : d.FolderName;
        Host.Remember(root);
        _ = Load();
    }
}
