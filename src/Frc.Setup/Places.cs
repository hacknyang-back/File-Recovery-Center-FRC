#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace HackNyang.Frc.Setup
{
    /// <summary>설치하는 자리. 관리자 권한으로 도는 읽기 도구가 들어 있어 일반 권한으로 고칠 수 없는 Program Files에만 설치한다.</summary>
    static class Places
    {
#if TEST_LAYOUT
        // 시험용 빌드에만 있는 갈래. 실제 설치 파일에는 이 코드가 들어가지 않는다.
        static readonly string Root = Environment.GetEnvironmentVariable("FRC_SETUP_TEST") ?? throw new SetupException("FRC_SETUP_TEST가 없습니다.");
        public static string Dir => Path.Combine(Root, "Program Files", "HackNyang", "Bokgunyang");
        public static string SettingsDir => Path.Combine(Root, "LocalAppData", "HackNyang", "FRC");
        public const bool Test = true;
        public static IRegistration Registration => new Paper(Root);
        sealed class Paper(string root) : IRegistration
        {
            public void Add(string dir, string version, long bytes) { Shortcut.Create(Path.Combine(root, "start.lnk"), Path.Combine(dir, Installer.App), dir); File.WriteAllText(Path.Combine(root, "registered.txt"), $"{version}\n{dir}\n{bytes}"); }
            public void Remove() { File.Delete(Path.Combine(root, "start.lnk")); File.Delete(Path.Combine(root, "registered.txt")); }
        }
#else
        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "HackNyang", "Bokgunyang");
        public static string SettingsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HackNyang", "FRC");

        public const bool Test = false;
        public static IRegistration Registration => new Windows();

        sealed class Windows : IRegistration
        {
            const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\HackNyang.Bokgunyang";
            static string Link => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "복구냥.lnk");

            public void Add(string dir, string version, long bytes)
            {
                Shortcut.Create(Link, Path.Combine(dir, Installer.App), dir);
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var k = hive.CreateSubKey(Key) ?? throw new SetupException("앱 목록에 등록하지 못했습니다.");
                k.SetValue("DisplayName", "복구냥");
                k.SetValue("DisplayVersion", version);
                k.SetValue("Publisher", "HackNyang");
                k.SetValue("DisplayIcon", Path.Combine(dir, Installer.App));
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + Path.Combine(dir, Installer.Uninstaller) + "\"");
                k.SetValue("EstimatedSize", (int)(bytes >> 10), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            public void Remove()
            {
                File.Delete(Link);
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                hive.DeleteSubKeyTree(Key, false);
            }
        }
#endif
    }

    static class Shortcut
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink
        {
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath(IntPtr a, int b, IntPtr c, uint d);
            void GetIDList(out IntPtr p);
            void SetIDList(IntPtr p);
            void GetDescription(IntPtr a, int b);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetWorkingDirectory(IntPtr a, int b);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetArguments(IntPtr a, int b);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetHotkey(out short k);
            void SetHotkey(short k);
            void GetShowCmd(out int c);
            void SetShowCmd(int c);
            void GetIconLocation(IntPtr a, int b, out int c);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint r);
            void Resolve(IntPtr h, uint f);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
        }

        public static void Create(string link, string target, string dir)
        {
            var l = (IShellLinkW)new ShellLink();
            l.SetPath(target);
            l.SetWorkingDirectory(dir);
            l.SetDescription("지운 파일 되찾기");
            ((IPersistFile)l).Save(link, true);
        }
    }
}
