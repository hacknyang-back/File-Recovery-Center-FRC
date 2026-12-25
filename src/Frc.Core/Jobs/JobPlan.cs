using System.Text.Json;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Jobs;

public enum Situation
{
    Deleted,
    Formatted,
    WontOpen,
    Vanished,
    NotSure
}

public enum Method
{
    Direct,
    Preserve
}

public static class Situations
{
    public static string Label(Situation s) => s switch
    {
        Situation.Deleted => "파일을 지웠어요",
        Situation.Formatted => "포맷했어요",
        Situation.WontOpen => "드라이브가 안 열려요",
        Situation.Vanished => "드라이브가 사라졌어요",
        _ => "잘 모르겠어요"
    };
    /// <summary>빠른 검색 뒤에 정밀 검색까지 이어서 권하는 상황인지.</summary>
    public static bool WantsDeep(Situation s) => s is Situation.Formatted or Situation.WontOpen or Situation.Vanished;
}

/// <summary>작업 하나가 무엇을 어떻게 찾는지. 작업 폴더의 결과 목록에 함께 적혀 다시 열 때 쓰인다.</summary>
public sealed record JobPlan(Situation Situation, Method Method, string SourceName, long SourceLength, IReadOnlyList<FileKind> Kinds)
{
    /// <summary>처음부터 이미지 파일에서 찾는 작업이면 그 경로.</summary>
    public string? ImagePath { get; init; }
    public DateTime? ImageTime { get; init; }
    public string? Letter { get; init; }
    public int DiskNumber { get; init; } = -1;
    public int SectorSize { get; init; } = 512;
    public string? BlockKey { get; init; }
    public string? Fingerprint { get; init; }
    public bool Ssd { get; init; }
    public bool Practice { get; init; }
    public bool IsDevice => ImagePath is null;

    public string ToJson() => JsonSerializer.Serialize(this);
    public static JobPlan? FromJson(string? s)
    {
        try
        {
            return s is null ? null : JsonSerializer.Deserialize<JobPlan>(s);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JobPlan ForImage(string path, Situation s, IReadOnlyList<FileKind> kinds)
    {
        using var r = SourceReader.OpenImage(path);
        return new JobPlan(s, Method.Direct, Path.GetFileName(path), r.Length, kinds)
        {
            ImagePath = r.Path,
            ImageTime = File.GetLastWriteTimeUtc(r.Path)
        };
    }

    public static JobPlan ForDevice(DiskInfo d, VolumeInfo? v, Situation s, Method m, IReadOnlyList<FileKind> kinds) => new(s, m, DeviceText.Name(d, v), v?.Size ?? d.Size, kinds)
    {
        Letter = v?.Letter,
        DiskNumber = d.Number,
        SectorSize = d.SectorSize,
        BlockKey = d.BlockKey,
        Fingerprint = d.Fingerprint,
        Ssd = d.LooksSsd
    };
    public SourceRef Protects() => ImagePath is { } i ? SourceRef.Image(i, null) : new SourceRef(BlockKey ?? throw new IOException("원본 장치를 확인할 수 없습니다."), Letter, []);
}

public static class DeviceText
{
    public static string Name(DiskInfo d, VolumeInfo? v) => $"{d.KindName} {Title(d, v)} {Text.Size(v?.Size ?? d.Size)}";
    /// <summary>드라이브에 붙인 이름. 탐색기에 보이는 이름이라 어느 장치인지 알아보기 쉽다. 장치에 적힌 글자이므로 믿지 않고 보이는 글자로 바꾼다.</summary>
    public static string? Label(VolumeInfo? v) => string.IsNullOrWhiteSpace(v?.Label) ? null : JobReport.SafeText(v.Label.Trim());
    public static string Title(DiskInfo d, VolumeInfo? v) => (Label(v) ?? d.Model) + (v?.Letter is { } l ? $" ({l.TrimEnd('\\')})" : "");
    public static string HealthLabel(Health h) => h switch
    {
        Health.Good => "양호",
        Health.Warning => "주의",
        _ => "확인 못 함"
    };
    public enum Block
    {
        None,
        Locked,
        System,
        Failing,
        Undeterminable
    }

    /// <summary>이 장치를 고를 수 있는지와 까닭.</summary>
    public static (Block Why, string? Text) Judge(DiskInfo d, VolumeInfo? v) => d.IsSystem ? (Block.System, "지금 사용 중인 Windows 디스크입니다. 이 판에서는 고를 수 없습니다. 이 디스크를 다른 PC에 연결해 찾아 주세요.") : v?.Locked == true ? (Block.Locked, "잠겨 있습니다. Windows 탐색기에서 잠금을 해제한 뒤 새로 고침을 눌러 주세요.") : d.Undeterminable ? (Block.Undeterminable, d.Identified ? "가상 디스크나 저장소 공간은 이 판에서 지원하지 않습니다." : "장치의 이름이나 크기를 읽지 못했습니다. 뺐다가 다시 꽂은 뒤 새로 고침을 눌러 주세요.") : d.Health == Health.Warning ? (Block.Failing, "상태 주의: 고장이 의심됩니다.") : (Block.None, null);
    /// <summary>방식 권장. 용량 숫자 하나로 정하지 않고 상황과 장치로 정한다.</summary>
    public static (Method Method, string Reason) Recommend(DiskInfo d, Situation s) => !d.External ? (Method.Preserve, "내장 디스크는 이 판에서 복사본을 만들어 찾습니다.") : Situations.WantsDeep(s) ? (Method.Preserve, "포맷했거나 열리지 않는 장치는 여러 번 읽지 않는 편이 안전합니다.") : (Method.Direct, "지운 파일은 빠른 검색으로 먼저 찾아볼 수 있습니다. 다시 구할 수 없는 자료라면 원본 보존 복구를 권합니다.");
    /// <summary>장치를 바로 읽는 방식은 일반 권한으로 열 수 있는 이동식 드라이브에만 준다.</summary>
    public static bool CanDirect(DiskInfo d, VolumeInfo? v) => d.External && d.Removable && v?.Letter is not null && d.Health != Health.Warning;
}
