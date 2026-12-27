using System.IO.Pipes;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Learn;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

public class JobTests
{
    static readonly FileKind[] All = Enum.GetValues<FileKind>();
    static RecoveryJob Start(Temp t, string image, Situation s = Situation.Deleted, string work = "w") => RecoveryJob.Create(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t[work], JobPlan.ForImage(image, s, All));
    static async Task Settle(RecoveryJob j, params string[] exts)
    {
        for (int i = 0; i < 300 && j.Store.Many(j.Store.Ids(new Filter())).Any(c => c.State == CheckState.NotChecked && c.Deleted && c.Size > 0 && (exts.Length == 0 || exts.Contains(c.Extension))); i++)
            await Task.Delay(100);
    }

    static List<PracticeAnswer> Practise(string path) => Practice.Create(path, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]);
    [EngineFact]
    public async Task 연습_이미지로_검색_검사_저장_다시_열기_정리까지_이어진다()
    {
        using var t = new Temp();
        var answers = Practise(t["p.img"]);
        string before = Lab.ShaFile(t["p.img"]);
        var got = new Dictionary<string, Candidate>();
        await using (var j = Start(t, t["p.img"]))
        {
            var q = await j.QuickAsync();
            Assert.False(q.NoFileSystem);
            await Settle(j, ".jpg", ".docx");
            foreach (var c in j.Store.Many(j.Store.Ids(new Filter { DeletedOnly = true })))
                got[c.Name] = c;
            foreach (var a in answers)
            {
                bool same = got[a.Name].Sha256 == a.Sha256;
                Assert.True(got[a.Name].Shown != Shown.Passed || same, a.Name);
            }

            Assert.Equal(Shown.Passed, got["바다.jpg"].Shown);
            Assert.Equal(Shown.Suspect, got["산.jpg"].Shown);
            Assert.Equal(Shown.Suspect, got["고양이.jpg"].Shown);
            Assert.Equal(Shown.Passed, got["보고서.docx"].Shown);
            Assert.Equal(Shown.Unknown, got["메모.txt"].Shown);
            Assert.NotNull(await j.Thumbs.GetAsync(got["바다.jpg"], 200, 0, 1, default));
            Assert.Contains("중요한 파일은", await j.Thumbs.TextAsync(got["메모.txt"], default));
            Assert.Null(await j.Thumbs.GetAsync(got["메모.txt"], 200, 0, 1, default));
            await Assert.ThrowsAsync<InvalidOperationException>(j.QuickAsync);
            var d = await j.DeepAsync(All);
            Assert.Equal(Engines.CarveEnd.Completed, d.End);
            int carved = (int)j.Store.Count(Engine.PhotoRec);
            var deep = j.Store.Many(j.Store.Ids(new Filter { CarvedOnly = true })).Where(c => c.Stage is not null).Select(c => Lab.ShaFile(j.Ws.Full(c.Stage!))).ToHashSet();
            Assert.All(new[] { "바다.jpg", "보고서.docx" }, name => Assert.Contains(answers.Single(a => a.Name == name).Sha256, deep)); // 이어진 채 남은 것은 빠짐없이
            await j.DeepAsync(All);
            Assert.Equal(carved, j.Store.Count(Engine.PhotoRec)); // 다시 해도 두 배가 되지 않는다
            j.Store.Select(new Filter { DeletedOnly = true, HideCarved = true }, true, true);
            var r = await j.SaveAsync(t["out"], j.Store.SelectedIds(), new SaveOptions(), null, default);
            Assert.Equal(SaveEnd.Completed, r.End);
            Assert.Equal(5, r.Items.Count(i => i.Relative is not null));
            Assert.Equal((2, 2, 1), (r.Saved(Shown.Passed), r.Saved(Shown.Suspect), r.Saved(Shown.Unknown)));
            Assert.Equal(answers.First(a => a.Name == "바다.jpg").Sha256, Lab.ShaFile(t[@"out\여행\바다.jpg"]));
            Assert.True(File.Exists(t[@"out\_손상 의심\여행\산.jpg"]));
            Assert.Empty(Directory.EnumerateFiles(t["out"], "*" + Saver.Temporary, SearchOption.AllDirectories));
            var again = await j.SaveAsync(t["out"], [got["바다.jpg"].Id], new SaveOptions(), null, default);
            Assert.Equal(@"여행\바다 (2).jpg", again.Items[0].Relative);
            Assert.True(again.Items[0].Renamed); // 덮어쓰지 않는다
            using var root = new SafeRoot(j.Ws.Guard, t["out"]);
            var (html, csv) = JobReport.Write(root, j.Plan, j.Store, r, new DateTime(2026, 12, 25, 1, 2, 0), true);
            string text = File.ReadAllText(html);
            Assert.Contains("바다.jpg", text);
            Assert.DoesNotContain("<script", text);
            Assert.DoesNotContain(Environment.MachineName, text);
            Assert.Equal(6, File.ReadAllLines(csv).Length);
            Assert.Throws<IOException>(() => RecoveryJob.Open(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"])); // 같은 작업을 두 번 열지 못한다
        }

        Assert.Equal(before, Lab.ShaFile(t["p.img"]));
        var shelf = JobShelf.List([t.Path]);
        Assert.Equal(JobStatus.Kept, Assert.Single(shelf).Status);
        Assert.Equal("p.img", shelf[0].Plan!.SourceName);
        await using (var j = RecoveryJob.Open(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"]))
        {
            Assert.True(j.HasSource);
            Assert.NotNull(j.Store.Get("quick"));
            Assert.Equal(got["바다.jpg"].Id, j.Store.Many(j.Store.Ids(new Filter { Text = "바다" }))[0].Id);
        }

        File.SetLastWriteTimeUtc(t["p.img"], DateTime.UtcNow.AddDays(1));
        await using (var j = RecoveryJob.Open(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"]))
        {
            Assert.False(j.HasSource);
            Assert.NotNull(j.SourceBlocked);
            Assert.False(j.Readable(got["바다.jpg"]));
        } // 이미지가 바뀌면 원본을 읽지 않는다

        File.WriteAllText(t[@"w\내 파일.txt"], "x");
        Assert.False(JobShelf.Delete(t["w"]));
        Assert.Equal(["내 파일.txt"], Directory.GetFileSystemEntries(t["w"]).Select(Path.GetFileName)!); // 사용자가 둔 파일은 남긴다
    }

    [EngineFact]
    public async Task 원본_보존_복구는_복사본에서_찾고_원본과_복사본의_해시가_같다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        using var src = SourceReader.OpenImage(t["p.img"]);
        var disk = FakeDevices.Usb(91);
        var devices = new FakeDevices([disk, .. new DiskLocator().Locate(t.Path).Disks.Select(n => FakeDevices.Usb(n, "작업 디스크"))]);
        var plan = new JobPlan(Situation.Formatted, Method.Preserve, "시험 USB", src.Length, All)
        {
            BlockKey = disk.BlockKey,
            Fingerprint = disk.Fingerprint,
            DiskNumber = 91
        };
        await using var j = RecoveryJob.Create(Lab.Engines, new DiskLocator(), devices, t["w"], plan);
        Assert.True(j.NeedsCopy);
        Assert.False(j.HasSource);
        var r = await j.CopyAsync(new BlockWalk(src));
        Assert.Equal(ImageEnd.Completed, r.End);
        Assert.Equal(Lab.ShaFile(t["p.img"]), r.Sha256);
        Assert.Equal(r.Sha256, j.Store.Get("image_sha256"));
        Assert.False(j.NeedsCopy);
        Assert.True(j.HasSource);
        Assert.True((await j.QuickAsync()).Found >= 5);
    }

    static BlockWalk Flaky(byte[] data, Func<long, int, bool> bad, int code = 23) => new((o, m) =>
    {
        if (bad(o, m.Length))
            throw new IOException("읽기 오류", unchecked((int)0x80070000) | code);
        int n = (int)Math.Min(m.Length, data.Length - o);
        data.AsMemory((int)o, n).CopyTo(m);
        return n;
    }, data.Length);
    [Fact]
    public async Task 읽지_못하는_자리는_0으로_채우고_적고_반복되면_멈춘다()
    {
        using var t = new Temp();
        byte[] data = Samples.Bytes(5 << 20, 3);
        var guard = new WriteGuard(new DiskLocator(), new DeviceCatalog(), new SourceRef(null, null, []));
        using var ws = new Workspace(guard, t["w"]);
        int reads = 0;
        bool Hit(long o, int n, long at) => o <= at && at < o + n;
        var r = await Imager.CopyAsync(Flaky(data, (o, n) =>
        {
            bool b = Hit(o, n, 700_000);
            if (b)
                reads++;
            return b;
        }), ws, null, default, 0);
        Assert.Equal(ImageEnd.Completed, r.End);
        var bad = Assert.Single(r.Bad);
        Assert.Equal((655360L, 65536L), (bad.Start, bad.Length));
        Assert.Equal(2, reads); // 덩어리로 한 번, 칸으로 한 번
        byte[] copy = File.ReadAllBytes(ws.Full(Imager.FileName));
        data.AsSpan(655360, 65536).Clear();
        Assert.True(copy.AsSpan().SequenceEqual(data));
        r = await Imager.CopyAsync(Flaky(data, (o, n) => new long[] { 100, 1_500_000, 2_500_000, 4_000_000 }.Any(a => Hit(o, n, a))), ws, null, default, 0);
        Assert.Equal(ImageEnd.ReadErrors, r.End);
        Assert.False(File.Exists(ws.Full(Imager.FileName)));
        r = await Imager.CopyAsync(Flaky(data, (o, n) => o > 2_000_000, 1167), ws, null, default, 0);
        Assert.Equal(ImageEnd.Disconnected, r.End);
        Assert.Empty(r.Bad);
        Assert.False(File.Exists(ws.Full(Imager.FileName)));
        using var c = new CancellationTokenSource();
        c.Cancel();
        Assert.Equal(ImageEnd.Cancelled, (await Imager.CopyAsync(new BlockWalk((_, m) => m.Length, 1 << 20), ws, null, c.Token, 0)).End);
        Assert.Equal(ImageEnd.OutOfSpace, (await Imager.CopyAsync(new BlockWalk((_, m) => m.Length, 1L << 50), ws, null, default)).End);
    }

    [Fact]
    public async Task 읽기_도구의_관은_내용과_못_읽은_자리를_그대로_전하고_이상한_응답을_거른다()
    {
        byte[] data = Samples.Bytes((3 << 20) + 777, 9);
        async Task<(byte[] Got, List<Extent> Bad)> Through(BlockWalk w, long expect)
        {
            string name = "frc-test-" + Guid.NewGuid().ToString("N");
            using var server = new NamedPipeServerStream(name, PipeDirection.In);
            var send = Task.Run(() =>
            {
                using var c = new NamedPipeClientStream(".", name, PipeDirection.Out);
                c.Connect(5000);
                try
                {
                    ReaderPipe.Serve(c, w);
                }
                catch (IOException)
                {
                }
            });
            await server.WaitForConnectionAsync();
            try
            {
                using var client = new ReaderPipe.Client(server, expect);
                var b = new byte[ReaderPipe.Block];
                var bad = new List<Extent>();
                using var m = new MemoryStream();
                int n;
                while ((n = client.Next(b, bad)) > 0)
                    m.Write(b, 0, n);
                return (m.ToArray(), bad);
            }
            finally
            {
                server.Dispose();
                await send;
            }
        }

        var ok = await Through(Flaky(data, (_, _) => false), data.Length);
        Assert.True(ok.Got.AsSpan().SequenceEqual(data));
        Assert.Empty(ok.Bad);
        var one = await Through(Flaky(data, (o, n) => o <= 2_000_000 && 2_000_000 < o + n), data.Length);
        Assert.Equal(1966080, Assert.Single(one.Bad).Start);
        await Assert.ThrowsAsync<IOException>(() => Through(Flaky(data, (_, _) => false), data.Length + 1));
        await Assert.ThrowsAsync<SourceLostException>(() => Through(Flaky(data, (o, _) => o > 1 << 20, 1167), data.Length));
        foreach (var bytes in new[]
        {
            new byte[]
            {
                1,
                2,
                3
            },
            [.."FRCREAD1"u8, ..BitConverter.GetBytes(100L), ..BitConverter.GetBytes(99999999), ..new byte[4]],
            [.."FRCREAD1"u8, ..BitConverter.GetBytes(100L), ..BitConverter.GetBytes(10), ..BitConverter.GetBytes(-5)]
        }

        )
            Assert.ThrowsAny<IOException>(() =>
            {
                using var c = new ReaderPipe.Client(new MemoryStream(bytes), 100);
                c.Next(new byte[ReaderPipe.Block], []);
            });
    }

    [EngineFact]
    public async Task 저장은_공간과_취소와_바뀐_내용을_거짓_없이_알린다()
    {
        using var t = new Temp();
        Practise(t["p.img"]);
        await using var j = Start(t, t["p.img"]);
        await j.QuickAsync();
        await Settle(j, ".jpg", ".docx");
        var ids = j.Store.Ids(new Filter { DeletedOnly = true });
        var saver = new Saver(j.Extractor, j.Ws);
        var r = await saver.SaveAsync(t["a"], ids, new SaveOptions(), null, default, long.MaxValue / 2);
        Assert.Equal(SaveEnd.OutOfSpace, r.End);
        Assert.Empty(r.Items);
        Assert.NotNull(r.Message);
        using var c = new CancellationTokenSource();
        c.Cancel();
        r = await saver.SaveAsync(t["b"], ids, new SaveOptions(), null, c.Token);
        Assert.Equal(SaveEnd.Cancelled, r.End);
        Assert.Empty(Directory.EnumerateFiles(t["b"], "*", SearchOption.AllDirectories));
        long sea = j.Store.Many(ids).First(x => x.Name == "바다.jpg").Id;
        j.Store.SetStage(sea, null, new string('0', 64));
        r = await saver.SaveAsync(t["c"], [sea], new SaveOptions(), null, default);
        Assert.Equal(Shown.Unknown, r.Items[0].State);
        Assert.Contains("달라져", r.Items[0].Reason); // 검사한 내용과 다르면 통과를 떼어 낸다
        r = await saver.SaveAsync(t["d"], [sea, sea], new SaveOptions(OnceOnly: true), null, default);
        Assert.Equal((1, 1), (r.Items.Count(i => i.Relative is not null), r.Skipped));
    }

    [Fact]
    public void 저장할_이름은_이름을_잃은_파일과_위험한_이름을_안전하게_바꾼다()
    {
        var c = new Candidate
        {
            Id = 42,
            Name = "f0012.jpg",
            NameState = NameState.None,
            Kind = FileKind.Photo,
            Taken = new DateTime(2026, 12, 24, 18, 30, 5),
            Camera = "Canon EOS/R5"
        };
        Assert.Equal("20261224-183005_Canon EOS_R5_000042.jpg", Saver.SuggestedName(c));
        c.Taken = null;
        Assert.Equal("사진_000042.jpg", Saver.SuggestedName(c));
        Assert.Equal(@"이름 없는 파일\사진\사진_000042.jpg", Saver.PlanPath(@"C:\out", c, new SaveOptions()));
        Assert.Equal(@"이름 없는 파일\사진\f0012.jpg", Saver.PlanPath(@"C:\out", c, new SaveOptions(NameByDate: false)));
        c = new Candidate
        {
            Name = @"..\..\evil.exe",
            Folder = "a/../../b",
            NameState = NameState.Confirmed,
            State = CheckState.PartlyDamaged
        };
        string p = Saver.PlanPath(@"C:\out", c, new SaveOptions());
        Assert.StartsWith("_손상 의심", p);
        Assert.StartsWith(@"C:\out\", Path.GetFullPath(Path.Combine(@"C:\out", p)));
        string csv = JobReport.Csv(new SaveResult(SaveEnd.Completed, "x", [new SavedItem(1, "=cmd|' /C calc'!A0.csv", "/", 1, Shown.Unknown, null, "a", "b", false, false, null, null)], TimeSpan.Zero, null));
        Assert.Contains("\"'=cmd", csv);
        string html = JobReport.Html(new JobPlan(Situation.Deleted, Method.Direct, "<b>x", 1, []), new JobStore(":memory:"), new SaveResult(SaveEnd.Completed, "x", [new SavedItem(1, "<img src=x onerror=1>\u202Egpj.exe", "/", 1, Shown.Unknown, null, null, null, false, false, "a", null)], TimeSpan.Zero, null), DateTime.Now, false);
        Assert.DoesNotContain("<img", html);
        Assert.False(html.Contains('\u202E'));
    }

    [Fact]
    public void 작업_폴더는_원본과_같은_디스크를_고르지_않는다()
    {
        VolumeInfo V(string l, string fs, long free, int disk) => new(@"\\?\Volume{" + l + "}", l + @":\", null, fs, 1L << 40, free, false, [disk]);
        DiskInfo D(int n, BusType b, params VolumeInfo[] v) => new(n, "디스크" + n, "S" + n, b, b == BusType.Usb, 1L << 40, 512, false, false, Health.Good, n == 0, "L" + n, v);
        var src = D(3, BusType.Usb, V("G", "exFAT", 9L << 30, 3), V("H", "NTFS", 900L << 30, 3));
        var devices = new FakeDevices(D(0, BusType.Nvme, V("C", "NTFS", 50L << 30, 0)), D(1, BusType.Sata, V("D", "NTFS", 5L << 30, 1)), D(2, BusType.Usb, V("F", "FAT32", 800L << 30, 2)), src);
        var locator = new FakeLocator(p => p[0] switch
        {
            'C' => FakeLocator.On(0, p),
            'D' => FakeLocator.On(1, p),
            'F' => FakeLocator.On(2, p, "FAT32"),
            'G' or 'H' => FakeLocator.On(3, p),
            _ => new Place(PlaceKind.Unknown, [], p, null)
        });
        var guard = new WriteGuard(locator, devices, new SourceRef(src.BlockKey, @"G:\", []));
        var list = WorkPlaces.List(devices, guard, Product.WorkRoot, 10L << 30, true);
        Assert.Equal(@"C:\복구냥 작업", list[0].Path);
        Assert.Single(list, p => p.Ok);
        Assert.Contains("같은 디스크", list.First(p => p.Root == @"H:\").Reason);
        Assert.Contains("4GB", list.First(p => p.Root == @"F:\").Reason);
        Assert.Contains("부족", list.First(p => p.Root == @"D:\").Reason);
        Assert.Equal(DeviceText.Block.System, DeviceText.Judge(devices.Disks[0], null).Why);
        Assert.Equal(Method.Preserve, DeviceText.Recommend(src, Situation.Formatted).Method);
        Assert.True(DeviceText.CanDirect(src, src.Volumes[0]));
        Assert.False(DeviceText.CanDirect(devices.Disks[1], devices.Disks[1].Volumes[0]));
    }

    [Fact]
    public void 장난감_디스크는_지우기와_덮어쓰기와_SSD를_옳게_보여_준다()
    {
        var d = new DiskToy();
        Assert.True(d.Save("사진", 6));
        Assert.True(d.Save("영상", 10));
        d.Delete(1);
        Assert.True(d.Quick()[0].Same);
        Assert.True(d.Deep().Single(f => f.File == 1).Same); // 한 번만, 온전하게
        d.Save("새 문서", 3);
        Assert.Equal(3, d.Quick()[0].Right);
        Assert.DoesNotContain(d.Deep(), f => f.File == 1); // 첫 조각이 덮여 정밀 검색에도 안 나온다
        d.Save("큰 파일", 8);
        Assert.NotEqual(9, d.Names[^1].Where[^1] - d.Names[^1].Where[0]);
        d.Delete(4);
        Assert.True(d.Quick()[1].Same);
        Assert.False(d.Deep().First(f => f.File == 4).Same); // 조각난 파일은 이름표로는 되고 내용으로는 안 된다
        var s = new DiskToy
        {
            Ssd = true
        };
        s.Save("사진", 6);
        s.Delete(1);
        s.Trim();
        Assert.Equal(0, s.Quick()[0].Right);
        Assert.Empty(s.Deep());
        s.Save("a", 40);
        Assert.False(s.Save("b", 9));
        s.Format();
        Assert.Empty(s.Names);
        Assert.Single(s.Deep());
    }
}

public class PathTests
{
    [EngineTheory, InlineData("plain"), InlineData("with space"), InlineData("한글 작업"), InlineData("café"), InlineData("日本語 🐱"), InlineData("휴가 [1] {a,b} (2) 100%")]
    public async Task 폴더_이름이_무엇이든_두_검색이_돈다(string name)
    {
        using var t = new Temp();
        Directory.CreateDirectory(t[name]);
        string img = Path.Combine(t[name], name + ".img");
        Practice.Create(img, [Samples.Jpeg(1, 1200, 900), Samples.Jpeg(2, 1200, 900), Samples.Jpeg(3, 1200, 900), Samples.Jpeg(4, 640, 480)]);
        await using var j = RecoveryJob.Create(Lab.Engines, new DiskLocator(), new DeviceCatalog(), Path.Combine(t[name], "작업 " + name), JobPlan.ForImage(img, Situation.Deleted, Enum.GetValues<FileKind>()));
        var q = await j.QuickAsync();
        Assert.True(q.Found == 5, q.Message);
        var d = await j.DeepAsync(Enum.GetValues<FileKind>());
        Assert.True(d.End == Engines.CarveEnd.Completed && d.Found >= 2, d.Message + string.Join("\n", Directory.GetFiles(j.Ws.Path, "photorec.log", SearchOption.AllDirectories).Select(File.ReadAllText)));
        var c = j.Store.Many(j.Store.Ids(new Filter { Text = "바다" }))[0];
        Assert.NotNull(await j.Thumbs.GetAsync(c, 200, 0, 1, default));
    }
}
