using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Engines;

public sealed record CarveProgress(int Pass, double Fraction, long Found, TimeSpan? Left, long StageBytes)
{
    /// <summary>PhotoRec이 끝난 뒤 구조를 따라가며 한 번 더 보는 단계의 번호.</summary>
    public const int FollowPass = 100;
}
public enum CarveEnd
{
    Completed,
    Cancelled,
    OutOfSpace,
    EngineFailed
}

public sealed record CarveResult(CarveEnd End, EngineResult Engine, long Found, long NotPublished, string Message)
{
    /// <summary>끝까지 갔어도 보지 못한 곳. 빈 글자면 없다. 화면과 보고서가 끝난 뒤에도 계속 보여 준다.</summary>
    public string Gaps { get; init; } = "";
    /// <summary>엔진이 원본을 열기는 했는지. 열지도 못했으면 다른 이름으로 다시 해 볼 수 있다.</summary>
    internal bool Opened { get; init; } = true;
}

/// <summary>
/// PhotoRec으로 파일 모양을 찾아 꺼낸다.
/// 결과에 올리는 조건은 셋이다. 보고서(report.xml)에 적혔고, 크기가 보고서와 같고, PhotoRec이 더는 그 파일을 쓰고 있지 않다.
/// 갑자기 끊긴 뒤 이어 하면 같은 파일이 두 번 나오는 것을 검증에서 확인했으므로 이어하기는 하지 않는다.
/// </summary>
public sealed partial class PhotoRecEngine(EngineCatalog engines)
{
    /// <summary>PhotoRec 7.2가 아는 형식 이름. 모르는 이름을 주면 PhotoRec이 아무것도 하지 않고 끝나므로 하나씩 돌려 확인한 것만 적었다.</summary>
    public static readonly IReadOnlyDictionary<FileKind, string[]> Formats = new Dictionary<FileKind, string[]>
    {
        [FileKind.Photo] = ["jpg", "png", "gif", "bmp", "tif", "psd", "crw", "orf", "rw2", "raf", "x3f", "riff", "mov"],
        [FileKind.Video] = ["mov", "riff", "mkv", "asf", "mpg", "m2ts", "ts", "mxf", "flv"],
        [FileKind.Document] = ["pdf", "doc", "zip"],
        [FileKind.Audio] = ["mp3", "flac", "ogg", "riff", "mid", "amr", "aif", "asf", "au", "caf", "wv", "ape", "mov"],
        [FileKind.Archive] = ["zip", "7z", "rar", "gz", "bz2", "xz", "tar"],
        [FileKind.Other] = ["txt", "xml", "swf", "djv", "xcf", "indd", "dwg", "blend", "sqlite", "pst", "evt"],
    };
    /// <summary>작업 디스크에 늘 남겨 둘 여유. 이보다 줄면 PhotoRec을 멈추고 그때까지 찾은 것을 보여 준다.</summary>
    public long Reserve { get; init; } = 2L << 30;

    public async Task<CarveResult> RunAsync(SourceReader src, Workspace ws, IReadOnlyCollection<FileKind> kinds, IProgress<CarveProgress>? progress, CancellationToken cancel, IReadOnlyList<Extent>? unread = null)
    {
        string name = src.EngineName;
        var r = await RunAsync(src, name, ws, kinds, progress, cancel, unread).ConfigureAwait(false);
        // 장치 이름은 Windows가 알려 준 번호로 지은 것이라, 드라이버에 따라 열리지 않을 수 있다. 그때는 끝부분이 빠지더라도 드라이브 글자로 한 번 더 해 본다.
        return r.End == CarveEnd.EngineFailed && !r.Opened && name.StartsWith("/dev/", StringComparison.Ordinal) && !cancel.IsCancellationRequested && src.StillThere()
            ? await RunAsync(src, SourceReader.PlainName(src.Path), ws, kinds, progress, cancel, unread).ConfigureAwait(false)
            : r;
    }

