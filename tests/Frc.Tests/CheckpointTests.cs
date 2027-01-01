using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;
using System.Runtime.InteropServices;

namespace HackNyang.Frc.Tests;

public class CheckpointTests
{
    sealed class Cancel(CancellationTokenSource stop) : IProgress<ImageProgress>
    {
        public void Report(ImageProgress p)
        {
            if (p.Done >= 1 << 20) stop.Cancel();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_verified_image_prefix_can_resume(bool replace)
    {
        using var t = new Temp();
        var image = t["input.img"];
        var data = Samples.Bytes(3 << 20, 47);
        File.WriteAllBytes(image, data);
        File.SetAttributes(image, FileAttributes.ReadOnly);
        using var stop = new CancellationTokenSource();
        using (var ws = Lab.Workspace(image, t["work"]))
        using (var source = SourceReader.OpenImage(image))
        {
            var result = await Imager.CopyAsync(new BlockWalk(source), ws, new Cancel(stop), stop.Token, 0);
            Assert.Equal(ImageEnd.Cancelled, result.End);
            Assert.Null(ws.Store.Get("image_sha256"));
            Assert.False(File.Exists(ws.Full(Imager.FileName)));
        }
        if (replace)
        {
            File.SetAttributes(image, FileAttributes.Normal);
            data[^1] ^= 1;
            File.WriteAllBytes(image, data);
            File.SetAttributes(image, FileAttributes.ReadOnly);
        }
        using var again = Lab.Workspace(image, t["work"]);
        using var reader = SourceReader.OpenImage(image);
        Task<ImageResult> Run() => Imager.CopyAsync(new BlockWalk(reader), again, null, default, 0);
        if (replace) await Assert.ThrowsAsync<IOException>(Run);
        else
        {
            var result = await Run();
            Assert.Equal(ImageEnd.Completed, result.End);
            Assert.Equal("1048576", again.Store.Get("image_resumed"));
            Assert.Equal(data, File.ReadAllBytes(again.Full(Imager.FileName)));
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLinkW(string target, string source, IntPtr reserved);

    [Fact]
    public async Task Existing_links_are_never_scratch_files()
    {
        using var t = new Temp();
        var image = t["source.img"];
        var data = Samples.Bytes(4096, 72);
        File.WriteAllBytes(image, data);
        File.SetAttributes(image, FileAttributes.ReadOnly);
        using var src = SourceReader.OpenImage(image);
        using var ws = Lab.Workspace(image, t["work"]);
        Assert.Equal(Deny.SourceFile, ws.Guard.Check(image.ToUpperInvariant()).Deny);
        var c = new Candidate { Name = "CON.txt", Engine = Engine.Tsk, Size = 1024, Deleted = true };
        ws.Store.Add([(c, [new Extent(512, c.Size)])]);
        string occupied = Path.Combine(ws.Root.Folder(@"stage\0000"), c.Id + ".dat");
        Assert.True(CreateHardLinkW(occupied, image, IntPtr.Zero));
        Assert.Throws<IOException>(() => ws.Root.RequirePrivateFile(Path.GetRelativePath(ws.Path, occupied)));
        var x = await new Extractor(null!, src, ws).StageAsync(c, null, default);
        Assert.NotEqual(occupied, x.Path);
        Assert.Equal(data, File.ReadAllBytes(occupied));
        Assert.Equal(data, File.ReadAllBytes(image));
    }
}
