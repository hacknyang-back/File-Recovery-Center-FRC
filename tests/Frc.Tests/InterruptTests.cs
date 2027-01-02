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
    [InlineData("report-shm")]
    [InlineData("report-wal")]
    [InlineData("report-header")]
    public async Task Interrupted_copies_match_control(string point)
    {
        using var t = new Temp();
        var dir = Directory.CreateDirectory(t["cut-" + point]).FullName;
        var image = Path.Combine(dir, "input.img");
        var folder = Path.Combine(dir, "out");
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "frc-lab.exe"), ["interrupt", point.StartsWith("report-", StringComparison.Ordinal) ? "report" : point])
        {
            WorkingDirectory = dir, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
        })!;
        try
        {
            if (point != "control")
            {
                Assert.Equal(point.StartsWith("report-", StringComparison.Ordinal) ? "report" : point, await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(40)));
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
        // Simulate a briefly retained Windows handle on the WAL index after the child exited.
        FileStream HoldIndex()
        {
            for (int i = 0; ; i++)
            {
                try { return File.Open(Path.Combine(dir, "job", "job.db-shm"), FileMode.Open, FileAccess.Read, FileShare.None); }
                catch (IOException e) when (i < 50 && (e.HResult & 0xffff) == 32) { Thread.Sleep(20); }
            }
        }
        FileStream LockWal()
        {
            var f = File.Open(Path.Combine(dir, "job", point == "report-header" ? "job.db" : "job.db-wal"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            f.Lock(0, 32);
            return f;
        }
        using var held = point switch { "report-shm" => HoldIndex(), "report-wal" or "report-header" => LockWal(), _ => null };
        var release = held is null ? Task.CompletedTask : Task.Run(async () => { await Task.Delay(point == "report-shm" ? 350 : 1900); held.Dispose(); });
        using var ws = Lab.Workspace(image, Path.Combine(dir, "job"));
        await release;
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