    async Task<CarveResult> RunAsync(SourceReader src, string name, Workspace ws, IReadOnlyCollection<FileKind> kinds, IProgress<CarveProgress>? progress, CancellationToken cancel, IReadOnlyList<Extent>? unread)
    {
        string dir = ws.EngineDir("photorec");
        byte[]? before = src.IsDevice ? Ends(src) : null;
        var formats = kinds.SelectMany(k => Formats[k]).Distinct().ToList();
        if (formats.Count == 0)
            throw new ArgumentException("찾을 종류가 없습니다.");
        string command = "partition_none,options,paranoid,keep_corrupted_file,fileopt,everything,disable," + string.Concat(formats.Select(f => f + ",enable,")) + "wholespace,search";
        var spec = new EngineSpec(engines.PhotoRec, ["/log", "/d", "recup", "/cmd", name, command], dir)
        {
            TimeLimit = TimeSpan.FromDays(3),
            StallLimit = TimeSpan.FromMinutes(10),
            MemoryLimit = 3L << 30
        };
        var screen = new Screen();
        var live = ws.Store.LiveExtents();
        // 엔진이 본 장치의 크기가 우리가 고른 볼륨과 맞는지. /dev/sdXN은 크기가 같아야 하고, //./F:는 조금 작게 알려 주는 것까지 받아들인다.
        bool Fits(long seen) => !src.IsDevice || seen <= src.Length + (1 << 20) && (!name.StartsWith("/dev/", StringComparison.Ordinal) || seen >= src.Length - (1 << 20));
        var book = new Book(dir, ws, live, unread ?? [], Fits);
        bool space = false;
        long found = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        using var finished = new CancellationTokenSource();
        var watch = Task.Run(() => Watch(TimeSpan.FromMilliseconds(700), () =>
        {
            found += book.Publish();
            if (book.Wrong)
                stop.Cancel();
            if (WriteGuard.FreeSpace(ws.Path) is long free && free < Reserve)
            {
                space = true;
                stop.Cancel();
            }

            string text;
            lock (screen)
                text = screen.Text();
            if (Parse(text) is { } p)
                progress?.Report(p with { Found = found, StageBytes = book.Bytes });
        }, stop, finished.Token), CancellationToken.None);
        EngineResult r;
        try
        {
            r = await EngineProcess.RunAsync(spec, async (s, ct) =>
            {
                var b = new byte[8192];
                int n;
                while ((n = await s.ReadAsync(b, ct).ConfigureAwait(false)) > 0)
                    lock (screen)
                        screen.Feed(b.AsSpan(0, n));
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            r = new EngineResult(EngineEnd.Cancelled, 0, TimeSpan.Zero, "", 0, 0);
        }
        finally
        {
            finished.Cancel();
            await watch.ConfigureAwait(false);
        }

        found += book.Publish();
        ws.Store.LinkByStart();
        string log = Path.Combine(dir, "photorec.log");
        bool syntax = File.Exists(log) && File.ReadAllText(log).Contains("Syntax error in command line", StringComparison.Ordinal);
        CarveEnd end = r.Ok && !syntax && book.Started ? CarveEnd.Completed : space ? CarveEnd.OutOfSpace : cancel.IsCancellationRequested ? CarveEnd.Cancelled : CarveEnd.EngineFailed;
        // PhotoRec은 장치가 도중에 빠져도 오류를 기록에만 남기고 끝까지 간 것처럼 끝난다.
        bool gone = end is CarveEnd.Completed or CarveEnd.EngineFailed && !src.StillThere();
        bool lost = end == CarveEnd.Completed && src.IsDevice && (gone || Ends(src) is not { } after || before is null || !after.AsSpan().SequenceEqual(before) || File.ReadLines(log).Any(l => LostReads(l, src.Length / src.Sector)));
        if (lost || gone)
            end = CarveEnd.EngineFailed;
        bool other = book.Wrong;
        if (other && !cancel.IsCancellationRequested)
            end = CarveEnd.EngineFailed;

        // 이름에 따라 PhotoRec이 아는 크기가 진짜보다 작을 수 있다. 짐작하지 않고 PhotoRec이 스스로 적은 크기와 견준다. 적지 않았으면 모른다고 말한다.
        long? seen = book.Size, tail = src.IsDevice ? seen is { } z ? Math.Max(0, src.Length - z) : null : 0;
        string unseen = tail switch
        {
            0 => "",
            null => "장치의 맨 끝까지 봤는지 확인하지 못했습니다. 끝부분에 있던 파일은 빠졌을 수 있습니다.",
            { } n => $"장치의 맨 끝 {Text.Size(n)}는 PhotoRec이 볼 수 없어, 그 자리에 있던 파일은 빠졌을 수 있습니다."
        };
        string msg = end switch
        {
            CarveEnd.Completed => "정밀 검색이 끝났습니다.",
            CarveEnd.OutOfSpace => $"임시 파일을 둘 공간이 부족해 정밀 검색을 멈췄습니다. 그때까지 찾은 {Text.Count(found)}개는 볼 수 있습니다.",
            CarveEnd.Cancelled => $"정밀 검색을 멈췄습니다. 그때까지 찾은 {Text.Count(found)}개는 볼 수 있습니다.",
            CarveEnd.EngineFailed when other => "정밀 검색을 하지 못했습니다. 검색 프로그램이 고른 장치가 아닌 다른 곳을 연 것으로 보여 멈췄습니다.",
            _ => $"정밀 검색이 끝까지 가지 못했습니다. {(gone ? SourceReader.LostMessage : lost ? "장치에서 읽지 못한 곳이 있습니다. 연결이 끊겼거나 장치가 고장 나고 있을 수 있습니다." : r.Ok ? "검색 프로그램이 명령을 알아듣지 못했습니다." : r.Describe())} 그때까지 찾은 {Text.Count(found)}개는 볼 수 있습니다.",
        };
        ws.Store.Log("photorec", $"{end} 코드 {r.ExitCode} {r.Took.TotalSeconds:0.0}초 이름 {(src.IsDevice ? name : "이미지")} 본 크기 {seen} / {src.Length} 결과 {found} 올리지 않음 {book.Held} {command}");
        return new CarveResult(end, r, found, book.Held, msg)
        {
            Gaps = end == CarveEnd.Completed ? unseen : "",
            Opened = book.Started && !other
        };
    }

    /// <summary>엔진이 도는 동안 정한 때마다 결과를 옮기고 남은 공간을 본다.</summary>
    internal static async Task Watch(TimeSpan every, Action look, CancellationTokenSource stop, CancellationToken finished)
    {
        using var tick = new PeriodicTimer(every);
        try
        {
            while (await tick.WaitForNextTickAsync(finished).ConfigureAwait(false))
                look();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            stop.Cancel(); // 결과도 남은 공간도 볼 수 없는데 엔진만 계속 쓰게 두지 않는다
            throw;
        }
    }

    [GeneratedRegex(@"Pass (\d+) - Reading sector\s+(\d+)/(\d+)(?:, (\d+) files found)?")]
    private static partial Regex PassLine();
    [GeneratedRegex(@"Estimated time to completion (\d+)h(\d+)m(\d+)")]
    private static partial Regex LeftLine();
    [GeneratedRegex(@"pread\(\d+,(\d+),buffer,(\d+)\([^)]*\)\) (?:lseek err|read err|ReadFile)")]
    private static partial Regex ReadError();
    /// <summary>PhotoRec의 기록에 읽기 오류가 있는지. 장치 끝을 살짝 넘겨 읽다가 나는 오류는 원래 있는 일이라 세지 않는다.</summary>
    internal static bool LostReads(string log, long sectors) => ReadError().Matches(log).Any(m => long.TryParse(m.Groups[1].Value, out long n) && long.TryParse(m.Groups[2].Value, out long at) && at + n < sectors);
    /// <summary>장치의 맨 앞과 맨 끝 조각. 읽히지 않으면 null이다.</summary>
    static byte[]? Ends(SourceReader src)
    {
        try
        {
            var b = new byte[8192];
            return src.Read(0, b.AsSpan(0, 4096)) == 4096 && src.Read(src.Length - 4096, b.AsSpan(4096)) == 4096 ? b : null;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static CarveProgress? Parse(string screen)
    {
        var m = PassLine().Match(screen);
        if (!m.Success || !long.TryParse(m.Groups[2].Value, out long at) || !long.TryParse(m.Groups[3].Value, out long all) || all <= 0)
            return null;
        var l = LeftLine().Match(screen);
        TimeSpan? left = l.Success && int.TryParse(l.Groups[1].Value, out int h) && h < 10_000 ? new TimeSpan(h, int.Parse(l.Groups[2].Value, CultureInfo.InvariantCulture), Math.Min(59, int.Parse(l.Groups[3].Value, CultureInfo.InvariantCulture))) : null;
        return new CarveProgress(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Math.Clamp((double)at / all, 0, 1), 0, left, 0);
    }

    /// <summary>report.xml을 덧붙은 만큼만 읽으며 완성된 파일을 결과에 올린다.</summary>
    internal sealed partial class Book(string dir, Workspace ws, List<Extent> live, IReadOnlyList<Extent> unread, Func<long, bool>? fits = null)
    {
        long _pos;
        readonly StringBuilder _rest = new();
        readonly Decoder _utf8 = Encoding.UTF8.GetDecoder();
        List<(string Name, long Size, List<Extent> Runs)> _waiting = [];
        readonly HashSet<string> _done = new(StringComparer.OrdinalIgnoreCase);
        public bool Started { get; private set; }
        /// <summary>PhotoRec이 보고서에 적은, 자기가 연 장치의 크기.</summary>
        public long? Size { get; private set; }
        /// <summary>엔진이 다른 장치를 열었다. 거기서 나온 것은 하나도 결과에 올리지 않는다.</summary>
        public bool Wrong => Size is { } s && fits?.Invoke(s) == false;
        public long Bytes { get; private set; }
        public long Held => _waiting.Count;

        [GeneratedRegex(@"<image_size>(\d+)</image_size>")]
        private static partial Regex ImageSize();
        [GeneratedRegex(@"<filename>([^<]*)</filename>")]
        private static partial Regex Name();
        [GeneratedRegex(@"<filesize>(\d+)</filesize>")]
        private static partial Regex SizeTag();
        [GeneratedRegex(@"<byte_run offset='\d+' img_offset='(\d+)' len='(\d+)'/>")]
        private static partial Regex Run();
        public long Publish()
        {
            ReadMore();
            if (Wrong)
                return 0;
            var still = new List<(string, long, List<Extent>)>();
            var batch = new List<(Candidate, IReadOnlyList<Extent>)>();
            foreach (var w in _waiting)
            {
                if (_done.Contains(w.Name))
                    continue;
                if (Find(w.Name) is not { } full || !Finished(full, w.Size))
                {
                    still.Add(w);
                    continue;
                }

                _done.Add(w.Name);
                Bytes += w.Size;
                string name = Path.GetFileName(full);
                long start = w.Runs.Count > 0 ? w.Runs[0].Start : -1;
                bool isLive = start >= 0 && Inside(live, start);
                batch.Add((new Candidate { Engine = Engine.PhotoRec, Name = name, Kind = Kinds.Of(name), NameState = NameState.None, Deleted = !isLive, Size = w.Size, Start = start, Stage = Path.GetRelativePath(ws.Path, full), Marks = (SafeNames.IsRisky(name) ? Mark.Risky : 0) | (isLive ? Mark.LiveCopy : 0), }, w.Runs));
            }

            _waiting = still;
            if (batch.Count > 0)
                ws.Store.Add(batch);
            var holes = batch.Where(b => unread.Count > 0 && b.Item2.Any(x => TskEngine.Touches(unread, x.Start, x.Length))).Select(b => (b.Item1.Id, Mark.Unread)).ToList();
            if (holes.Count > 0)
                ws.Store.AddMarks(holes);
            return batch.Count(b => b.Item1.Deleted);
        }

        void ReadMore()
        {
            string xml = Path.Combine(dir, "recup.1", "report.xml");
            if (!File.Exists(xml))
                return;
            Started = true;
            using var s = new FileStream(xml, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (s.Length <= _pos)
                return;
            s.Position = _pos;
            var b = new byte[1 << 16];
            var c = new char[1 << 16];
            int n;
            while ((n = s.Read(b)) > 0)
            {
                _pos += n;
                _rest.Append(c, 0, _utf8.GetChars(b, 0, n, c, 0));
            }

            string text = _rest.ToString();
            int at = 0;
            if (Size is null && ImageSize().Match(text) is { Success: true } whole && long.TryParse(whole.Groups[1].Value, out long size0))
                Size = size0;
            const string open = "<fileobject>", close = "</fileobject>";
            while (text.IndexOf(open, at, StringComparison.Ordinal) is >= 0 and int o && text.IndexOf(close, o, StringComparison.Ordinal) is >= 0 and int e)
            {
                string one = text[o..e];
                at = e + close.Length;
                var name = Name().Match(one);
                var size = SizeTag().Match(one);
                if (!name.Success || !size.Success || !long.TryParse(size.Groups[1].Value, out long len))
                    continue;
                var runs = new List<Extent>();
                foreach (Match m in Run().Matches(one))
                    if (long.TryParse(m.Groups[1].Value, out long st) && long.TryParse(m.Groups[2].Value, out long ln) && ln > 0)
                        runs.Add(new Extent(st, ln));
                _waiting.Add((WebUtility.HtmlDecode(name.Groups[1].Value), len, runs));
            }

            _rest.Clear();
            _rest.Append(text.AsSpan(at));
        }

        /// <summary>보고서의 이름을 그대로 경로로 쓰지 않는다. 마지막 이름만 떼어 recup 폴더 안에서 찾는다.</summary>
        string? Find(string reported)
        {
            string name = reported[(reported.LastIndexOfAny(['/', '\\']) + 1)..];
            if (name.Length == 0 || name is "." or ".." || name.Contains(':'))
                return null;
            for (int i = Directory.GetDirectories(dir, "recup.*").Length; i >= 1; i--)
            {
                string f = Path.Combine(dir, $"recup.{i}", name);
                if (File.Exists(f))
                    return f;
            }

            return null;
        }

        static bool Finished(string full, long size)
        {
            try
            {
                if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                    return false;
                using var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read); // 누가 아직 쓰고 있으면 열리지 않는다
                return s.Length == size;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    internal static bool Inside(List<Extent> runs, long at)
    {
        int lo = 0, hi = runs.Count - 1;
        while (lo <= hi)
        {
            int m = (lo + hi) / 2;
            if (at < runs[m].Start)
                hi = m - 1;
            else if (at >= runs[m].Start + runs[m].Length)
                lo = m + 1;
            else
                return true;
        }

        return false;
    }
}
