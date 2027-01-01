using HackNyang.Frc.Jobs;
using HackNyang.Frc.Lab.Bench;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Store;
using System.Text;

namespace HackNyang.Frc.Tests;

// New synthetic layout. The historical December images are not bundled with this repository.
public class FragmentTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [EngineTheory]
    [InlineData(151)]
    public async Task UniqueCarvedBytes(int seed)
    {
        using var t = new Temp();
        var clips = Making.Clips(Lab.Engines.Ffmpeg, t["clips"]);
        var scene = Corpus.Make(seed, t["image"], clips);
        await using var job = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), new FakeDevices(),
            t["work"], JobPlan.ForImage(scene.Image, Situation.Formatted, Enum.GetValues<FileKind>()));
        Assert.True((await job.QuickAsync()).Done);
        Assert.Equal(Engines.CarveEnd.Completed, (await job.DeepAsync(Enum.GetValues<FileKind>())).End);
        var ids = job.Store.Ids(new Filter { DeletedOnly = true });
        var seen = new Dictionary<(long, string), string>();
        foreach (var c in job.Store.Many(ids).Where(c => c.Carved && c.Size > 0))
        {
            var copy = await job.Extractor.CopyAsync(c, Stream.Null, null, default);
            var key = (c.Start, copy.Sha256);
            var label = $"{c.Engine} {c.Name} {c.Size}";
            Assert.True(seen.TryAdd(key, label), $"{seen[key]} + {label}");
        }
        Assert.NotEmpty(seen);
    }

    [EngineTheory]
    [InlineData(ForgeFs.Fat32, false)]
    [InlineData(ForgeFs.ExFat, false)]
    [InlineData(ForgeFs.Fat32, true)]
    [InlineData(ForgeFs.ExFat, true)]
    public async Task Forty_four(ForgeFs fs, bool overwrite)
    {
        using var t = new Temp();
        var clips = Making.Clips(Lab.Engines.Ffmpeg, t["clips"]);
        var truth = new List<(string Name, string Sha, bool Lost)>();
        string path = t["synthetic.img"];
        using (var forge = new ImageForge(path, fs, 256L << 20, 2048))
        {
            for (int i = 0; i < 44; i++)
            {
                (string ext, byte[] content) = i switch
                {
                    < 24 => ("jpg", Samples.Jpeg(1083 + i)),
                    < 30 => ("mp4", clips[i - 24]),
                    < 36 => ("png", Samples.Png(906 + i)),
                    < 40 => ("txt", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat($"여행 {i}일째\n", 600)))),
                    _ => ("bin", Samples.Bytes(38000, i))
                };
                // This generator represents each exFAT subdirectory as a single cluster.
                string dir = fs == ForgeFs.ExFat ? $"여름{i / 11}" : "여름";
                string file = $@"{dir}\여행{i:000}.{ext}";
                forge.Write(file, content, overwrite ? 1 : 2 + i % 4, 1 + i % 5);
                var runs = forge.Where(file, content.Length);
                Assert.Equal(content.Length, runs.Sum(r => r.Length));
                truth.Add((file, Lab.Sha(content), overwrite && i < 25));
            }
            foreach (var (name, _, lost) in truth)
            {
                forge.Delete(name);
                if (lost) forge.Overwrite(name, new byte[2048]);
            }
            forge.Save();
        }
        Assert.Equal(44, truth.Select(f => f.Sha).Distinct().Count());
        File.SetAttributes(path, FileAttributes.ReadOnly);
        string Hash()
        {
            using var file = File.OpenRead(path);
            return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(file));
        }
        string original = Hash();
        await using var job = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), new FakeDevices(),
            t["work"], JobPlan.ForImage(path, Situation.Deleted, Enum.GetValues<FileKind>()));
        Assert.True((await job.QuickAsync()).Done);
        Assert.Equal(Engines.CarveEnd.Completed, (await job.DeepAsync(Enum.GetValues<FileKind>())).End);
        var ids = job.Store.Ids(new Filter { DeletedOnly = true });
        await job.CheckFullyAsync(ids, null, default);
        var quick = new HashSet<string>();
        var deep = new HashSet<string>();
        foreach (var c in job.Store.Many(ids))
        {
            var copy = await job.Extractor.CopyAsync(c, Stream.Null, null, default);
            if (copy.Complete) (c.Carved ? deep : quick).Add(copy.Sha256);
        }
        Assert.Equal(original, Hash());
        int Count(IEnumerable<string> hashes) => truth.Count(f => hashes.Contains(f.Sha));
        int both = Count(quick.Union(deep));
        output.WriteLine($"44 {fs} overwrite={overwrite} sha={original} quick={Count(quick)} deep={Count(deep)} total={both} lost={truth.Count(f => f.Lost)}");
        Assert.DoesNotContain(truth.Where(f => f.Lost), f => quick.Contains(f.Sha) || deep.Contains(f.Sha));
        if (overwrite) Assert.Equal(19, both);
        else Assert.True(both > 0);
    }
}
