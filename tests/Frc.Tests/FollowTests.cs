using System.Text;
using HackNyang.Frc.Carve;
using HackNyang.Frc.Check;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Lab.Bench;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

/// <summary>구조를 따라가며 찾기와, PhotoRec의 결과에 합치는 규칙.</summary>
public class FollowTests
{
    static readonly HashSet<string> Known = ["jpg", "png", "gif", "pdf", "zip"];
    static readonly FileKind[] All = Enum.GetValues<FileKind>();
    static ReadAt From(byte[] d) => (o, into) =>
    {
        int n = (int)Math.Min(into.Length, d.Length - o);
        d.AsSpan((int)o, n).CopyTo(into);
        return n;
    };

    /// <summary>파일을 정한 섹터에 놓은 이미지. 나머지는 잡음이다.</summary>
    static byte[] Disk(int size, params (int At, byte[] Data)[] files)
    {
        var b = Samples.Bytes(size, 99);
        foreach (var (at, d) in files)
            d.CopyTo(b, at);
        return b;
    }

    static IEnumerable<Made> Variety(int seed, int n)
    {
        var make = new Making(new Random(seed), []);
        return Enumerable.Range(0, n).Select(_ => make.Any()).Where(m => m.Data.Length > 0 && m.Ext is not ("bmp" or "tif" or "wav" or "txt"));
    }

    [Fact]
    public void 온갖_모양의_파일을_어디에_놓아도_진짜_끝을_찾는다()
    {
        int n = 0;
        foreach (var m in Variety(5, 300))
            foreach (int at in new[] { 512, Window.Block - 512, Window.Block - m.Data.Length / 512 / 2 * 512 }) // 덩어리 경계에 걸친 자리도 본다
            {
                if (at < 512)
                    continue;
                var r = new StructureScan(From(Disk(at + m.Data.Length + 5000, (at, m.Data))), at + m.Data.Length + 5000).Run(Known, null, default);
                var s = Assert.Single(r.Shapes, s => s.Start == at);
                Assert.True(s.Ext == m.Ext, $"{m.What}: {s.Ext}");
                Assert.True(s.Ends.Contains(at + m.Data.Length), $"{m.What} {m.Data.Length} 자리 {at}: {string.Join(",", s.Ends.Select(e => e - at))}");
                Assert.True(m.What == "두 장 묶음 사진" || m.Ext == "pdf" ? s.Ends.Count <= 2 : s.Ends.Count == 1);
                Assert.False(r.Limited);
                n++;
            }

        Assert.True(n > 600, n.ToString());
    }

    [Fact]
    public void 일부러_비싸게_만든_내용에도_정한_만큼만_일하고_끝난다()
    {
        foreach (var (name, d) in Chaos.Costly(8 << 20))
        {
            var (took, mem, _) = Chaos.Scan(d);
            Assert.True(took < TimeSpan.FromSeconds(40) && mem < 300L << 20, $"{name}: {took} {mem >> 20}MB");
        }
    }

    [Fact]
    public void 머리마다_끝까지_따라가게_만든_이미지는_한도에서_멈추고_그렇다고_말한다()
    {
        // 어느 머리에서 시작해도 이미지 끝까지 조각이 이어진다. 한도가 없으면 일의 양이 크기의 제곱으로 는다.
        var (_, d) = Chaos.Costly(6 << 20).Single(x => x.Name.StartsWith("다음 머리를 건너뛰며"));
        var (took, _, r) = Chaos.Scan(d);
        Assert.True(r.Limited);
        Assert.True(took < TimeSpan.FromSeconds(30), took.ToString());
        Assert.Contains("%%EOF", Encoding.ASCII.GetString(d[^16..])); // 한도에 걸린 뒤에도 이미지의 끝까지는 간다
    }

    [Fact]
    public void 못_읽은_곳은_적어_두고_나머지는_찾는다()
    {
        byte[] a = Samples.Jpeg(1), b = Samples.Png(2);
        var d = Disk(3 << 20, (512, a), (2 << 20, b));
        var r = new StructureScan((o, into) => o < (1 << 20) + 65536 && o + into.Length > 1 << 20 ? throw new IOException("읽기 오류") : From(d)(o, into), d.Length).Run(Known, null, default);
        Assert.Equal([512L, 2 << 20], r.Shapes.Select(s => s.Start));
        Assert.Equal(new Extent(1 << 20, 65536), Assert.Single(r.Unread));
        Assert.Throws<SourceLostException>(() => new StructureScan((_, _) => throw new SourceLostException("끊김"), d.Length).Run(Known, null, default)); // 장치가 사라진 것은 빈 자리로 치지 않는다
    }

    // ── 합치기 ──
    sealed record Bed(Temp T, Workspace Ws, SourceReader Src, Extractor X, Checker C) : IDisposable
    {
        public static Bed Make(byte[] disk)
        {
            var t = new Temp();
            File.WriteAllBytes(t["d.img"], disk);
            var ws = Lab.Workspace(t["d.img"], t["w"]);
            var src = SourceReader.OpenImage(t["d.img"]);
            var x = new Extractor(null!, src, ws);
            return new(t, ws, src, x, new Checker(null!, x, ws));
        }

        /// <summary>PhotoRec이 이렇게 꺼냈다고 치고 목록에 올린다.</summary>
        public Candidate PhotoRec(string name, long at, byte[] data)
        {
            string rel = $@"engine\{name}";
            File.WriteAllBytes(Ws.Full(rel), data);
            var c = new Candidate { Engine = Engine.PhotoRec, Name = name, Kind = Kinds.Of(name), NameState = NameState.None, Deleted = true, Size = data.Length, Start = at, Stage = rel };
            Ws.Store.Add([(c, [new Extent(at, data.Length)])]);
            return c;
        }

