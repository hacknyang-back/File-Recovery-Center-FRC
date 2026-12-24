using HackNyang.Frc.Engines;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

public sealed record QuickResult(EngineResult Engine, IReadOnlyList<Partition> Partitions, long Found, int SecondCandidates)
{
    public bool NoFileSystem => Partitions.Count == 0;
    public string Message => Engine.End == EngineEnd.Cancelled ? "빠른 검색을 멈췄습니다." : NoFileSystem ? "이 원본에서 읽을 수 있는 파일시스템을 찾지 못했습니다. 정밀 검색은 할 수 있습니다." : Engine.Ok ? $"빠른 검색이 끝났습니다. 지운 파일 기록 {Text.Count(Found)}개를 찾았습니다." : $"빠른 검색이 끝까지 가지 못했습니다. {Engine.Describe()} 그때까지 찾은 {Text.Count(Found)}개는 볼 수 있습니다.";
}

public static class QuickSearch
{
    /// <summary>지운 기록에서 이름과 자리를 찾고, exFAT이면 FAT 사슬을 따라간 두 번째 후보를 붙인다.</summary>
    public static async Task<QuickResult> RunAsync(EngineCatalog engines, SourceReader src, Workspace ws, IProgress<long>? progress, CancellationToken cancel)
    {
        var (r, parts, found) = await new TskEngine(engines).ListAsync(src, ws, progress, cancel).ConfigureAwait(false);
        int second = 0;
        foreach (var p in parts.Where(p => p.IsExFat))
            second += ExFatChain.AddCandidates(src, ws.Store, p, cancel);
        TskEngine.MarkOverlaps(ws.Store, Engine.Tsk);
        if (second > 0)
            TskEngine.MarkOverlaps(ws.Store, Engine.ExFatChain);
        ws.Store.LinkByStart();
        ws.Store.Log("quick", $"파일시스템 {string.Join(", ", parts.Select(p => p.Name))} 지운 기록 {found} 두 번째 후보 {second}");
        return new QuickResult(r, parts, found, second);
    }
}
