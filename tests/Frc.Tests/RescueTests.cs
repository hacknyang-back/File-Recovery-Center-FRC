using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using HackNyang.Frc.Carve;
using HackNyang.Frc.Check;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Lab.Bench;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

public class RescueTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Previous_revision_warning_survives_late_pass(bool linkFirst)
    {
        using var t = new Temp();
        using var db = new JobStore(t["test.db"]);
        var longer = new Candidate { Name = "방학.pdf", Engine = Engine.Tsk, Start = 512, Size = 8192, Deleted = true };
        var shorter = new Candidate { Name = "f123.pdf", Engine = Engine.PhotoRec, Start = 512, Size = 5230, Deleted = true };
        db.Add([(longer, []), (shorter, [])]);
        if (linkFirst) db.LinkByStart();
        db.SetCheck(shorter.Id, CheckState.FullPassed, "본문을 읽었습니다.", "PDF", null, true);
        if (!linkFirst) db.LinkByStart();
        var result = db.Find(shorter.Id)!;
        Assert.Equal(Shown.Unknown, result.Shown);
        Assert.Contains("이전 판", result.Reason);
        Assert.Contains("본문", result.Reason);
    }

    [Theory]
    [InlineData(1, true, Engine.PhotoRec)]
    [InlineData(2, false, Engine.Structure)]
    [InlineData(0, true, Engine.Structure)]
    [InlineData(0, false, Engine.PhotoRec)]
    public void Pdf_boundary_warning_is_order_independent(int extra, bool linkFirst, Engine engine)
    {
        using var t = new Temp();
        using var db = new JobStore(t["boundary.db"]);
        var entry = new Candidate { Name = "file.pdf", Engine = Engine.Tsk, Start = 512, Size = 2048, Deleted = true };
        var hit = new Candidate { Name = "hit.pdf", Engine = engine, Start = 512, Size = 2048 + extra, Deleted = true };
        db.Add([(entry, []), (hit, [])]);
        if (linkFirst) db.LinkByStart();
        db.SetCheck(hit.Id, CheckState.FullPassed, "본문 확인", "PDF", null, true);
        if (!linkFirst) db.LinkByStart();
        var result = db.Find(hit.Id)!;
        Assert.Equal(hit.Size, result.Size);
        Assert.Equal(extra == 0 ? Shown.Passed : Shown.Unknown, result.Shown);
        if (extra != 0) Assert.Contains("줄바꿈", result.Reason);
        Assert.Contains("본문 확인", result.Reason);
        db.LinkByStart();
        Assert.Equal(result.Reason, db.Find(hit.Id)!.Reason);
    }

    [Theory]
    [InlineData("intact")]
    [InlineData("bad")]
    [InlineData("unread")]
    [InlineData("live")]
    public async Task Two_piece_png_requires_whole_evidence(string mode)
    {
        using var t = new Temp();
        var truth = Samples.Png(106, 120, 90);
        const int start = 1024, split = 8192, gap = 1536;
        var data = new byte[truth.Length + start + gap + 512];
        truth[..split].CopyTo(data, start);
        truth[split..].CopyTo(data, start + split + gap);
        if (mode == "bad") data[start + split + gap + 21] ^= 1;
        File.WriteAllBytes(t["sample.img"], data);
        File.SetAttributes(t["sample.img"], FileAttributes.ReadOnly);
        using var src = SourceReader.OpenImage(t["sample.img"]);
        using var ws = Lab.Workspace(src.Path, t["job"]);
        var c = new Candidate { Name = "사진.png", Engine = Engine.Tsk, Start = start, Size = truth.Length, Deleted = true };
        ws.Store.Add([(c, [new Extent(start, truth.Length)])]);
        var x = new Extractor(null!, src, ws);
        var firstTail = new Extent(start + split + gap, 1);
        if (mode == "live") ws.Store.AddLive([firstTail]);
        var scan = new FollowUp(src, ws, new Checker(null!, x, ws));
        await scan.RunAsync([FileKind.Photo], null, default, mode == "unread" ? [firstTail] : []);
        var candidates = ws.Store.Many(ws.Store.Ids(new Filter { DeletedOnly = true }));
        Assert.Contains(candidates, row => row.Id == c.Id);
        var valid = candidates.Where(row => row.Sha256 == Lab.Sha(truth));
        if (mode == "intact")
        {
            var added = Assert.Single(valid);
            Assert.Equal(2, ws.Store.Extents(added.Id).Count);
            Assert.Equal(truth, await Lab.Read(x, added));
        }
        else Assert.Empty(valid);
    }

    [Theory]
    [InlineData("\n", true, false)]
    [InlineData("\r\n", true, false)]
    [InlineData("\n", false, false)]
    [InlineData("\r\n", false, false)]
    [InlineData("\n", true, true)]
    public async Task Repeating_slack_has_two_possible_pdf_lengths(string newline, bool repeated, bool directory)
    {
        using var t = new Temp();
        var body = Samples.Pdf()[..^1];
        byte[] longer = [.. body, .. System.Text.Encoding.ASCII.GetBytes(newline)];
        var tail = System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(newline + "room 15", 40)));
        var disk = new byte[1024 + longer.Length + 512];
        longer.CopyTo(disk, 1024);
        if (repeated) tail.CopyTo(disk, 1024 + body.Length);
        File.WriteAllBytes(t["pdf.img"], disk);
        File.SetAttributes(t["pdf.img"], FileAttributes.ReadOnly);
        using var src = SourceReader.OpenImage(t["pdf.img"]);
        using var ws = Lab.Workspace(src.Path, t["job"]);
        var old = new Candidate { Name = "f.pdf", Engine = Engine.PhotoRec, Start = 1024, Size = longer.Length, Deleted = true };
        ws.Store.Add([(old, [new Extent(1024, longer.Length)])]);
        if (directory)
            ws.Store.Add([(new Candidate { Name = "proof.pdf", Engine = Engine.Tsk, Start = 1024, Size = longer.Length, Deleted = true }, [new Extent(1024, longer.Length)])]);
        var x = new Extractor(null!, src, ws);
        ws.Store.Set("pdf_review", "1");
        ws.Store.SetCheck(old.Id, CheckState.FullPassed, "PDF", "PDF", null, false, pdfLine: true);
        await new FollowUp(src, ws, new Checker(null!, x, ws)).RunAsync([FileKind.Document], null, default, []);
        if (repeated && !directory) Assert.Contains("반복", ws.Store.Find(old.Id)!.Reason);
        ws.Store.SetCheck(old.Id, CheckState.FullPassed, "PDF", "PDF", null, false, pdfLine: true);
        var found = ws.Store.Many(ws.Store.Ids(new Filter { DeletedOnly = true })).Where(c => c.Carved).ToArray();
        if (!repeated || directory) Assert.Equal(Shown.Passed, Assert.Single(found).Shown);
        else
        {
            Assert.Equal(2, found.Length);
            Assert.Contains(found, c => c.Id == old.Id && c.Size == longer.Length);
            Assert.Contains(found, c => c.Sha256 == Lab.Sha(body));
            Assert.All(found, c => Assert.NotEqual(Shown.Passed, c.Shown));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Interrupted_pdf_tail_review_keeps_the_saved_warning(bool line)
    {
        using var t = new Temp();
        byte[] bytes = line ? Samples.Pdf() : Samples.Pdf()[..^1];
        var disk = new byte[1024 + bytes.Length + 512];
        bytes.CopyTo(disk, 1024);
        File.WriteAllBytes(t["disk.img"], disk);
        File.SetAttributes(t["disk.img"], FileAttributes.ReadOnly);
        using var src = SourceReader.OpenImage(t["disk.img"]);
        using var ws = Lab.Workspace(src.Path, t["job"]);
        var c = new Candidate { Name = "f.pdf", Engine = Engine.PhotoRec, Start = 1024, Size = bytes.Length, Deleted = true };
        ws.Store.Set("pdf_review", "1");
        ws.Store.Add([(c, [new Extent(c.Start, c.Size)])]);
        var x = new Extractor(null!, src, ws);
        var checker = new Checker(null!, x, ws);
        await checker.CheckAsync(c, true, null, default);
        var before = ws.Store.Find(c.Id)!;
        Assert.Equal(line ? Shown.Unknown : Shown.Passed, before.Shown);
        var saved = await new Saver(x, ws).SaveAsync(t["out"], [c.Id], new(), null, default);
        Assert.Equal(before.Shown, Assert.Single(saved.Items).State);
        await new FollowUp(src, ws, checker).RunAsync([FileKind.Document], null, default, []);
        Assert.Equal(Shown.Passed, ws.Store.Find(c.Id)!.Shown);
        await checker.CheckAsync(c, true, null, default);
        Assert.Equal(Shown.Passed, ws.Store.Find(c.Id)!.Shown);
    }

    [EngineFact]
    public void Used_palette_loss_with_trailing_padding()
    {
        using var t = new Temp();
        var clips = Making.Clips(Lab.Engines.Ffmpeg, t["clips"]);
        var scene = Corpus.Make(34, t.Path, clips);
        var damaged = Assert.Single(scene.Files, f => f.Ext == "gif" && !f.Whole && f.Start == 3144192);
        byte[] bytes = File.ReadAllBytes(scene.Image).AsSpan((int)damaged.Start, (int)damaged.Size).ToArray();
        Assert.Equal(-1, bytes.AsSpan(1024, 512).IndexOfAnyExcept((byte)0));
        Assert.NotEqual(CheckState.FullPassed, GifCheck.Run(bytes).State);
    }

    [Fact]
    public void Used_palette_sector_wiped_inside_animation()
    {
        // Two 1x1 frames with different 256-entry palettes. The pixel references index 100.
        byte[] Frame(int seed) => [44,0,0,0,0,1,0,1,0,135, .. Samples.Bytes(768,seed),8,4,0,201,4,4,0];
        byte[] bytes = [.. "GIF89a"u8,1,0,1,0,0,0,0, .. Frame(42), .. Frame(77), 59];
        Assert.Equal(CheckState.FullPassed, GifCheck.Run(bytes).State);
        bytes.AsSpan(1024,512).Clear();
        var result = GifCheck.Run(bytes);
        Assert.NotEqual(CheckState.FullPassed, result.State);
        Assert.Contains("색표", result.Reason);
        // A single referenced black entry followed by unused padding is legitimate.
        bytes.AsSpan(1536, 13 + Frame(42).Length + 10 + 768 - 1536).Clear();
        Assert.Equal(CheckState.FullPassed, GifCheck.Run(bytes).State);
    }

    [Fact]
    public async Task Opaque_jpeg_application_data_does_not_get_a_whole_file_label()
    {
        using var t = new Temp();
        byte[] photo = Samples.Jpeg(17);
        byte[] data = [255,216,255,228,8,2, .. Samples.Bytes(2048,13), .. photo[2..]];
        Samples.Bytes(512,14).CopyTo(data,512);
        File.WriteAllBytes(t["photo.img"], data);
        File.SetAttributes(t["photo.img"], FileAttributes.ReadOnly);
        using var src = SourceReader.OpenImage(t["photo.img"]);
        using var ws = Lab.Workspace(src.Path, t["job"]);
        var c = new Candidate { Name = "여행.jpg", Engine = Engine.Tsk, Size = data.Length, Start = 0, Deleted = true };
        ws.Store.Add([(c, [new Extent(0, data.Length)])]);
        var x = new Extractor(null!, src, ws);
        var check = await new Checker(null!, x, ws).CheckAsync(c, true, null, default);
        var saved = ws.Store.Find(c.Id)!;
        Assert.Contains("제조사", check.Reason);
        Assert.Equal(CheckState.FullPassed, check.State);
        Assert.Equal("사진만 판독", saved.DisplayLabel);
        var result = await new Saver(x, ws).SaveAsync(t["out"], [c.Id], new(), null, default);
        Assert.Equal("사진만 판독", Assert.Single(result.Items).DisplayLabel);
        Assert.Contains("직접 확인할 사본 1개", JobReport.Share(result));
        Assert.Equal(0, result.Saved(Shown.Passed));
        Assert.Equal(1, result.PhotosOnly);
        Assert.Equal((0L, 0L, 0L, 1L), ws.Store.DisplayCounts(true));
        Assert.Equal(c.Id, Assert.Single(ws.Store.Ids(new Filter { Shown = Shown.Passed, PhotoOnly = true })));
        Assert.Empty(ws.Store.Ids(new Filter { Shown = Shown.Passed, PhotoOnly = false }));
        Assert.Equal(1, result.Confirmed);
        Assert.Equal(CheckState.FullPassed, Checker.Content(".jpg", photo, default).State);
    }

    [EngineFact]
    public async Task Share_only_identical_decoded_images_in_one_job()
    {
        using var t = new Temp();
        var a = Samples.Jpeg(17, 100, 100);
        var b = Samples.Jpeg(18, 100, 100);
        File.WriteAllBytes(t["photos.img"], [.. a, .. a, .. b]);
        File.SetAttributes(t["photos.img"], FileAttributes.ReadOnly);
        await using var job = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0,p)),
            new FakeDevices(), t["work"], JobPlan.ForImage(t["photos.img"], Situation.Deleted, [FileKind.Photo]));
        var rows = Enumerable.Range(0,3).Select(i => new Candidate { Name = "same.jpg", Kind = FileKind.Photo,
            Engine = Engine.Tsk, Start = i*a.Length, Size = i==2 ? b.Length : a.Length, Deleted = true, State = CheckState.CannotCheck }).ToList();
        foreach (var row in rows) job.Store.Add([(row, [new Extent(row.Start, row.Size)])]);
        var first = await job.Thumbs.GetAsync(rows[0], 90, 0, 1, default);
        Assert.NotNull(first);
        Assert.Same(first, await job.Thumbs.GetAsync(rows[1], 90, 0, 1, default));
        Assert.NotSame(first, await job.Thumbs.GetAsync(rows[2], 90, 0, 1, default));
        Assert.NotSame(first, await job.Thumbs.GetAsync(rows[1], 50, 0, 1, default));
    }

    [Theory]
    [InlineData("intact")]
    [InlineData("bad")]
    [InlineData("live")]
    [InlineData("unread")]
    public async Task Multiple_gaps_require_verified_png_data(string mode)
    {
        using var t = new Temp();
        var png = Samples.Png(83, 140, 128);
        int[] splits = [0, 2048, 10240, 13312, png.Length];
        int[] gaps = [0, 1024, 512, 2048];
        var data = new byte[png.Length + 8192];
        var runs = new List<Extent>();
        int pos = 512;
        for (int i = 0; i < gaps.Length; i++)
        {
            pos += gaps[i];
            int length = splits[i+1] - splits[i];
            runs.Add(new Extent(pos, length));
            png.AsSpan(splits[i], length).CopyTo(data.AsSpan(pos));
            pos += length;
        }
        if (mode == "bad") data[(int)runs[2].Start+1] ^= 1;
        File.WriteAllBytes(t["parts.img"], data);
        File.SetAttributes(t["parts.img"], FileAttributes.ReadOnly);
        using var src = SourceReader.OpenImage(t["parts.img"]);
        using var ws = Lab.Workspace(src.Path, t["work"]);
        var row = new Candidate { Name = "parts.png", Engine = Engine.Tsk, Start = 512, Size = png.Length, Deleted = true };
        ws.Store.Add([(row, [new Extent(512,png.Length)])]);
        if (mode == "live") ws.Store.AddLive([runs[2]]);
        var x = new Extractor(null!, src, ws);
        var follow = new FollowUp(src, ws, new Checker(null!, x, ws));
        await follow.RunAsync([FileKind.Photo], null, default, mode == "unread" ? [runs[3]] : []);
        var added = ws.Store.Many(ws.Store.Ids(new Filter { DeletedOnly = true })).Where(c => c.Engine == Engine.Structure);
        if (mode != "intact") Assert.Empty(added);
        else
        {
            var item = Assert.Single(added);
            Assert.Equal(runs, ws.Store.Extents(item.Id));
            Assert.Equal(png, await Lab.Read(x, item));
        }
    }

    [Fact]
    public void Windows_file_identity_layout()
    {
        Assert.Equal(52, System.Runtime.InteropServices.Marshal.SizeOf<Native.Win32.ByHandleInfo>());
        using var t = new Temp();
        using var stream = File.Create(t["identity"]);
        Assert.True(Native.Win32.GetFileInformationByHandle(stream.SafeFileHandle, out var info));
        Assert.Equal(1u, info.Links);
        Assert.NotEqual(0u, info.IndexLow | info.IndexHigh);
    }

    [Fact]
    public async Task Pending_receipt_requires_same_identity_and_bytes()
    {
        using var t = new Temp();
        string image = t["disk.img"];
        File.WriteAllBytes(image, Samples.Bytes(65536, 17));
        using var src = SourceReader.OpenImage(image);
        using var ws = Lab.Workspace(image, t["job"]);
        var c = new Candidate { Name = "복구.txt", Engine = Engine.Tsk, Size = 2048, Deleted = true };
        ws.Store.Add([(c, [new Extent(512, c.Size)])]);
        var saver = new Saver(new Extractor(null!, src, ws), ws);
        AuditTests.Refuse(ws.Path, "CREATE TRIGGER stop_note BEFORE UPDATE OF saved ON candidate BEGIN SELECT RAISE(FAIL, 'stop'); END");
        var first = await saver.SaveAsync(t["out"], [c.Id], new(), null, default);
        Assert.Equal(1, first.Confirmed);
        Assert.NotNull(first.Message);
        AuditTests.Refuse(ws.Path, "DROP TRIGGER stop_note");
        var next = await saver.SaveAsync(t["out"], [c.Id], new(), null, default);
        Assert.Equal(first.Items[0].Relative, next.Items[0].Relative);
        Assert.Single(Directory.GetFiles(t["out"]));
        string path = Path.Combine(t["out"], next.Items[0].Relative!);
        var different = Samples.Bytes(2048, 24);
        File.WriteAllBytes(path, different);
        var last = await saver.SaveAsync(t["out"], [c.Id], new(Resume:true), null, default);
        Assert.Equal(1, last.Confirmed);
        Assert.NotEqual(first.Items[0].Relative, last.Items[0].Relative);
        Assert.Equal(different, File.ReadAllBytes(path));
        Assert.Equal(2, Directory.GetFiles(t["out"]).Length);
    }

    [Fact]
    public async Task Isolated_page_renderer()
    {
        if (!Media.PageRenderer.Available) return; // development build without optional SDK
        using var t = new Temp();
        string f = t["disk.img"];
        var pdf = Samples.Pdf(2);
        File.WriteAllBytes(f, pdf);
        var locator = new FakeLocator(p => FakeLocator.On(0, p));
        await using var job = RecoveryJob.Create(Lab.Engines, locator, new FakeDevices(), t["w"], JobPlan.ForImage(f, Situation.Deleted, [FileKind.Document]));
        var c = new Candidate { Name = "lesson.pdf", Kind = FileKind.Document, Size = pdf.Length, Engine = Engine.Tsk };
        job.Store.Add([(c, [new Extent(0, c.Size)])]);
        var image = await job.Thumbs.GetAsync(c, 380, 0, 1, default);
        Assert.NotNull(image);
        Assert.Equal(1, image.Pages);
        Assert.Equal(3 * image.Width * image.Height, image.Bgr.Length);
        Assert.Null(await job.Thumbs.GetAsync(c, 380, 1, 1, default));
    }

    static string Digest(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    static ScanResult Scan(byte[] data) => new StructureScan((at, dst) =>
    {
        int n = Math.Min(data.Length - (int)at, dst.Length);
        data.AsSpan((int)at, n).CopyTo(dst);
        return n;
    }, data.Length).Run(FollowUp.Formats([FileKind.Photo]), null, default);

    [Fact]
    public void Tiff_pages_match_independent_pixels()
    {
        using var t = new Temp();
        var script = Path.Combine(AppContext.BaseDirectory, "../../../../../tools/holdout.ps1");
        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe")
        {
            CreateNoWindow = true, UseShellExecute = false,
            ArgumentList = { "-NoProfile", "-File", Path.GetFullPath(script), "-Root", t["set"] }
        })!;
        Assert.True(child.WaitForExit(60000));
        Assert.Equal(0, child.ExitCode);
        int files = 0, pages = 0;
        foreach (int seed in new[] { 71437, 99661 })
        {
            byte[] b = File.ReadAllBytes(t[$@"set\input\{seed}.img"]);
            using var doc = JsonDocument.Parse(File.ReadAllText(t[$@"set\truth\{seed}.json"]));
            var root = doc.RootElement;
            Assert.Equal(root.GetProperty("sha256").GetString(), Digest(b));
            var found = Scan(b).Shapes.Where(s => s.Ext == "tif").ToDictionary(s => s.Start);
            foreach (var file in root.GetProperty("items").EnumerateArray())
            {
                int offset = file.GetProperty("runs")[0].GetProperty("offset").GetInt32();
                Assert.True(found.Remove(offset, out var item));
                var recovered = b[offset..(int)Assert.Single(item.Ends)];
                if (file.GetProperty("overwritten").GetArrayLength() > 0)
                {
                    Assert.NotEqual(file.GetProperty("sha256").GetString(), Digest(recovered));
                    Assert.NotEqual(CheckState.FullPassed, Checker.Content(".tif", recovered, default).State);
                    continue;
                }
                Assert.Equal(file.GetProperty("sha256").GetString(), Digest(recovered));
                using var stream = new MemoryStream(recovered);
                var decode = new TiffBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Assert.Equal(file.GetProperty("pages").GetArrayLength(), decode.Frames.Count);
                foreach (var p in file.GetProperty("pages").EnumerateArray())
                {
                    var frame = decode.Frames[p.GetProperty("page").GetInt32() - 1];
                    Assert.Equal(p.GetProperty("width").GetInt32(), frame.PixelWidth);
                    Assert.Equal(p.GetProperty("height").GetInt32(), frame.PixelHeight);
                    var pixels = new byte[frame.PixelWidth * frame.PixelHeight];
                    frame.CopyPixels(pixels, frame.PixelWidth, 0);
                    Assert.Equal(p.GetProperty("pixels").GetString(), Digest(pixels));
                    pages++;
                }
                files++;
            }
            Assert.Empty(found);
        }
        Assert.Equal((22, 42), (files, pages));
    }

    [Fact]
    public void Reject_cyclic_truncated_and_BigTIFF()
    {
        byte[] d = new byte[4096];
        "II*\0\x08\0\0\0\x01\0\x4a\x01\x04\0\x01\0\0\0\x08"u8.CopyTo(d);
        Assert.Empty(Scan(d).Shapes);
        Array.Fill(d, (byte)255, 8, 120);
        Assert.Empty(Scan(d).Shapes);
        d[2] = 43;
        Assert.Empty(Scan(d).Shapes);
    }

    [Fact]
    public async Task Changed_image_same_length_and_time_cannot_resume()
    {
        using var t = new Temp();
        string f = t["test.img"];
        File.WriteAllBytes(f, Samples.Bytes(1 << 20, 3));
        var time = File.GetLastWriteTimeUtc(f);
        var locator = new FakeLocator(p => FakeLocator.On(0,p));
        await using (var job = RecoveryJob.Create(Lab.Engines, locator, new FakeDevices(), t["w"], JobPlan.ForImage(f, Situation.Deleted, [FileKind.Photo])))
            Assert.True(job.HasSource);
        using (var edit = File.OpenWrite(f))
        {
            edit.Position = 456789;
            edit.Write("changed"u8);
        }
        File.SetLastWriteTimeUtc(f, time);
        await using var restored = RecoveryJob.Open(Lab.Engines, locator, new FakeDevices(), t["w"]);
        Assert.False(restored.HasSource);
    }
}
