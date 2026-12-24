#nullable enable
global using System.Windows.Media;
global using System.Windows;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using HackNyang.Frc.App;

[assembly: AssemblyTitle("복구냥 설치")]
[assembly: AssemblyCompany("HackNyang")]
[assembly: AssemblyProduct("HackNyang FRC")]
namespace HackNyang.Frc.Setup
{
    /// <summary>
    /// 설치 파일과 제거 프로그램. 설치할 내용(payload.zip)이 안에 들어 있으면 설치, 없으면 제거로 돈다.
    /// 첫 화면은 일반 권한이고, 실제로 쓰고 지우는 일만 관리자 권한으로 다시 띄운 자신이 한다.
    /// 그래서 설치가 끝난 뒤 복구냥은 일반 권한으로 열린다.
    /// </summary>
    static class Program
    {
        [DllImport("kernel32", SetLastError = true)]
        static extern bool SetDefaultDllDirectories(uint flags);
        static string Self => Assembly.GetExecutingAssembly().Location;

        static readonly bool Installing = Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip")is not null;
        static Stream Payload() => Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip")!;
        static string Version => Assembly.GetExecutingAssembly().GetName().Version!.ToString(3);

        [STAThread]
        static int Main(string[] args)
        {
            SetDefaultDllDirectories(0x800); // 받은 폴더에 섞인 DLL을 읽지 않는다. System32에서만 찾는다.
            Directory.SetCurrentDirectory(Environment.SystemDirectory);
            var app = new Application();
            var w = new SetupWindow();
#if TEST_LAYOUT
            w.Left = w.Top = -32000; w.ShowActivated = w.ShowInTaskbar = false; w.WindowStartupLocation = WindowStartupLocation.Manual; // 시험 창은 화면 밖에 둔다.
            if (args.Length == 2 && args[0] == "/shot") { First(w); w.Show(); w.UpdateLayout(); Shot(w, args[1]); return 0; }
#endif
            if (args.Length == 1 && args[0] == "/do")
            {
                w.Loaded += (_, _) => Do(w);
                app.Run(w);
                return w.Ok ? 0 : 1;
            }

            if (args.Length != 0)
                return 2;
            First(w);
            return app.Run(w);
        }

        static void First(SetupWindow w)
        {
            if (!Environment.Is64BitOperatingSystem || Environment.OSVersion.Version.Build < 17763)
            {
                w.Page("이 Windows에는 설치할 수 없습니다", ["64비트 Windows 10(1809) 이상이 필요합니다."], null, ("닫기", w.Close));
                return;
            }

            string drive = Path.GetPathRoot(Places.Dir)!.TrimEnd('\\');
            if (Installing)
            {
                long mb;
                using (var p = Payload())
                    mb = Installer.Needs(p) >> 20;
                var ok = new CheckBox
                {
                    Content = $"되찾을 파일은 {drive} 드라이브에 있지 않았습니다."};
                AutomationProperties.SetAutomationId(ok, "NotHere");
                w.Page("복구냥을 설치합니다", [$"되찾을 파일이 {drive} 드라이브에 있었다면 여기서 멈추세요.", $"설치하면 {drive} 드라이브에 약 {mb}MB를 새로 씁니다. 지운 파일이 있던 자리에 쓰이면 그 파일은 되찾을 수 없습니다. 그럴 때는 이 PC의 사용을 멈추고, 다른 PC에 복구냥을 설치한 다음 이 디스크를 연결해 찾아 주세요.", "USB나 SD카드에서 지운 파일을 찾으려면 그대로 설치해도 됩니다."], new Control[] { ok }, ("설치", () => Again(w)), ("취소", w.Close));
                w.Warn();
                w.Foot($"설치할 곳: {Places.Dir}\n설치를 누르면 Windows가 관리자 권한을 묻습니다. 복구냥은 인터넷에 연결하지 않습니다.");
                w.First!.IsEnabled = false;
                ok.Checked += (_, _) => w.First.IsEnabled = true;
                ok.Unchecked += (_, _) => w.First.IsEnabled = false;
            }
            else
            {
                var also = new CheckBox
                {
                    Content = "설정도 지우기(화면 색, 작업 폴더 위치)"
                };
                w.Page("복구냥을 제거합니다", ["저장한 파일과 작업 폴더는 지우지 않습니다. 작업 폴더를 지우려면 먼저 복구냥의 작업 목록에서 지워 주세요."], new Control[] { also }, ("제거", () =>
                {
                    Again(w, also.IsChecked == true);
                }), ("취소", w.Close));
            }
        }

