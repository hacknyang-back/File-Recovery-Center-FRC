using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace HackNyang.Frc.Learn;

public sealed record PracticeAnswer(string Name, string What, string Expect, string Sha256);
/// <summary>연습용 USB 이미지. 진짜 USB 없이 지우기, 조각나기, 덮어쓰기를 모두 겪은 파일들을 담는다.</summary>
public static class Practice
{
    public const string FileName = "practice.img";
    public const long Size = 48L << 20;
    /// <param name = "photos">사진 네 장(JPEG). 화면 프로그램이 그 자리에서 그려 준다.</param>
    public static List<PracticeAnswer> Create(string path, IReadOnlyList<byte[]> photos)
    {
        if (photos.Count < 4)
            throw new ArgumentException("사진 네 장이 필요합니다.");
        var list = new List<PracticeAnswer>();
        void Answer(string name, byte[] data, string what, string expect) => list.Add(new PracticeAnswer(name, what, expect, Convert.ToHexStringLower(SHA256.HashData(data))));
        byte[] note = Encoding.UTF8.GetBytes("복구냥 연습 메모\n중요한 파일은 두 군데에 보관하기.\n"), doc = Docx("복구냥 연습 보고서"), fresh = Noise(photos[2].Length, 7);
        using var f = new ImageForge(path, ForgeFs.Fat32, Size);
        f.Write(@"여행\바다.jpg", photos[0]);
        f.Write(@"여행\산.jpg", photos[1], 3, 2);
        f.Write(@"여행\고양이.jpg", photos[2]);
        f.Write(@"문서\보고서.docx", doc);
        f.Write(@"문서\메모.txt", note);
        f.Write("남아 있는 사진.jpg", photos[3]);
        foreach (string d in new[]
        {
            @"여행\바다.jpg",
            @"여행\산.jpg",
            @"여행\고양이.jpg",
            @"문서\보고서.docx",
            @"문서\메모.txt"
        }

        )
            f.Delete(d);
        f.Overwrite(@"여행\고양이.jpg", fresh.AsSpan(0, fresh.Length / 2 / 512 * 512));
        Answer("바다.jpg", photos[0], "한 덩어리로 저장했다가 지웠습니다.", "이름도 내용도 그대로 나오고, 끝까지 풀어 봐서 \"검사 통과\"가 붙습니다.");
        Answer("산.jpg", photos[1], "세 조각으로 나뉘어 저장됐다가 지워졌습니다.", "FAT32는 지울 때 조각의 순서 기록을 비웁니다. 이름은 나와도 내용이 섞여 \"손상 의심\"이 됩니다.");
        Answer("고양이.jpg", photos[2], "지운 뒤 그 자리의 절반을 다른 내용이 덮었습니다.", "이름과 크기는 맞지만 내용이 다릅니다. \"손상 의심\"이 됩니다.");
        Answer("보고서.docx", doc, "한 덩어리로 저장했다가 지웠습니다.", "문서 안의 확인 값(CRC)까지 맞아 \"검사 통과\"가 됩니다.");
        Answer("메모.txt", note, "한 덩어리로 저장했다가 지웠습니다.", "글자 파일은 맞는지 확인할 값이 없어 내용이 온전해도 \"확인 못 함\"입니다.");
        return list;
    }

    static byte[] Noise(int n, int seed)
    {
        var b = new byte[n];
        new Random(seed).NextBytes(b);
        return b;
    }

    static byte[] Docx(string text)
    {
        using var m = new MemoryStream();
        using (var z = new ZipArchive(m, ZipArchiveMode.Create, true))
        {
            void P(string n, string x)
            {
                using var s = z.CreateEntry(n).Open();
                s.Write(Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + x));
            }

            P("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            P("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            P("word/document.xml", $"<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>");
        }

        return m.ToArray();
    }
}
