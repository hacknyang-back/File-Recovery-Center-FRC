using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using HackNyang.Frc.Carve;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Lab.Bench;

// Independent supplementary counts. No alteration to Arena, its thresholds or input generator.
static class Compare
{
    public static async Task<int> Run(string engineRoot, string destination, int count, bool deep)
    {
        string root = Path.GetFullPath(destination);
        if (Directory.Exists(root) || count is < 1 or > 600) return 2;
        Directory.CreateDirectory(root);
        using var engines = new EngineCatalog(engineRoot);
        var clips = Making.Clips(engines.Ffmpeg, Path.Combine(root, "clips"));
        using var log = new StreamWriter(Path.Combine(root, "compare.csv")) { AutoFlush = true };
        log.WriteLine("seed,format,whole,quick,deep,union,pass,suspect,unknown,twice,unmatched,falsepass,tiffexact,tiffpages,extra,short,missing,sourceSha256");
        var gate = new Lock();
        int done = 0;
        await Parallel.ForEachAsync(Enumerable.Range(1, count), new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (seed, _) =>
        {
            var folder = Path.Combine(root, "case-" + seed);
            var s = Corpus.Make(seed, folder, clips);
            File.SetAttributes(s.Image, FileAttributes.ReadOnly);
            string Digest()
            {
                using var f = File.OpenRead(s.Image);
                return Convert.ToHexStringLower(SHA256.HashData(f));
            }
            string before = Digest();
            var hits = new List<(Candidate C, string Hash)>();
            Dictionary<long, Shape> shapes = [];
            await using (var j = RecoveryJob.Create(engines, new PathOnly(), new NoDevices(), Path.Combine(folder, "job"),
                JobPlan.ForImage(s.Image, Situation.Formatted, Enum.GetValues<FileKind>())))
            {
                if (s.Unread.Count > 0)
                    j.Store.Set("image_bad", string.Join(' ', s.Unread.Select(x => $"{x.Start}+{x.Length}")));
                var quick = await j.QuickAsync();
                if (!quick.Done && (s.HasFs || !quick.NoFileSystem)) throw new IOException(quick.Message);
                if (deep)
                {
                    var result = await j.DeepAsync(Enum.GetValues<FileKind>());
                    if (result.End != CarveEnd.Completed) throw new IOException(result.Message);
                }
                var ids = j.Store.Ids(new Filter { DeletedOnly = true });
                await j.CheckFullyAsync(ids, null, default);
                for (int i = 0; i < 1200 && j.CheckingLeft > 0; i++) await Task.Delay(50);
                if (j.CheckingLeft != 0) throw new TimeoutException($"seed {seed}: 내용 검사 대기 한도 초과");
                foreach (var c in j.Store.Many(ids).Where(c => c.Size > 0))
                    hits.Add((c, (await j.Extractor.CopyAsync(c, Stream.Null, null, default)).Sha256));
            }
            using (var file = File.OpenRead(s.Image))
            {
                if (s.Files.Any(f => f.Ext == "tif" && f.Findable))
                    shapes = new StructureScan((at, b) => RandomAccess.Read(file.SafeFileHandle, b, at), file.Length)
                        .Run(new HashSet<string> { "tif" }, null, default).Shapes.Where(z => z.Ext == "tif").ToDictionary(z => z.Start);
                var known = s.Files.SelectMany(f => f.Inner.Append(f.Sha)).ToHashSet();
                var starts = s.Files.Where(f => f.Size > 0).Select(f => f.Start).ToHashSet();
                foreach (var ext in s.Files.Select(f => f.Ext).Union(hits.Select(h => h.C.Extension.TrimStart('.'))))
                {
                    int total = 0, q = 0, d = 0, both = 0, pass = 0, suspect = 0, unknown = 0;
                    int exact = 0, pages = 0, extra = 0, cut = 0, miss = 0;
                    foreach (var f in s.Files.Where(f => f.Ext == ext && !f.Live && f.Whole && f.Size > 0))
                    {
                        var found = hits.Where(h => h.Hash == f.Sha).ToList();
                        total++;
                        if (found.Any(h => !h.C.Carved)) q++;
                        if (found.Any(h => h.C.Carved)) d++;
                        if (found.Count > 0)
                        {
                            both++;
                            if (found.Any(h => h.C.Shown == Shown.Passed)) pass++;
                            else if (found.Any(h => h.C.Shown == Shown.Suspect)) suspect++;
                            else unknown++;
                        }
                        if (ext != "tif" || !f.Findable) continue;
                        if (!shapes.TryGetValue(f.Start, out var shape) || shape.Ends.Count != 1) { miss++; continue; }
                        long size = shape.Ends.Single() - f.Start;
                        if (size != f.Size) { if (size > f.Size) extra++; else cut++; continue; }
                        byte[] bytes = new byte[checked((int)size)];
                        file.Position = f.Start;
                        file.ReadExactly(bytes);
                        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != f.Sha) throw new InvalidDataException();
                        using var source = new MemoryStream(bytes);
                        var decoder = new TiffBitmapDecoder(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        foreach (var frame in decoder.Frames)
                        {
                            int stride = (frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8;
                            frame.CopyPixels(new byte[checked(stride * frame.PixelHeight)], stride, 0);
                            pages++;
                        }
                        exact++;
                    }
                    var group = hits.Where(h => h.C.Extension.TrimStart('.') == ext).ToList();
                    var twice = group.Where(h => h.C.Carved).GroupBy(h => (h.C.Start, h.Hash)).Sum(g => g.Count() - 1);
                    int lost = group.Count(h => h.C.Carved && !known.Contains(h.Hash) && !starts.Contains(h.C.Start));
                    int lies = group.Count(h => !known.Contains(h.Hash) && h.C.Shown == Shown.Passed);
                    lock (gate) log.WriteLine($"{seed},{ext},{total},{q},{d},{both},{pass},{suspect},{unknown},{twice},{lost},{lies},{exact},{pages},{extra},{cut},{miss},{before}");
                }
            }
            if (before != Digest()) throw new IOException("source changed");
            File.SetAttributes(s.Image, FileAttributes.Normal);
            Directory.Delete(folder, true);
            if (Interlocked.Increment(ref done) % 50 == 0) Console.WriteLine($"{done}/{count}");
        });
        return 0;
    }
}
