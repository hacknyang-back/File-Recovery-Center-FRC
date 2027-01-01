using System.Security.Cryptography;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;
using Microsoft.Win32.SafeHandles;

namespace HackNyang.Frc.Lab.Bench;

// Child only. No command-line path or user data. Parent owns the fresh working directory.
static class Interrupt
{
    internal static byte[] Payload()
    {
        byte[] input = new byte[100 * 4096];
        new Random(71117).NextBytes(input);
        return input;
    }

    static void Pause(string stage)
    {
        Console.WriteLine(stage);
        Console.Out.Flush();
        Thread.Sleep(TimeSpan.FromSeconds(45));
        throw new TimeoutException();
    }

    sealed class Progress(string point) : IProgress<SaveProgress>
    {
        public void Report(SaveProgress p)
        {
            if (p.Done.ToString() == point) Pause(point);
        }
    }

    sealed class Observe(string point, string folder) : IDiskLocator
    {
        public JobStore? Db;
        public Place Locate(string path) => new(PlaceKind.Physical, [0], Path.GetFullPath(path), "NTFS");
        public Place Locate(SafeFileHandle handle)
        {
            if (point is "before" or "after" && Db is not null)
            {
                string key = "receipt/1/" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(folder.ToUpperInvariant())));
                if (Db.Get(key)?.Contains("\"Committed\":false") == true &&
                    File.Exists(Path.Combine(folder, "001.txt")) == (point == "after")) Pause(point);
            }
            return new(PlaceKind.Physical, [0], "", "NTFS");
        }
    }

    public static async Task<int> Run(string point)
    {
        string path = Path.GetFullPath(".");
        if (!Path.GetFileName(path).StartsWith("cut-", StringComparison.Ordinal) || Directory.EnumerateFileSystemEntries(path).Any()) return 2;
        var image = Path.Combine(path, "input.img");
        var target = Path.Combine(path, "out");
        using (var f = new FileStream(image, FileMode.CreateNew)) f.Write(Payload());
        File.SetAttributes(image, FileAttributes.ReadOnly);
        var observer = new Observe(point, target);
        using var source = SourceReader.OpenImage(image);
        using var work = new Workspace(new(observer, new NoDevices(), SourceRef.Image(image, null)), Path.Combine(path, "job"));
        observer.Db = work.Store;
        work.Store.Add(Enumerable.Range(1, 100).Select(i => (new Candidate { Engine = Engine.Tsk, Size = 4096, Deleted = true,
            Name = $"{i:000}.txt" }, (IReadOnlyList<Extent>)[new Extent((i - 1) * 4096L, 4096)])));
        var ids = work.Store.Ids(new Filter { DeletedOnly = true });
        var saved = await new Saver(new Extractor(null!, source, work), work).SaveAsync(target, ids, new(Resume: true), new Progress(point), default);
        if (saved.Confirmed != 100) return 3;
        if (point == "report") Pause(point);
        using var output = new SafeRoot(work.Guard, target);
        JobReport.Write(output, JobPlan.ForImage(image, Situation.Deleted, [FileKind.Photo]), work.Store, saved, DateTime.Now, true);
        return 0;
    }
}
