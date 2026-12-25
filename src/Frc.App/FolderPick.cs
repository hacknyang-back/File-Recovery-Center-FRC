using HackNyang.Frc.Safety;

namespace HackNyang.Frc.App;
/// <summary>저장할 폴더 고르기. 원본과 같은 디스크와 알 수 없는 곳은 고르는 순간에 막고 까닭을 보여 준다.</summary>
public static class FolderPick
{
    public static async Task<string?> Ask(Shell shell, Func<string, long, bool, Verdict> check, string title, string suggest, long need, bool large)
    {
        var box = new TextBox
        {
            MinWidth = 420,
            Padding = new Thickness(8, 6, 8, 6),
            FontSize = 14
        }.Named("폴더 경로").Id("FolderPath");
        var verdict = Ui.Say("", 14);
        var list = new ListBox
        {
            Height = 240,
            BorderThickness = new Thickness(1)
        }.Named("폴더 목록").Id("FolderList");
        string? at = null;
        bool ok = false;
        void Judge()
        {
            string p = box.Text.Trim();
            if (p.Length == 0 || !Path.IsPathFullyQualified(p))
            {
                ok = false;
                verdict.Text = "드라이브부터 시작하는 폴더 경로를 적거나 목록에서 골라 주세요.";
                verdict.Ink("Sub");
                return;
            }

            var v = check(p, need, large);
            ok = v.Ok;
            verdict.Text = (ok ? "✓ " : "") + v.Message + (v.Place.FinalPath.Length > 0 && !p.StartsWith(v.Place.FinalPath, StringComparison.OrdinalIgnoreCase) ? $" (실제 위치: {v.Place.FinalPath})" : "") + (ok && WriteGuard.FreeSpace(p) is long f ? $" 남은 공간 {Text.Size(f)}" : "");
            verdict.Ink(ok ? "Accent" : "Danger");
        }

        int fill = 0;
        async void Fill(string? dir)
        {
            int mine = ++fill;
            at = dir;
            list.Items.Clear();
            if (dir is null)
            {
                list.Items.Add(new ListBoxItem { Content = Ui.Say("드라이브를 확인하는 중입니다", 14, "Sub"), IsEnabled = false }.Named("드라이브를 확인하는 중입니다"));
                List<(string, Verdict)> drives;
                try
                {
                    drives = await Task.Run(() => shell.Host.Devices.List().SelectMany(d => d.Volumes).Where(v => v.Letter is not null).Select(v => v.Letter!).Distinct().Order().Select(d => (d, check(d, 0, large))).ToList());
                }
                catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception)
                {
                    drives = [];
                }

                if (mine != fill)
                    return;
                list.Items.Clear();
                foreach (var (d, v) in drives)
                {
                    var i = new ListBoxItem
                    {
                        Content = Ui.Say(v.Ok ? d : $"{d}  {v.Message}", 14, v.Ok ? "Text" : "Sub"),
                        Tag = d,
                        IsEnabled = v.Ok
                    }.Named(v.Ok ? d : $"{d} 고를 수 없음. {v.Message}");
                    list.Items.Add(i);
                }

                return;
            }

            list.Items.Add(new ListBoxItem { Content = Ui.Say("↑ 위로"), Tag = "" }.Named("위 폴더로"));
            try
            {
                foreach (var d in new DirectoryInfo(dir).EnumerateDirectories("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System }).OrderBy(d => d.Name).Take(2000))
                    list.Items.Add(new ListBoxItem { Content = Ui.Say(d.Name), Tag = d.FullName }.Named(d.Name));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        void Open()
        {
            if (list.SelectedItem is not ListBoxItem { Tag: string t })
                return;
            if (t == "")
            {
                Fill(Path.GetDirectoryName(at));
                if (at is not null)
                    box.Text = at;
            }
            else
            {
                box.Text = Path.GetPathRoot(t) == t ? Path.Combine(t, suggest) : t;
                Fill(t);
            }

            if (list.Items.Count > 0)
                ((ListBoxItem)list.Items[0]).Focus();
        }

        list.MouseDoubleClick += (_, _) => Open();
        list.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                Open();
                e.Handled = true;
            }
        };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: string { Length: > 0 } t })
                box.Text = Path.GetPathRoot(t) == t ? Path.Combine(t, suggest) : t;
        };
        box.TextChanged += (_, _) => Judge();
        Fill(null);
        Judge();
        for (; ; )
        {
            int n = await shell.Ask(title, Ui.Col(Ui.Say("폴더를 고르거나 직접 적어 주세요. 없는 폴더는 새로 만듭니다.", 14, "Sub").At(b: 8), box, list.At(t: 8, b: 8), verdict), ["이 폴더 쓰기", "취소"]);
            if (n != 0)
                return null;
            Judge();
            if (ok)
                return Path.GetFullPath(box.Text.Trim());
            if (box.Parent is Panel p)
                p.Children.Clear();
        }
    }
}