        public Task<FollowResult> Follow(params Extent[] unread) => new FollowUp(Src, Ws, C).RunAsync(All, null, default, unread);
        public List<Candidate> List() => Ws.Store.Many(Ws.Store.Ids(new Filter()));
        public byte[] Bytes(Candidate c) => File.ReadAllBytes(Ws.Full(c.Stage!));
        public void Dispose()
        {
            Src.Dispose();
            Ws.Dispose();
            T.Dispose();
        }
    }

    [Fact]
    public async Task PhotoRec이_못_찾은_것은_검사를_통과할_때만_더한다()
    {
        byte[] good = Samples.Jpeg(1), broken = Samples.Png(2), zip = Samples.Docx();
        broken.AsSpan(broken.Length / 2, 300).Clear();
        using var b = Bed.Make(Disk(1 << 20, (1024, good), (300 * 1024, broken), (600 * 1024, zip)));
        var r = await b.Follow();
        Assert.Equal((CarveEnd.Completed, 2L, 0L), (r.End, r.Added, r.Replaced));
        var all = b.List();
        Assert.Equal([Lab.Sha(good), Lab.Sha(zip)], all.Select(c => Lab.Sha(b.Bytes(c))));
        Assert.All(all, c => Assert.Equal((Engine.Structure, Shown.Passed, Lab.Sha(b.Bytes(c))), (c.Engine, c.Shown, c.Sha256)));
        Assert.Equal(".docx", all[1].Extension);
    }

    [Fact]
    public async Task 같은_자리의_같은_파일은_한_번만_보인다()
    {
        byte[] a = Samples.Jpeg(1), p = Samples.Pdf(1);
        using var b = Bed.Make(Disk(1 << 20, (1024, a), (400 * 1024, p)));
        var x = b.PhotoRec("f0000002.jpg", 1024, a);
        var y = b.PhotoRec("f0000800.pdf", 400 * 1024, p[..^1]); // 끝 줄바꿈 하나 차이는 PhotoRec을 믿는다
        await b.Follow();
        Assert.Equal([x.Id, y.Id], b.List().Select(c => c.Id));
    }

    [Fact]
    public async Task 잘렸거나_덧붙은_것은_통과한_것으로_바꾸고_고른_표시를_옮긴다()
    {
        byte[] a = Samples.Jpeg(1), z = Samples.Docx();
        var disk = Disk(1 << 20, (1024, a), (400 * 1024, z));
        using var b = Bed.Make(disk);
        var padded = b.PhotoRec("b0000002.jpg", 1024, disk[1024..(1024 + a.Length + 900)]);
        b.PhotoRec("b0000800.zip", 400 * 1024, disk[(400 * 1024)..(700 * 1024)]);
        b.Ws.Store.Select([padded.Id], true);
        var r = await b.Follow();
        Assert.Equal((0L, 2L, 0L), (r.Added, r.Replaced, r.Both));
        var all = b.List();
        Assert.Equal([Lab.Sha(a), Lab.Sha(z)], all.Select(c => Lab.Sha(b.Bytes(c))));
        Assert.Equal([true, false], all.Select(c => c.Selected));
    }

    [Fact]
    public async Task 가릴_수_없으면_둘_다_남기고_까닭을_적는다()
    {
        byte[] a = Samples.Jpeg(1);
        byte[] longer = [.. a, .. new byte[700]]; // PhotoRec이 멀쩡하다고 본 이름(f)이고 검사도 통과한다
        using var b = Bed.Make(Disk(1 << 20, (1024, longer)));
        b.PhotoRec("f0000002.jpg", 1024, longer);
        var r = await b.Follow();
        Assert.Equal((1L, 0L, 1L), (r.Added, r.Replaced, r.Both));
        var all = b.List();
        Assert.Equal(2, all.Count);
        Assert.All(all, c => Assert.Contains("가릴 수 없어 둘 다", c.Reason));
        Assert.All(all, c => Assert.Equal(2, c.GroupSize));
    }

    [Fact]
    public async Task PhotoRec이_맞힌_것은_어떤_경우에도_빠지지_않는다()
    {
        // 여러 파일을 놓고, PhotoRec이 그 가운데 아무것이나 똑같이, 짧게, 길게 꺼냈다고 친다.
        var rnd = new Random(3);
        for (int round = 0; round < 12; round++)
        {
            var files = Variety(100 + round, 14).Where(m => m.Data.Length < 200_000).ToList();
            var disk = Samples.Bytes(files.Sum(f => f.Data.Length + 4096) + 100_000, round);
            var spots = new List<(int At, Made M)>();
            int at = 512;
            foreach (var m in files)
            {
                m.Data.CopyTo(disk, at);
                spots.Add((at, m));
                at = (at + m.Data.Length + 511) / 512 * 512 + rnd.Next(4) * 512;
            }

            using var b = Bed.Make(disk);
            var exact = new List<string>();
            foreach (var (p, m) in spots)
                switch (rnd.Next(4))
                {
                    case 0:
                        b.PhotoRec($"f{p / 512:D7}.{m.Ext}", p, m.Data);
                        exact.Add(Lab.Sha(m.Data));
                        break;
                    case 1:
                        b.PhotoRec($"b{p / 512:D7}.{m.Ext}", p, disk[p..Math.Min(disk.Length, p + m.Data.Length + rnd.Next(1, 3000))]);
                        break;
                    case 2:
                        b.PhotoRec($"f{p / 512:D7}.{m.Ext}", p, m.Data[..rnd.Next(1, m.Data.Length)]);
                        break;
                }

            await b.Follow();
            var now = b.List();
            var have = now.Select(c => Lab.Sha(b.Bytes(c))).ToList();
            Assert.All(exact, s => Assert.Single(have, s));
            Assert.All(spots, s => Assert.Contains(Lab.Sha(s.M.Data), have)); // 온전한 파일은 모두 있어야 한다
            Assert.Equal(now.Count, now.Select(c => (c.Start, Lab.Sha(b.Bytes(c)))).Distinct().Count());
        }
    }

