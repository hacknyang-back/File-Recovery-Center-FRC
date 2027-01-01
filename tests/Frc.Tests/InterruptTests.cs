using HackNyang.Frc.Jobs;
using HackNyang.Frc.Lab.Bench;
using HackNyang.Frc.Store;
using System.Diagnostics;

namespace HackNyang.Frc.Tests;

public class InterruptTests
{
    [Theory]
    [InlineData("control")]
    [InlineData("1")]
    [InlineData("50")]
    [InlineData("99")]
    [InlineData("before")]
    [InlineData("after")]
    [InlineData("report")]
    public async Task Interrupted_copies_match_control(string point)
    {
        using var t = new Temp();
        var dir = Directory.CreateDirectory(t["cut-" + point]).FullName;
        var image = Path.Combine(dir, "input.img");
        var folder = Path.Combine(dir, "out");
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "frc-lab.exe"), ["interrupt", point])
        {
            WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        })!;
        try
        {
            if (point != "control")
            {
                Assert.Equal(point, await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(40)));
                p.Kill();
            }
            await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
            if (point == "control") Assert.Equal(0, p.ExitCode);
        }
        finally
        {
            if (!p.HasExited) p.Kill();
        }
        var data = Interrupt.Payload();
        Assert.Equal(data, File.ReadAllBytes(image));
        using var input = SourceReader.OpenImage(image);
        using var ws = Lab.Workspace(image, Path.Combine(dir, "job"));
        var ids = ws.Store.Ids(new Filter { DeletedOnly = true });
        var result = await new Saver(new Extractor(null!, input, ws), ws).SaveAsync(folder, ids, new(Resume: true), null, default);
        Assert.Equal(100, result.Confirmed);
        Assert.Equal(100, Directory.EnumerateFiles(folder, "*.txt").Count());
        for (int i = 0; i < 100; i++)
            Assert.Equal(data[(i * 4096)..((i + 1) * 4096)], File.ReadAllBytes(Path.Combine(folder, $"{i + 1:000}.txt")));
        using var root = new Safety.SafeRoot(ws.Guard, folder);
        var report = JobReport.Write(root, JobPlan.ForImage(image, Situation.Deleted, [FileKind.Photo]), ws.Store, result, DateTime.Now, true);
        Assert.True(File.Exists(report.Html));
    }
}
