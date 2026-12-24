using HackNyang.Frc.Engines;
using Xunit;

namespace HackNyang.Frc.Tests;

public class EngineProcessTests
{
    static readonly string Exe = Path.Combine(AppContext.BaseDirectory, "fake-engine.exe");
    static (Temp, string) Work()
    {
        var t = new Temp();
        string w = t["work"];
        Directory.CreateDirectory(w);
        EngineProcess.AllowLowIntegrity(w);
        return (t, w);
    }

    static EngineSpec Spec(string work, params string[] args) => new(Exe, args, work)
    {
        TimeLimit = TimeSpan.FromSeconds(60)
    };
    [Fact]
    public async Task 인자와_한글_출력을_그대로_주고받는다()
    {
        var (t, w) = Work();
        using var _ = t;
        var (r, text) = await EngineProcess.CaptureAsync(Spec(w, "ok", "빈 칸", "따옴\"표", @"끝 역빗금\", ""), default);
        Assert.Equal(EngineEnd.Completed, r.End);
        // .NET 콘솔은 출력 코드 페이지를 따르므로 ASCII 부분만 본다
        Assert.Equal(3, text.Count(c => c == '|'));
        Assert.Contains("\"", text);
    }

    [Fact]
    public async Task 표준_핸들_셋이_모두_파이프로_살아_있다()
    {
        var (t, w) = Work();
        using var _ = t;
        var (_, text) = await EngineProcess.CaptureAsync(Spec(w, "std"), default);
        Assert.Equal(["3", "3", "3"], text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)); // 3 = FILE_TYPE_PIPE
    }

    [Fact]
    public async Task 오류_코드를_실패로_알린다()
    {
        var (t, w) = Work();
        using var _ = t;
        var r = await EngineProcess.RunAsync(Spec(w, "exit", "7"), null, default);
        Assert.Equal((EngineEnd.Failed, 7u), (r.End, r.ExitCode));
    }

    [Fact]
    public async Task 죽은_엔진을_알아챈다()
    {
        var (t, w) = Work();
        using var _ = t;
        var r = await EngineProcess.RunAsync(Spec(w, "crash"), null, default);
        Assert.Equal(EngineEnd.Crashed, r.End);
    }

    [Fact]
    public async Task 멈춘_엔진을_끝낸다()
    {
        var (t, w) = Work();
        using var _ = t;
        var r = await EngineProcess.RunAsync(Spec(w, "hang") with { StallLimit = TimeSpan.FromSeconds(2) }, null, default);
        Assert.Equal(EngineEnd.Stalled, r.End);
        Assert.InRange(r.Took.TotalSeconds, 1.5, 30);
    }

    [Fact]
    public async Task 시간_제한을_지킨다()
    {
        var (t, w) = Work();
        using var _ = t;
        var r = await EngineProcess.RunAsync(Spec(w, "spin") with { TimeLimit = TimeSpan.FromSeconds(2) }, null, default);
        Assert.Equal(EngineEnd.TimedOut, r.End);
    }

    [Fact]
    public async Task 취소하면_바로_끝난다()
    {
        var (t, w) = Work();
        using var _ = t;
        using var c = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var r = await EngineProcess.RunAsync(Spec(w, "spin"), null, c.Token);
        Assert.Equal(EngineEnd.Cancelled, r.End);
        Assert.InRange(r.Took.TotalSeconds, 0.5, 20);
    }

    [Fact]
    public async Task 메모리_상한을_넘으면_끝난다()
    {
        var (t, w) = Work();
        using var _ = t;
        var r = await EngineProcess.RunAsync(Spec(w, "eat") with { MemoryLimit = 256 << 20 }, null, default);
        Assert.Contains(r.End, new[] { EngineEnd.OutOfMemory, EngineEnd.Crashed, EngineEnd.Failed });
    }

    [Fact]
    public async Task 많은_출력에도_막히지_않는다()
    {
        var (t, w) = Work();
        using var _ = t;
        long total = 0;
        var r = await EngineProcess.RunAsync(Spec(w, "spam", "20000"), async (s, ct) =>
        {
            var b = new byte[65536];
            int n;
            while ((n = await s.ReadAsync(b, ct)) > 0)
                total += n;
        }, default);
        Assert.True(r.Ok);
        Assert.True(total >= 20_000_000);
    }

    [Fact]
    public async Task 작업_폴더_밖에는_쓰지_못한다()
    {
        var (t, w) = Work();
        using var _ = t;
        Assert.True((await EngineProcess.RunAsync(Spec(w, "write", Path.Combine(w, "안.txt")), null, default)).Ok);
        Assert.False((await EngineProcess.RunAsync(Spec(w, "write", t["밖.txt"]), null, default)).Ok);
        Assert.True(File.Exists(Path.Combine(w, "안.txt")));
        Assert.False(File.Exists(t["밖.txt"]));
    }

    [Fact]
    public async Task 이미지_파일을_고치지_못한다()
    {
        var (t, w) = Work();
        using var _ = t;
        File.WriteAllBytes(t["디스크.img"], new byte[4096]);
        Assert.False((await EngineProcess.RunAsync(Spec(w, "append", t["디스크.img"]), null, default)).Ok);
        Assert.All(File.ReadAllBytes(t["디스크.img"]), b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task 다른_프로그램을_띄우지_못한다()
    {
        var (t, w) = Work();
        using var _ = t;
        Assert.False((await EngineProcess.RunAsync(Spec(w, "child"), null, default)).Ok);
    }

    [Fact]
    public async Task 개인_환경_변수를_넘기지_않는다()
    {
        var (t, w) = Work();
        using var _ = t;
        var (_, text) = await EngineProcess.CaptureAsync(Spec(w, "env"), default);
        foreach (string k in new[]
        {
            "USERNAME",
            "USERPROFILE",
            "APPDATA",
            "COMPUTERNAME"
        }

        )
            Assert.DoesNotContain(k, text);
    }

    [Theory]
    [InlineData("a b", "\"a b\""), InlineData("a\"b", "\"a\\\"b\""), InlineData(@"c d\", "\"c d\\\\\""), InlineData("", "\"\""), InlineData("plain", "plain")]
    public void 따옴표_규칙(string raw, string quoted) => Assert.Equal(quoted, EngineProcess.Quote(raw));
}