    [Fact]
    public async Task 온전한_파일_속에_든_것과_지금_있는_파일은_따로_보이지_않는다()
    {
        byte[] inner = Samples.Jpeg(1);
        byte[] zip = Aligned(inner, out int at);
        Assert.Equal(0, at % 512);
        byte[] live = Samples.Png(5);
        using var b = Bed.Make(Disk(1 << 20, (1024, zip), (600 * 1024, live)));
        b.Ws.Store.AddLive([new Extent(600 * 1024, live.Length)]);
        await b.Follow();
        Assert.Equal(Lab.Sha(zip), Lab.Sha(b.Bytes(Assert.Single(b.List()))));
        // 바깥 것이 깨졌으면 속의 것이라도 되살린다
        zip[^30] ^= 0xFF;
        using var c = Bed.Make(Disk(1 << 20, (1024, zip)));
        await c.Follow();
        Assert.Equal(Lab.Sha(inner), Lab.Sha(c.Bytes(Assert.Single(c.List()))));
    }

    /// <summary>안에 든 사진이 마침 섹터의 처음에서 시작하는 ZIP.</summary>
    static byte[] Aligned(byte[] inner, out int at)
    {
        for (int pad = 1; ; pad++)
        {
            using var m = new MemoryStream();
            using (var z = new System.IO.Compression.ZipArchive(m, System.IO.Compression.ZipArchiveMode.Create, true))
                foreach (var (n, d) in new[] { ("a.bin", Samples.Bytes(pad, 1)), ("b.jpg", inner) })
                {
                    using var s = z.CreateEntry(n, System.IO.Compression.CompressionLevel.NoCompression).Open();
                    s.Write(d);
                }

            byte[] b = m.ToArray();
            at = b.AsSpan().IndexOf(inner);
            if (at > 0 && at % 512 == 0)
                return b;
        }
    }

    [Fact]
    public async Task 읽지_못한_자리가_든_파일은_내놓지_않고_자리가_모자라면_멈춘다()
    {
        byte[] a = Samples.Jpeg(1), z = Samples.Docx();
        using var b = Bed.Make(Disk(1 << 20, (1024, a), (600 * 1024, z)));
        await b.Follow(new Extent(1024 + a.Length / 2, 512));
        Assert.Equal(Lab.Sha(z), Lab.Sha(b.Bytes(Assert.Single(b.List()))));
        using var c = Bed.Make(Disk(1 << 20, (1024, a), (600 * 1024, z)));
        int asked = 0;
        var r = await new FollowUp(c.Src, c.Ws, c.C) { Free = () => asked++ == 0 ? 1L << 40 : 1L << 30 }.RunAsync(All, null, default, []);
        Assert.Equal(CarveEnd.OutOfSpace, r.End);
        Assert.Single(c.List());
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.Equal(CarveEnd.Cancelled, (await new FollowUp(c.Src, c.Ws, c.C).RunAsync(All, null, stop.Token, [])).End);
    }

    // ── 검사 ──
    [Fact]
    public void GIF는_끝까지_따라가_본_것만_통과한다()
    {
        var gifs = Variety(9, 400).Where(m => m.Ext == "gif").Select(m => m.Data).ToList();
        Assert.True(gifs.Count > 20);
        var r = new Random(4);
        foreach (var g in gifs)
        {
            Assert.Equal(CheckState.FullPassed, GifCheck.Run(g).State);
            for (int i = 0; i < 20; i++)
                Assert.NotEqual(CheckState.FullPassed, GifCheck.Run(g[..r.Next(0, g.Length)]).State);
            Assert.NotEqual(CheckState.FullPassed, GifCheck.Run([.. g, 1, 2, 3]).State);
        }
    }

    [Fact]
    public void 뒤에_이어져야_할_사진이_없으면_통과라고_하지_않는다()
    {
        foreach (var m in Variety(21, 1200).Where(m => m.What == "두 장 묶음 사진"))
        {
            Assert.Equal(CheckState.FullPassed, JpegCheck.Run(m.Data).State);
            int first = m.Data.Length - m.Inner[0].Length;
            var r = JpegCheck.Run(m.Data[..first]);
            Assert.Equal(Shown.Unknown, Candidate.Of(r.State));
            Assert.Contains("뒤에 이어져야 할 사진", r.Reason);
        }
    }