        static void ForgetSettings()
        {
            try
            {
                File.Delete(Path.Combine(Places.SettingsDir, "settings.json"));
                for (string d = Places.SettingsDir, i = ""; i.Length < 2 && Directory.Exists(d) && Directory.GetFileSystemEntries(d).Length == 0; d = Path.GetDirectoryName(d)!, i += "x")
                    Directory.Delete(d);
            }
            catch (Exception e)when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        /// <summary>관리자 권한으로 자신을 다시 띄우고 끝날 때까지 기다린다.</summary>
        static async void Again(SetupWindow w, bool forget = false)
        {
            w.Hide();
            int code;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Self, "/do") { UseShellExecute = !Places.Test, Verb = Places.Test ? "" : "runas" })!;
                await Task.Run(() => p.WaitForExit());
                code = p.ExitCode;
            }
            catch (Win32Exception e)
            {
                w.Page(Installing ? "설치하지 않았습니다" : "제거하지 않았습니다", [e.NativeErrorCode == 1223 ? "관리자 권한을 허락하지 않아 멈췄습니다. 바뀐 것은 없습니다." : e.Message], null, ("닫기", w.Close));
                w.Show();
                return;
            }

            if (code != 0)
            {
                w.Close();
                return;
            } // 까닭은 관리자 권한 창이 이미 보여 주었다.

            if (!Installing)
            {
                if (forget)
                    ForgetSettings(); // 정말 제거된 뒤에만 설정을 지운다
                w.Page("복구냥을 제거했습니다", ["저장한 파일과 작업 폴더는 그대로 있습니다."], null, ("닫기", w.Close));
                w.Show();
                return;
            }

            bool admin;
            using (var me = WindowsIdentity.GetCurrent())
                admin = new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
            string[] say = ["시작 메뉴에서 복구냥을 찾아 여세요.", "제거하려면 Windows 설정의 앱 목록에서 복구냥을 고르세요."];
            // 관리자 권한으로 연 설치 창에서 복구냥을 열면 복구냥까지 관리자 권한이 된다. 그때는 단추를 보이지 않는다.
            if (admin)
                w.Page("복구냥을 설치했습니다", say, null, ("닫기", w.Close));
            else
                w.Page("복구냥을 설치했습니다", say, null, ("복구냥 열기", () =>
                {
                    Process.Start(new ProcessStartInfo(Path.Combine(Places.Dir, Installer.App)) { UseShellExecute = false, WorkingDirectory = Places.Dir });
                    w.Close();
                }), ("닫기", w.Close));
            w.Show();
        }

        static async void Do(SetupWindow w)
        {
            var bar = new ProgressBar
            {
                Height = 10,
                Maximum = 1,
                IsIndeterminate = !Installing
            };
            AutomationProperties.SetName(bar, "진행");
            w.Page(Installing ? "설치하는 중" : "제거하는 중", ["창을 닫지 말고 기다려 주세요."], new Control[] { bar });
            w.Busy = true;
            string? wrong = null;
            try
            {
                var i = new Installer(Places.Dir, Places.Registration);
                if (Installing)
                {
                    double shown = 0;
                    await Task.Run(() =>
                    {
                        using var p = Payload();
                        i.Install(p, Version, v =>
                        {
                            if (v - shown < 0.01 && v < 1)
                                return;
                            shown = v;
                            w.Dispatcher.BeginInvoke(new Action(() => bar.Value = v));
                        });
                    });
                }
                else
                {
                    if (!string.Equals(Path.GetDirectoryName(Self), Places.Dir, StringComparison.OrdinalIgnoreCase))
                        throw new SetupException("설치한 폴더에서 실행해 주세요.");
                    await Task.Run(() => i.Uninstall(Self));
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Installer.LeftOver(Self)) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory });
                }
            }
            catch (Exception e)when (e is SetupException or IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException or COMException)
            {
                wrong = e.Message;
            }

            w.Busy = false;
            w.Ok = wrong is null;
            if (wrong is null || Places.Test)
            {
                if (wrong is not null)
                    File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Places.Dir)))!, "error.txt"), wrong);
                w.Close();
                return;
            }

            w.Page(Installing ? "설치하지 못했습니다" : "제거하지 못했습니다", [wrong], null, ("닫기", w.Close));
        }
