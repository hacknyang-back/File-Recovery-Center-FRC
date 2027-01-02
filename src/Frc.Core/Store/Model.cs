namespace HackNyang.Frc.Store;

public enum Engine
{
    Tsk = 1,
    PhotoRec = 2,
    ExFatChain = 3,
    /// <summary>파일의 구조를 끝까지 따라가 찾은 것. PhotoRec처럼 내용으로 찾아 작업 폴더에 꺼내 둔다.</summary>
    Structure = 4
}

public enum FileKind
{
    Photo,
    Video,
    Document,
    Audio,
    Archive,
    Other
}

/// <summary>이름과 내용이 원래 한 파일이었는지. NTFS 기록은 확인됨, FAT32와 exFAT의 지운 파일은 추정.</summary>
public enum NameState
{
    Confirmed,
    Guessed,
    None
}

/// <summary>어디까지 검사했는지 적는 내부 8단계.</summary>
public enum CheckState
{
    NotChecked,
    FormatOnly,
    PreviewOnly,
    SamplePassed,
    FullPassed,
    PartlyDamaged,
    CannotOpen,
    CannotCheck
}

/// <summary>화면에 보이는 상태는 이 셋뿐이다.</summary>
public enum Shown
{
    Passed,
    Suspect,
    Unknown
}

public enum Relation
{
    SameStart,
    SameStartAndSize,
    SameExtents,
    SameContent
}

[Flags]
public enum Mark
{
    None = 0,
    OverlapsLive = 1,
    StartReused = 2,
    NameReused = 4,
    Skipped = 8,
    Risky = 16,
    AllZero = 32,
    OverlapsDeleted = 64,
    ChecksumOk = 128,
    LiveCopy = 256,
    ChainFound = 512,
    /// <summary>장치에서 읽지 못해 0으로 채운 자리가 들어 있다.</summary>
    Unread = 1024,
    /// <summary>내용으로 찾은 파일인데, 일부 자리를 지금 있는 파일이 쓰고 있다.</summary>
    CarvedOnLive = 2048,
    PossibleEarlierRevision = 4096,
    PdfLengthConflict = 8192,
    PdfAmbiguousTail = 16384,
    OpaqueMetadata = 32768,
    PdfTailPending = 65536,
    PdfTailReviewed = 131072
}

public readonly record struct Extent(long Start, long Length);
public sealed class Candidate
{
    public long Id { get; set; }
    public Engine Engine { get; set; }
    /// <summary>엔진이 준 이름 그대로. 화면과 저장에 쓰기 전에 반드시 SafeNames를 거친다.</summary>
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public FileKind Kind { get; set; }
    public NameState NameState { get; set; }
    public bool Deleted { get; set; }
    public long Size { get; set; }
    public DateTime? Modified { get; set; }
    public DateTime? Taken { get; set; }
    public string? Camera { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Duration { get; set; }
    public string? Codec { get; set; }
    public long Start { get; set; } = -1;
    /// <summary>TSK 메타데이터 주소("40-128-3"). 바이트 위치만으로 못 꺼낼 때 icat에 준다.</summary>
    public string? Inode { get; set; }
    public long FsOffset { get; set; }
    public string? Stage { get; set; }
    public string? Sha256 { get; set; }
    public CheckState State { get; set; }
    public string? Reason { get; set; }
    public string? Tool { get; set; }
    public string? RawMessage { get; set; }
    public Mark Marks { get; set; }
    public long Group { get; set; }
    public int GroupSize { get; set; }
    public int SameContent { get; set; }
    public bool Selected { get; set; }
    public string? Saved { get; set; }
    public Shown Shown => Of(State);
    public bool PhotoOnly => Shown == Shown.Passed && Marks.HasFlag(Mark.OpaqueMetadata);
    public string DisplayLabel => PhotoOnly ? "사진만 판독" : Label(Shown);
    /// <summary>이름 기록이 아니라 내용으로 찾았는지.</summary>
    public bool Carved => Engine is Engine.PhotoRec or Engine.Structure;
    public string Extension => Path.GetExtension(Name).ToLowerInvariant();

    public static Shown Of(CheckState s) => s switch
    {
        CheckState.FullPassed => Shown.Passed,
        CheckState.PartlyDamaged or CheckState.CannotOpen => Shown.Suspect,
        _ => Shown.Unknown,
    };
    public static string Label(Shown s) => s switch
    {
        Shown.Passed => "검사 통과",
        Shown.Suspect => "손상 의심",
        _ => "확인 못 함"
    };
}

public static class Kinds
{
    static readonly Dictionary<string, FileKind> Map = Build();
    static Dictionary<string, FileKind> Build()
    {
        var d = new Dictionary<string, FileKind>(StringComparer.OrdinalIgnoreCase);
        void Add(FileKind k, string list)
        {
            foreach (var e in list.Split(' '))
                d["." + e] = k;
        }

        Add(FileKind.Photo, "jpg jpeg jpe png gif bmp tif tiff webp heic heif avif cr2 cr3 crw nef nrw arw srf sr2 raf orf rw2 dng pef srw x3f psd svg ico");
        Add(FileKind.Video, "mp4 mov m4v mkv avi wmv webm mpg mpeg mts m2ts ts 3gp 3g2 flv vob mxf insv lrv braw");
        Add(FileKind.Document, "pdf doc docx xls xlsx ppt pptx hwp hwpx txt rtf csv md odt ods odp epub html htm xml json log docm xlsm pptm eml msg");
        Add(FileKind.Audio, "mp3 wav flac aac m4a ogg opus wma aiff aif mid amr");
        Add(FileKind.Archive, "zip 7z rar gz bz2 xz tar cab iso jar apk");
        return d;
    }

    public static FileKind Of(string name) => Map.GetValueOrDefault(Path.GetExtension(name), FileKind.Other);
    public static string Label(FileKind k) => k switch
    {
        FileKind.Photo => "사진",
        FileKind.Video => "영상",
        FileKind.Document => "문서",
        FileKind.Audio => "음악",
        FileKind.Archive => "압축",
        _ => "기타"
    };
}
