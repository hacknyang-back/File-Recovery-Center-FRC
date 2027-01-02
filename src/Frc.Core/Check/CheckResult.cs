using HackNyang.Frc.Store;

namespace HackNyang.Frc.Check;

public sealed record MediaInfo(int Width = 0, int Height = 0, DateTime? Taken = null, string? Camera = null, double Duration = 0, string? Codec = null);
/// <summary>검사 하나의 결과. Checksum은 파일 안의 확인 값(CRC, Adler)이 모두 맞았다는 강한 증거다.</summary>
public sealed record CheckResult(CheckState State, string Reason, string Tool, bool Checksum = false, MediaInfo? Media = null, string? Raw = null)
{
    public bool OpaqueMetadata { get; init; }
    internal bool PdfLine { get; init; }
    public const string PassedNote = "파일 전체를 검사했고 오류가 없었습니다. 다만 지워지기 전과 완전히 같은지는 알 수 없습니다.";
    public static CheckResult Pass(string tool, bool checksum, MediaInfo? m = null) => new(CheckState.FullPassed, PassedNote, tool, checksum, m);
    public static CheckResult Damaged(string tool, string why, MediaInfo? m = null) => new(CheckState.PartlyDamaged, why, tool, false, m);
    public static CheckResult Broken(string tool, string why) => new(CheckState.CannotOpen, why + " 저장해도 쓸 수 없을 가능성이 높습니다.", tool);
    public static CheckResult Unsure(string tool, string why, MediaInfo? m = null) => new(CheckState.SamplePassed, why, tool, false, m);
    public static CheckResult CannotCheck(string tool, string why, MediaInfo? m = null) => new(CheckState.CannotCheck, why, tool, false, m);
}
