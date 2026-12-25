using HackNyang.Frc.Engines;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

/// <param name = "Read">엔진이 원본을 읽어 보고 결과를 남겼는지. 아니면 "파일시스템이 없다"고 말할 근거가 없다.</param>
public sealed record QuickResult(EngineResult Engine, IReadOnlyList<Partition> Partitions, long Found, int SecondCandidates, bool Read = false)
{
    /// <summary>찾는 도중에 장치가 사라졌다. 엔진은 이때도 정상으로 끝났다고 한다.</summary>
    public bool Lost { get; init; }
    /// <summary>장치는 그대로 있지만 엔진이 읽지 못한 곳이 있다.</summary>
    public bool Holes { get; init; }
    public bool NoFileSystem => Read && Partitions.Count == 0;
    /// <summary>끝까지 했는지. 아니면 다시 할 수 있다.</summary>
    public bool Done => !Lost && Read && (Engine.Ok || NoFileSystem);

    public string Message => Lost ? "찾는 도중에 원본 장치의 연결이 끊겨 빠른 검색을 멈췄습니다. 어디까지 읽었는지 알 수 없어 이번 결과는 버렸습니다." : Engine.End == EngineEnd.Cancelled ? "빠른 검색을 멈췄습니다. 이름 기록은 끝까지 읽어야 목록을 만들 수 있어 이번에는 찾은 것이 없습니다." : NoFileSystem ? "이 원본에서 읽을 수 있는 파일시스템을 찾지 못했습니다. 정밀 검색은 할 수 있습니다." : Done ? $"빠른 검색이 끝났습니다. 지운 파일 기록 {Text.Count(Found)}개를 찾았습니다.{(Holes ? " 장치에서 읽지 못한 곳이 있어 빠진 파일이 있을 수 있습니다." : "")}" : $"빠른 검색이 끝까지 가지 못했습니다. {(Engine.Ok ? "검색 프로그램이 원본을 읽지 못했습니다." : Engine.Describe())} {(Found > 0 ? $"그때까지 찾은 {Text.Count(Found)}개는 볼 수 있습니다." : "다시 해 보거나, 정밀 검색으로 찾을 수 있습니다.")}";
}

public static partial class QuickSearch
{
    /// <summary>tsk_loaddb가 장치를 읽다가 Windows 오류를 만났을 때 남기는 글. 예: raw_read: file "\\.\F:" offset: 0 read len: 512 - 433</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"raw_read: file "".*"" offset: \d+ read len: \d+ - \d+")]
    internal static partial System.Text.RegularExpressions.Regex ReadError();
    /// <summary>
    /// 지운 기록에서 이름과 자리를 찾고, exFAT이면 FAT 사슬을 따라간 두 번째 후보를 붙인다.
    /// 중간에 멈추면 이번에 적은 것을 모두 지운다. 자리 표시가 덜 된 목록은 덮어쓴 파일을 멀쩡하다고 보이게 하기 때문이다.
    /// </summary>
    public static async Task<QuickResult> RunAsync(EngineCatalog engines, SourceReader src, Workspace ws, IProgress<long>? progress, CancellationToken cancel, IReadOnlyList<Extent>? unread = null, Action<long>? onRead = null)
    {
        ws.Store.Remove(Engine.Tsk, Engine.ExFatChain); // 앞서 멈추거나 실패한 검색이 남긴 것
        bool whole = false;
        try
        {
            var (r, parts, found) = await new TskEngine(engines).ListAsync(src, ws, progress, cancel, onRead).ConfigureAwait(false);
            QuickResult Gone()
            {
                ws.Store.Log("quick", "도중에 장치 연결이 끊김");
                return new QuickResult(r, [], 0, 0) { Lost = true };
            }

            if (r.End != EngineEnd.Cancelled && !src.StillThere())
                return Gone(); // whole이 거짓이라 이번에 적은 목록은 지워진다
            int second = 0;
            try
            {
                foreach (var p in (parts ?? []).Where(p => p.IsExFat))
                    second += ExFatChain.AddCandidates(src, ws.Store, p, cancel);
            }
            catch (SourceLostException)
            {
                return Gone();
            }

            TskEngine.MarkOverlaps(ws.Store, Engine.Tsk, unread);
            if (second > 0)
                TskEngine.MarkOverlaps(ws.Store, Engine.ExFatChain, unread);
            ws.Store.LinkByStart();
            whole = true;
            ws.Store.Log("quick", $"파일시스템 {string.Join(", ", (parts ?? []).Select(p => p.Name))} 지운 기록 {found} 두 번째 후보 {second}");
            return new QuickResult(r, parts ?? [], found, second, parts is not null) { Holes = src.IsDevice && ReadError().IsMatch(r.StdErr) };
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new QuickResult(new EngineResult(EngineEnd.Cancelled, 0, TimeSpan.Zero, "", 0, 0), [], 0, 0);
        }
        finally
        {
            if (!whole)
                ws.Store.Remove(Engine.Tsk, Engine.ExFatChain);
        }
    }
}
