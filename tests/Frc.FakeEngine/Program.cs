// 시험용 가짜 엔진. 멈추기, 죽기, 바깥에 쓰기처럼 진짜 엔진이 드물게 하는 나쁜 행동을 일부러 한다.
using System.Diagnostics;
using System.Runtime.InteropServices;

string what = args.FirstOrDefault() ?? "";
switch (what)
{
    case "ok":
        Console.WriteLine("안녕 " + string.Join("|", args.Skip(1)));
        return 0;
    case "exit":
        return int.Parse(args[1]);
    case "hang":
        Thread.Sleep(Timeout.Infinite);
        return 0;
    case "spin":
        while (true)
        {
        }

    case "crash":
        Marshal.WriteInt32(IntPtr.Zero, 1);
        return 0;
    case "spam":
        var line = new string('x', 1000);
        for (int i = 0; i < int.Parse(args[1]); i++)
            Console.WriteLine(line);
        return 0;
    case "eat":
        var hold = new List<byte[]>();
        while (true)
        {
            var b = new byte[16 << 20];
            Array.Fill(b, (byte)1);
            hold.Add(b);
        }

    case "write":
        File.WriteAllText(args[1], "x");
        Console.WriteLine("썼음");
        return 0;
    case "append":
        using (var f = new FileStream(args[1], FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            f.WriteByte(1);
        }

        return 0;
    case "child":
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false }))
            p!.WaitForExit();
        Console.WriteLine("자식 실행됨");
        return 0;
    case "env":
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            Console.WriteLine(e.Key);
        return 0;
    case "std":
        foreach (int n in new[]
        {
            -10,
            -11,
            -12
        }

        )
            Console.WriteLine(GetFileType(GetStdHandle(n)));
        return 0;
    default:
        return 2;
}

/// <summary>남이 심어 둔 시작 훅을 흉내 낸다. .NET은 DOTNET_STARTUP_HOOKS에 적힌 DLL의 이 함수를 Main보다 먼저 부른다.</summary>
class StartupHook
{
    public static void Initialize() => File.WriteAllText(Environment.GetEnvironmentVariable("FRC_TEST_HOOK")!, "실렸음");
}

partial class Program
{
    [DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int n);
    [DllImport("kernel32.dll")]
    static extern int GetFileType(IntPtr h);
}
