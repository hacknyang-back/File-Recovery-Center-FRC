using HackNyang.Frc.Engines;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application();
        Learn.PracticeFolder? isolated = null;
        if (args.FirstOrDefault() == "--self-test")
        {
            if (args.Length != 2) return 2;
            try { isolated = new Learn.PracticeFolder(args[1]); }
            catch (Exception) { return 2; }
        }
        var settings = isolated is null ? Settings.Load(Settings.DefaultPath) : new Settings();
        Look.Apply(app, settings.Theme);
        var host = new AppHost(new EngineCatalog(Path.Combine(AppContext.BaseDirectory, "engines")), isolated is null ? new DiskLocator() : isolated, isolated is null ? new DeviceCatalog() : isolated, settings, Path.Combine(AppContext.BaseDirectory, "frc-reader.exe"));
        var shell = new Shell(host);
        app.DispatcherUnhandledException += (_, e) =>
        {
            // 화면 하나의 오류로 결과를 잃지 않는다. 무엇이 틀렸는지 종류만 보여 주고 이어 간다.
            if (e.Exception is OutOfMemoryException)
                return;
            e.Handled = true;
            shell.Tell("예상하지 못한 문제가 생겼습니다", "하던 일을 마치지 못했을 수 있습니다. 지금까지 찾은 결과는 작업 폴더에 남아 있습니다.", e.Exception.GetType().Name + ": " + e.Exception.Message);
        };
        if (args is ["--self-test", var folder])
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Startup += async (_, _) => app.Shutdown(await SelfTest.Run(host, shell, folder));
            return app.Run();
        }

        return app.Run(shell);
    }
}