    [Fact]
    public void 큰_사진이_멀쩡해도_미리보기나_설명_글이_깨졌으면_통과라고_하지_않는다()
    {
        int n = 0, missed = 0;
        foreach (var m in Variety(22, 600).Where(m => m.What is "미리보기가 든 사진" or "긴 주석이 든 사진" && m.Data.Length > 4000))
        {
            var d = (byte[])m.Data.Clone();
            int at = m.Inner.Length > 0 ? d.AsSpan().IndexOf(m.Inner[0]) + m.Inner[0].Length / 2 : d.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xFE]) + 300;
            if (m.Inner.Length == 0 && (d[d.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xFE]) + 2] << 8) < 1024)
                continue;
            Assert.Equal(CheckState.FullPassed, JpegCheck.Run(d).State);
            d.AsSpan(at, 200).Clear();
            var r = JpegCheck.Run(d);
            n++;
            if (r.State != CheckState.FullPassed)
            {
                Assert.Equal(Shown.Unknown, Candidate.Of(r.State));
                continue;
            }

            // 0은 JPEG에서 올바른 숫자이기도 해서, 아주 드물게 조각 수까지 맞아떨어진다. 미리보기가 아닌 설명 글에서는 그런 일이 없어야 한다.
            Assert.Equal("미리보기가 든 사진", m.What);
            missed++;
        }

        Assert.True(n > 20 && missed * 20 <= n, $"{n}개 가운데 {missed}개를 놓침");
        var zip = Variety(23, 600).First(m => m.What == "설명이 붙은 ZIP" && m.Data.Length > 3000 && m.Data[^900] == 'x').Data;
        Assert.Equal(CheckState.FullPassed, ZipCheck.Run(new MemoryStream(zip), ".zip", default).State);
        zip.AsSpan(zip.Length - 800, 512).Clear();
        Assert.Equal(Shown.Unknown, Candidate.Of(ZipCheck.Run(new MemoryStream(zip), ".zip", default).State));
    }

    [Fact]
    public async Task 이름이_짧게_줄어든_문서를_깨졌다고_하지_않는다()
    {
        byte[] doc = Samples.Docx();
        using var b = Bed.Make(Disk(1 << 20, (1024, doc)));
        var c = new Candidate { Engine = Engine.Tsk, Name = "_~1.DOC", Deleted = true, Size = doc.Length, Start = 1024 };
        b.Ws.Store.Add([(c, [new Extent(1024, doc.Length)])]);
        var r = await b.C.CheckAsync(c, true, null, default);
        Assert.Equal(CheckState.FullPassed, r.State);
        Assert.Contains(".docx", r.Reason);
        Assert.Equal(Shown.Passed, b.Ws.Store.Find(c.Id)!.Shown);
    }

    [Fact]
    public async Task 고른_뒤에_목록에서_바뀐_파일을_말없이_빼지_않는다()
    {
        byte[] a = Samples.Jpeg(1);
        using var b = Bed.Make(Disk(1 << 20, (1024, a)));
        var c = b.PhotoRec("f0000002.jpg", 1024, a);
        var r = await new Saver(b.X, b.Ws).SaveAsync(b.T["out"], [c.Id, 999], new SaveOptions(), null, default);
        Assert.Equal((2, 1), (r.Items.Count, r.Failed));
        Assert.Contains("다시 골라", r.Items.Single(i => i.Id == 999).Problem);
    }

    [Fact]
    public void 확인할_수_없는_제조사_자료가_들었으면_그렇다고_말한다()
    {
        var m = Variety(24, 900).First(m => m.What == "제조사 자료가 든 사진" && m.Data.Length > 20_000);
        var r = JpegCheck.Run(m.Data);
        Assert.Equal(CheckState.FullPassed, r.State);
        Assert.Contains("제조사 자료", r.Reason);
        Assert.Equal(CheckResult.PassedNote, JpegCheck.Run(Samples.Jpeg(1)).Reason);
    }

    [Fact]
    public void 늦게_끝난_가벼운_검사가_전체_검사의_결론을_덮지_못한다()
    {
        using var b = Bed.Make(new byte[4096]);
        foreach (var known in new[] { CheckState.SamplePassed, CheckState.FullPassed, CheckState.PartlyDamaged, CheckState.CannotOpen })
        {
            var c = b.PhotoRec($"f{(int)known:0000000}.mp4", 512, Samples.Bytes(100, 1));
            var store = b.Ws.Store;
            store.SetCheck(c.Id, CheckState.FormatOnly, "구조만", "가벼움", null, false);
            store.SetCheck(c.Id, known, "끝까지 봄", "전체", null, false);
            foreach (var light in new[] { CheckState.FormatOnly, CheckState.PreviewOnly })
                Assert.Equal((known, "끝까지 봄"), store.SetCheck(c.Id, light, "구조만", "가벼움", null, false));
            Assert.Equal((known, "전체"), (store.Find(c.Id)!.State, store.Find(c.Id)!.Tool));
        }
    }

    // ── 2026-12-27의 독립 검토가 찾은 것 ──
    [Fact]
    public async Task 끝_표시가_모두_같은_자리를_가리켜도_몇_개까지만_꺼낸다()
    {
        var flood = Chaos.Costly(1 << 20).Single(x => x.Name.StartsWith("모두 같은 자리")).Data; // 4만 7천 개, 다 꺼내면 24GB
        using var b = Bed.Make([.. new byte[512], .. flood]); // 첫머리가 PK면 압축 파일로 보고 이미지로 열지 않는다
        var r = await b.Follow();
        Assert.True(r.Limited);
        Assert.InRange(r.Added, 0, 8);
        Assert.Equal(CarveEnd.Completed, r.End);
    }

    [Fact]
    public void 한_자리에서_시작하는_후보가_많아도_잇는_일이_제곱으로_늘지_않는다()
    {
        using var b = Bed.Make(new byte[4096]);
        b.Ws.Store.Add(Enumerable.Range(1, 30_000).Select(i => (new Candidate { Engine = Engine.Structure, Name = i + ".zip", Kind = FileKind.Archive, Deleted = true, Size = i, Start = 512 }, (IReadOnlyList<Extent>)[])));
        var t = System.Diagnostics.Stopwatch.StartNew();
        b.Ws.Store.LinkByStart();
        Assert.True(t.Elapsed < TimeSpan.FromSeconds(20), t.Elapsed.ToString());
        var all = b.List();
        Assert.All(all, c => Assert.Equal((all[0].Id, 30_000), ((long)c.Group, (int)c.GroupSize)));
    }

    [Fact]
    public async Task 같은_내용을_되풀이해_읽게_만든_이미지는_검사하는_양에도_한도가_있다()
    {
        // 섹터마다 PNG가 시작하고 모두 같은 끝으로 모인다. 하나하나가 이미지만큼 크고 확인 값은 모두 틀리다.
        int size = 4 << 20, end = size - 512;
        var d = new byte[size];
        for (int at = 0; at < end; at += 512)
        {
            byte[] head = [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 0, .. "IHDR"u8];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(8), end - at - 20);
            head.CopyTo(d, at);
        }

        "IEND"u8.CopyTo(d.AsSpan(end + 4));
        using var b = Bed.Make(d);
        long read = 0;
        var r = await new FollowUp(b.Src, b.Ws, b.C) { Read = (o, into) => { Interlocked.Add(ref read, into.Length); return From(d)(o, into); } }.RunAsync(All, null, default, []);
        Assert.True(r.Limited);
        Assert.True(read < 3L << 30, $"{read >> 20}MB"); // 한도가 없으면 16GB
    }

    [Fact]
    public void 따라간_길이는_짧아도_읽은_양이_많으면_한도에서_멈춘다()
    {
        // 섹터마다 PNG가 시작하고, 모두 1MB짜리 조각이 이어지는 한 줄로 모인다. 조각 머리만 보지만 그때마다 1MB를 읽는다.
        const long length = 257L << 20;
        const int mb = 1 << 20;
        byte[] first = new byte[mb], other = new byte[mb];
        for (int at = 0; at + 512 <= mb; at += 512)
        {
            byte[] head = [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 0, .. "IHDR"u8];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(8), mb - at - 20);
            head.CopyTo(first, at);
        }

        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(other, mb - 12);
        "aaaa"u8.CopyTo(other.AsSpan(4));
        long read = 0;
        var r = new StructureScan((o, into) =>
        {
            int n = (int)Math.Min(into.Length, mb - o % mb);
            (o < mb ? first : other).AsSpan((int)(o % mb), n).CopyTo(into);
            read += n;
            return n;
        }, length).Run(Known, null, default);
        Assert.True(r.Limited);
        Assert.True(read < length * 9, $"{read >> 20}MB"); // 세지 않으면 500GB쯤
    }

    [Fact]
    public async Task 저장하는_중이거나_저장한_것은_바꾸지_않고_둘_다_남긴다()
    {
        byte[] a = Samples.Jpeg(1);
        var disk = Disk(1 << 20, (1024, a));
        foreach (bool saving in new[] { true, false })
        {
            using var b = Bed.Make(disk);
            var old = b.PhotoRec("b0000002.jpg", 1024, disk[1024..(1024 + a.Length / 2)]);
            if (!saving)
                b.Ws.Store.SetSaved(old.Id, "x");
            var r = await new FollowUp(b.Src, b.Ws, b.C) { Saving = () => saving }.RunAsync(All, null, default, []);
            Assert.Equal((0L, 1L), (r.Replaced, r.Both));
            var all = b.List();
            Assert.Equal([old.Id, old.Id + 1], all.Select(c => c.Id));
            Assert.All(all, c => Assert.Contains("둘 다 남겼습니다", c.Reason));
            // 뒤에서 도는 검사가 늦게 끝나 결과를 다시 적어도 까닭은 남는다
            b.Ws.Store.SetCheck(old.Id, CheckState.PartlyDamaged, "중간에 어긋납니다.", "시험", null, false);
            Assert.StartsWith("중간에 어긋납니다." + JobStore.Twin, b.Ws.Store.Find(old.Id)!.Reason);
        }
    }

    [Fact]
    public void 바꾸기_직전에_저장이_시작되면_빼지_않는다()
    {
        using var b = Bed.Make(new byte[4096]);
        var s = b.Ws.Store;
        Candidate a = b.PhotoRec("f1.jpg", 512, [1]), z = b.PhotoRec("f2.jpg", 512, [2]);
        s.Select([a.Id], true);
        Assert.False(s.Replace(a.Id, z.Id, () => true));
        s.SetSaved(a.Id, "x");
        Assert.False(s.Replace(a.Id, z.Id, () => false));
        Assert.Equal(2, s.Count());
        s.SetSaved(a.Id, null);
        Assert.True(s.Replace(a.Id, z.Id, () => false));
        Assert.True(Assert.Single(b.List()).Selected);
    }

    [Fact]
    public async Task 두_번째로_읽을_때_실패한_자리도_못_읽었다고_말한다()
    {
        byte[] a = Samples.Jpeg(1);
        var d = Disk(1 << 20, (1024, a));
        using var b = Bed.Make(d);
        var r = await new FollowUp(b.Src, b.Ws, b.C) { Read = (o, into) => o == 1024 ? throw new IOException("읽기 오류") : From(d)(o, into) }.RunAsync(All, null, default, []);
        Assert.Equal((0L, true), (r.Added, r.Holes));
    }

    [Fact]
    public async Task 쓰다_만_파일이_남아_있어도_마지막_확인을_끝까지_한다()
    {
        byte[] a = Samples.Jpeg(1);
        using var b = Bed.Make(Disk(1 << 20, (1024, a)));
        Directory.CreateDirectory(b.Ws.Full(@"stage\follow\0000"));
        File.WriteAllText(b.Ws.Full(@"stage\follow\0000\0.jpg"), "앞선 검색이 쓰다 만 것");
        var r = await b.Follow();
        Assert.Equal((CarveEnd.Completed, 1L), (r.End, r.Added));
        Assert.Equal(a, b.Bytes(Assert.Single(b.List())));
    }

    [Fact]
    public async Task 지금_있는_파일의_자리에_걸친_사진은_통과라고_하지_않는다()
    {
        byte[] a = Samples.Jpeg(1), z = Samples.Jpeg(2), p = Samples.Png(3);
        var d = Disk(1 << 20, (1024, a), (200 * 1024, z), (400 * 1024, p));
        using var b = Bed.Make(d);
        b.Ws.Store.AddLive([new Extent(1024 + 1024, 512), new Extent(200 * 1024 + 1024, 512), new Extent(400 * 1024 + 1024, 512)]);
        var c = b.PhotoRec("f0000400.jpg", 200 * 1024, z);
        b.Ws.Store.MarkOnLive(Engine.PhotoRec);
        await b.Follow();
        await b.C.CheckAsync(b.Ws.Store.Find(c.Id)!, true, null, default);
        var all = b.List().ToDictionary(x => x.Start);
        Assert.All(new[] { all[1024], all[200 * 1024] }, x => Assert.True(x.Shown == Shown.Unknown && x.Reason!.Contains("지금 있는 다른 파일"), $"{x.Engine} {x.Shown} {x.Reason}"));
        Assert.Equal(Shown.Passed, all[400 * 1024].Shown); // PNG에는 확인 값이 있어 덮였다면 어긋났을 것이다
    }

    [Fact]
    public void 크기의_한도_밖에_끝이_또_있는_문서는_여기까지가_다라고_하지_않는다()
    {
        byte[] a = Samples.Pdf();
        long far = 300L << 20;
        byte[] tail = a[^40..];
        Assert.Contains("startxref", Encoding.Latin1.GetString(tail));
        int Read(long o, Span<byte> into)
        {
            into.Clear();
            foreach (var (at, d) in new[] { (512L, a), (far, tail) })
            {
                long from = Math.Max(o, at), to = Math.Min(o + into.Length, at + d.Length);
                if (from < to)
                    d.AsSpan((int)(from - at), (int)(to - from)).CopyTo(into[(int)(from - o)..]);
            }

            return into.Length;
        }

        var r = new StructureScan(Read, far + 4096).Run(Known, null, default);
        Assert.True(Assert.Single(r.Shapes).Doubt);
        Assert.True(r.Limited);
        Assert.False(Assert.Single(new StructureScan(Read, far - 4096).Run(Known, null, default).Shapes).Doubt); // 뒤에 아무것도 없으면 의심하지 않는다
    }

    [EngineFact]
    public async Task 다시_하던_정밀_검색이_꺼지면_앞선_검색의_끝났다는_말이_남지_않는다()
    {
        using var t = new Temp();
        File.WriteAllBytes(t["d.img"], Disk(4 << 20, (1 << 20, Samples.Jpeg(1)), (2 << 20, Samples.Png(2))));
        await using var j = RecoveryJob.Create(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"], JobPlan.ForImage(t["d.img"], Situation.Formatted, All));
        await j.DeepAsync(All);
        Assert.Equal("Completed", j.Store.Get("deep_end"));
        var ids = j.Store.Ids(new Filter { DeletedOnly = true });
        Assert.Equal(SaveEnd.Completed, (await j.SaveAsync(t["out"], ids, new SaveOptions(), null, default)).End);
        Assert.True(j.SuggestDelete);
        (string? End, string? Say, bool Drop) mid = default;
        EngineProcess.Late.Value = () => // 엔진이 답하기 바로 앞. 여기서 전원이 나가면 이 값들이 그대로 남는다
        {
            j.Store.Set("saved_all", "1"); // 찾는 동안 저장을 마쳤다고 치고
            mid = (j.Store.Get("deep_end"), j.Store.Get("deep"), j.SuggestDelete);
            return Task.CompletedTask;
        };
        try
        {
            await j.DeepAsync(All);
        }
        finally
        {
            EngineProcess.Late.Value = null;
        }

        Assert.NotEqual("Completed", mid.End);
        Assert.NotNull(mid.End);
        Assert.DoesNotContain("끝났습니다", mid.Say);
        Assert.False(mid.Drop);
        Assert.Equal("Completed", j.Store.Get("deep_end"));
        Assert.False(j.SuggestDelete); // 찾는 동안 저장한 뒤에 새로 찾은 것은 아직 보지 않았다
    }

    [Fact]
    public void 지금_있는_파일_자체에는_다른_파일과_겹친다고_하지_않는다()
    {
        byte[] a = Samples.Jpeg(1);
        using var b = Bed.Make(Disk(1 << 20, (1024, a)));
        var s = b.Ws.Store;
        s.AddLive([new Extent(1024, 4096)]);
        s.AddLive([new Extent(0, 1 << 20)]); // 다른 파티션이 통째로 겹쳐 온다
        Assert.Equal([new Extent(0, 1 << 20)], s.LiveExtents());
        var live = new Candidate { Engine = Engine.PhotoRec, Name = "f1.jpg", Kind = FileKind.Photo, Deleted = false, Size = a.Length, Start = 1024 };
        var gone = new Candidate { Engine = Engine.PhotoRec, Name = "f2.jpg", Kind = FileKind.Photo, Deleted = true, Size = a.Length, Start = 1024 };
        s.Add([(live, [new Extent(1024, a.Length)]), (gone, [new Extent(1024, a.Length)])]);
        foreach (var c in new[] { live, gone })
            s.SetCheck(c.Id, CheckState.FullPassed, "통과", "시험", null, false);
        s.MarkOnLive(Engine.PhotoRec); // 검사가 먼저 끝났어도 결론은 같다
        Assert.Equal([Shown.Passed, Shown.Unknown], b.List().Select(c => c.Shown));
    }

    [Fact]
    public void 큰_설명_조각을_되풀이해_베끼게_만든_사진도_한도에서_멈춘다()
    {
        // 섹터마다 JPEG이 시작하고, 모두 64KB짜리 MPF 조각이 이어지는 한 줄로 모인다. 창에 다 들어가므로 새로 읽는 것은 없다.
        const int size = 16 << 20, step = 65536;
        var d = new byte[size];
        for (int at = 0; at < step; at += 512)
        {
            int len = step - at - 4;
            byte[] head = [0xFF, 0xD8, 0xFF, 0xE1, (byte)(len >> 8), (byte)len];
            head.CopyTo(d, at);
        }

        for (int at = step; at + step + 4 <= size; at += step)
        {
            // 조각 길이는 65535까지라, 짧은 조각 하나를 더해 64KB를 맞춘다
            ((byte[])[0xFF, 0xE2, 0xFF, 0xF0, .. "MPF\0"u8]).CopyTo(d, at);
            ((byte[])[0xFF, 0xFE, 0, 12]).CopyTo(d, at + 2 + 0xFFF0);
        }

        var t = System.Diagnostics.Stopwatch.StartNew();
        var many = new byte[8][].Select(_ => d).SelectMany(x => x).ToArray(); // 같은 것을 여덟 번. 한도는 1GB
        var r = new StructureScan(From(many), many.Length).Run(Known, null, default);
        Assert.True(t.Elapsed < TimeSpan.FromSeconds(30), t.Elapsed.ToString());
        Assert.True(r.Limited);
    }

    [EngineFact]
    public async Task 저장하는_동안_검색이_돌았으면_작업을_지우라고_권하지_않는다()
    {
        using var t = new Temp();
        File.WriteAllBytes(t["d.img"], Disk(4 << 20, (1 << 20, Samples.Jpeg(1)), (2 << 20, Samples.Png(2))));
        await using var j = RecoveryJob.Create(Lab.Engines, new DiskLocator(), new DeviceCatalog(), t["w"], JobPlan.ForImage(t["d.img"], Situation.Formatted, All));
        await j.DeepAsync(All);
        var ids = j.Store.Ids(new Filter { DeletedOnly = true });
        Task<SaveResult>? save = null;
        EngineProcess.Late.Value = () =>
        {
            EngineProcess.Late.Value = null;
            save = j.SaveAsync(t["out"], [], new SaveOptions(), null, default); // 찾는 도중에 시작한 저장
            return Task.CompletedTask;
        };
        try
        {
            await j.DeepAsync(All);
        }
        finally
        {
            EngineProcess.Late.Value = null;
        }

        await save!;
        Assert.False(j.SuggestDelete);
        Assert.Equal(SaveEnd.Completed, (await j.SaveAsync(t["out2"], j.Store.Ids(new Filter { DeletedOnly = true }), new SaveOptions(), null, default)).End);
        Assert.True(j.SuggestDelete); // 다 찾은 뒤에 모두 저장하면 권한다
    }

    // ── 규칙 2: 원본이 있는 디스크에 저장하지 않는다 ──
    [Fact]
    public void 디스크를_어떻게_섞어_꽂아도_원본이_있는_곳에는_한_파일도_만들지_않는다()
    {
        var r = new Random(77);
        int allowed = 0, stopped = 0;
        for (int round = 0; round < 1500; round++)
        {
            using var t = round % 25 == 0 ? new Temp() : null; // 진짜 폴더를 만드는 판은 가끔만
            var source = FakeDevices.Usb(r.Next(1, 5), "원본");
            int target = r.Next(0, 6);
            var list = new List<DiskInfo> { source };
            for (int n = 0; n < 6; n++)
                if (n != source.Number && r.Next(4) != 0) // 넷에 하나는 목록에서 빠진다(정체를 모르는 디스크)
                    list.Add(r.Next(6) == 0 ? FakeDevices.Usb(n, "") with { Model = DiskInfo.NoModel } : FakeDevices.Usb(n, "S" + n));
            var devices = new FakeDevices([.. list.OrderBy(_ => r.Next())]);
            int[] on = r.Next(5) == 0 ? [target, r.Next(0, 6)] : [target]; // 여러 디스크에 걸친 볼륨
            var kind = r.Next(8) == 0 ? PlaceKind.Unknown : PlaceKind.Physical;
            int[] now = on;
            var asked = new List<string>();
            var guard = new WriteGuard(new FakeLocator(p =>
            {
                asked.Add(p);
                return new Place(kind, kind == PlaceKind.Unknown ? [] : now, p, "NTFS");
            }), devices, SourceRef.Device(source, null));
            bool sure = kind == PlaceKind.Physical && on.All(n => n != source.Number && devices.Disks.Any(d => d.Number == n && d.Identified));
            var v = guard.Check(@"D:\out");
            if (kind == PlaceKind.Unknown || on.Contains(source.Number) || on.Any(n => !devices.Disks.Any(d => d.Number == n && d.Identified)))
                Assert.False(v.Ok, $"판 {round}: {string.Join(",", on)} 원본 {source.Number}");
            Assert.Equal(sure, v.Ok);
            if (v.Ok)
                allowed++;
            else
                stopped++;
            if (t is null)
                continue;
            if (!v.Ok)
            {
                Assert.Throws<GuardException>(() => new SafeRoot(guard, t["out"]));
                Assert.False(Directory.Exists(t["out"])); // 폴더를 만드는 것도 쓰기다
                continue;
            }

            using var root = new SafeRoot(guard, t["out"]);
            root.Create("하나.bin").Dispose();
            now = [source.Number]; // 저장하는 사이에 그 폴더가 원본 디스크가 되었다
            Assert.Throws<GuardException>(() => root.Create("둘.bin"));
            Assert.DoesNotContain(asked, p => p.Contains("둘.bin")); // 만들었다가 지운 것도 아니다. 연 적이 없어야 한다
            Assert.Equal(["하나.bin"], Directory.GetFiles(t["out"]).Select(Path.GetFileName)!);
        }

        Assert.True(allowed > 200 && stopped > 200, $"{allowed} {stopped}");
    }

    [Fact]
    public void Bench_matches_inputs_across_parallel_runs()
    {
        var a = new InputEvidence("1", "raw", "aa", "bb", 1, 2, "aa");
        var b = new InputEvidence("2", "raw", "cc", "dd", 0, 0, "cc");
        static Report Pair(params InputEvidence[] values) => new()
        {
            Images = 2, Inputs = [.. values], Formats = { ["pdf"] = new Tally { Findable = 1 } }
        };
        var floor = Pair(a, b);
        Assert.Empty(Arena.Judge(Pair(b, a), floor));
        Assert.Empty(Arena.Judge(Pair(a, b), Pair()));
        Assert.NotEmpty(Arena.Judge(Pair(), floor));
        Assert.NotEmpty(Arena.Judge(Pair(a, a), null));
        Assert.NotEmpty(Arena.Judge(Pair(a with { AfterSha256 = "cc" }, b), null));
        Assert.NotEmpty(Arena.Judge(Pair(a with { TruthSha256 = "dd" }, b), floor));
        Assert.NotEmpty(Arena.Judge(Pair(a with { ImageSha256 = "cc", AfterSha256 = "cc" }, b), floor));
        Assert.NotEmpty(Arena.Judge(Pair(a with { PdfWhole = 1 }, b), floor));
    }

    // ── 채점의 끝내는 값 ──
    [Fact]
    public void 채점은_거짓_통과가_아니어도_나빠지면_실패로_끝난다()
    {
        static Report R(Action<Report>? change = null)
        {
            var r = new Report { Set = "a", Images = 3, Formats = { ["jpg"] = new Tally { Findable = 10, Same = 8, Both = 9 }, ["png"] = new Tally { Findable = 4, Same = 4, Both = 4 } } };
            change?.Invoke(r);
            return r;
        }

        Assert.Empty(Arena.Judge(R(), null));
        Assert.Empty(Arena.Judge(R(), R()));
        Assert.Empty(Arena.Judge(R(r => r.Formats["jpg"].Same++), R()));
        var worse = new Action<Report>[]
        {
            r => r.Images = 0,
            r => r.Formats.Clear(),
            r => r.SourceChanged = 1,
            r => r.Unfinished = 1,
            r => r.FalsePass = 1,
        };
        Assert.All(worse, w => Assert.NotEmpty(Arena.Judge(R(w), null)));
        var less = new Action<Report>[]
        {
            r => { r.Formats["jpg"].Same--; r.Formats["png"].Same++; }, // 모두 합치면 같아도 한 형식이 줄면 실패다
            r => r.Formats["png"].Both--,
            r => r.Formats["png"].SuspectRight++,
            r => r.Formats.Remove("png"),
            r => r.Unknown++,
            r => r.Twice++,
            r => r.Set = "b"
        };
        Assert.All(worse.Concat(less), w => Assert.NotEmpty(Arena.Judge(R(w), R())));
    }
}

/// <summary>장애를 겹쳐 규칙을 깨 보는 시험의 짧은 판. 긴 판은 frc-lab chaos로 돌린다.</summary>
public class ChaosTests
{
    [EngineFact]
    public async Task 장애를_겹쳐도_규칙이_깨지지_않는다()
    {
        using var t = new Temp();
        var clips = Making.Clips(Lab.Engines.Ffmpeg, t["clips"]);
        var broken = new List<string>();
        for (int seed = 1001; seed <= 1016; seed++)
        {
            var (b, story) = await Chaos.One(Lab.Engines, seed, t["c" + seed], clips, Lab.EngineRoot!);
            broken.AddRange(b.Select(x => story + ": " + x));
        }

        Assert.True(broken.Count == 0, string.Join("\n", broken));
    }
}