#if TEST_LAYOUT
        static void Shot(Window w, string path) { var v = (FrameworkElement)VisualTreeHelper.GetChild(w, 0); var b = new RenderTargetBitmap((int)(v.ActualWidth * 1.5), (int)(v.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32); b.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(path); e.Save(f); }
#endif
    }

    sealed class SetupWindow : Window
    {
        static Brush B(string c)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
            b.Freeze();
            return b;
        }

        static readonly bool Plain = SystemParameters.HighContrast;
        static readonly Brush Ink = Plain ? SystemColors.WindowTextBrush : B("#14333A"), Sub = Plain ? SystemColors.WindowTextBrush : B("#4B6067"), Accent = Plain ? SystemColors.HighlightBrush : B("#17786C"), Paper = Plain ? SystemColors.WindowBrush : B("#F3F6F6"), Note = Plain ? SystemColors.WindowBrush : B("#E1F0ED"), Alert = Plain ? SystemColors.WindowTextBrush : B("#A84B00");
        readonly StackPanel _body = new()
        {
            Margin = new Thickness(32, 28, 32, 0)
        };
        readonly StackPanel _acts = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(32, 16, 32, 24)
        };
        public Button? First { get; private set; }
        public bool Busy { get; set; }
        public bool Ok { get; set; }

        public SetupWindow()
        {
            Title = "복구냥";
            Width = 640;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.CanMinimize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Paper;
            Foreground = Ink;
            FontFamily = new FontFamily("Malgun Gothic, Segoe UI");
            FontSize = 15;
            UseLayoutRounding = true;
            Icon = new DrawingIcon().Make();
            var d = new DockPanel();
            DockPanel.SetDock(_acts, Dock.Bottom);
            d.Children.Add(_acts);
            d.Children.Add(_body);
            Content = new Border
            {
                Background = Paper,
                Child = d
            };
            Closing += (_, e) => e.Cancel = Busy;
        }

        public void Page(string title, string[] lines, Control[]? extra, params (string Text, Action Do)[] acts)
        {
            _body.Children.Clear();
            _acts.Children.Clear();
            First = null;
            var head = new DockPanel
            {
                Margin = new Thickness(0, 0, 0, 14)
            };
            var cat = new Image
            {
                Source = Mascot.Image,
                Width = 64,
                Height = 64,
                Margin = new Thickness(0, 0, 16, 0)
            };
            head.Children.Add(cat);
            var t = new TextBlock
            {
                Text = title,
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level1);
            head.Children.Add(t);
            _body.Children.Add(head);
            foreach (string l in lines)
                _body.Children.Add(new TextBlock { Text = l, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10), LineHeight = 23 });
            foreach (var c in extra ?? [])
            {
                c.Margin = new Thickness(0, 6, 0, 12);
                c.VerticalContentAlignment = VerticalAlignment.Center;
                c.FontSize = 15;
                _body.Children.Add(c);
            }

            foreach (var(text, act)in acts)
            {
                bool main = First is null && acts.Length > 0 && text is not ("닫기" or "취소");
                var b = new Button
                {
                    Content = text,
                    MinWidth = 96,
                    MinHeight = 38,
                    Padding = new Thickness(18, 6, 18, 6),
                    Margin = new Thickness(10, 0, 0, 0),
                    FontSize = 15,
                    IsDefault = main || acts.Length == 1,
                    IsCancel = text is "닫기" or "취소"
                };
                if (main && !Plain)
                {
                    b.Background = Accent;
                    b.Foreground = Brushes.White;
                    b.BorderBrush = Accent;
                    b.FontWeight = FontWeights.Bold;
                    b.IsEnabledChanged += (_, _) => b.Foreground = b.IsEnabled ? Brushes.White : Sub;
                }

                b.Click += (_, _) => act();
                if (main)
                    First = b;
                _acts.Children.Add(b);
            }
        }

        /// <summary>첫 두 줄(덮어쓰기 안내)을 눈에 띄는 상자로 묶는다.</summary>
        public void Warn()
        {
            var a = (TextBlock)_body.Children[1];
            var b = (TextBlock)_body.Children[2];
            _body.Children.Remove(a);
            _body.Children.Remove(b);
            a.FontWeight = FontWeights.Bold;
            a.FontSize = 17;
            a.Foreground = Alert;
            b.Margin = new Thickness(0);
            var s = new StackPanel();
            s.Children.Add(a);
            s.Children.Add(b);
            _body.Children.Insert(1, new Border { Background = Note, BorderBrush = Alert, BorderThickness = new Thickness(5, 0, 0, 0), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 0, 14), Child = s });
        }

        public void Foot(string text) => _body.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = Sub, TextWrapping = TextWrapping.Wrap, LineHeight = 20 });
        sealed class DrawingIcon
        {
            public ImageSource Make()
            {
                var v = new DrawingVisual();
                using (var c = v.RenderOpen())
                    c.DrawImage(Mascot.Image, new Rect(0, 0, 64, 64));
                var b = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
                b.Render(v);
                b.Freeze();
                return b;
            }
        }
    }
}
