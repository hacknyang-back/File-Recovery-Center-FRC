using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace HackNyang.Frc.Learn;

public sealed record PracticeAnswer(string Name, string What, string Expect, string Sha256, string? Folder = null);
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

    public static List<PracticeAnswer> Trip(string path, IReadOnlyList<byte[]> photos, byte[] small)
    {
        using var f = new ImageForge(path, ForgeFs.Fat32, Size);
        var list = new List<PracticeAnswer>();
        void Put(string folder, string name, byte[] data, string what, string expect, byte[]? original = null)
        {
            f.Write(folder + "\\" + name, data);
            list.Add(new(name, what, expect, Convert.ToHexStringLower(SHA256.HashData(original ?? data)), folder));
        }
        Put("여름", "여행.jpg", photos[0], "첫날 바다입니다.", "다음 날 사진과 이름이 같아도 두 사진을 모두 저장할 수 있습니다.");
        Put("가을", "여행.jpg", photos[1], "다음 날 산입니다.", "같은 이름의 바다와 나란히 비교해 보세요.");
        Put("여름", "고양이.jpg", photos[2], "지운 자리에 다른 자료가 쓰였습니다.", "같은 이름과 크기가 남아도 사라진 픽셀은 알 수 없습니다.");
        Put("가을", "별.jpg", photos[3], "원래 내용이 남아 있습니다.", "사진 아래쪽까지 확대해 보세요.");
        // Synthetic TIFF/EP envelope with just an IFD1 JPEG, no sensor data.
        using var raw = new MemoryStream();
        using (var w = new BinaryWriter(raw, Encoding.UTF8, true))
        {
            w.Write("II"u8); w.Write((ushort)42); w.Write(8); w.Write((ushort)0); w.Write(14);
            w.Write((ushort)2);
            foreach (var (tag, value) in new[] { (513,44), (514,small.Length) })
            {
                w.Write((ushort)tag); w.Write((ushort)4); w.Write(1); w.Write(value);
            }
            w.Write(0); w.Write(small);
        }
        Put("가을", "작은사진.dng", raw.ToArray(), "카메라의 작은 미리보기만 남긴 모형입니다.", "원본 해상도로 출력할 수 없습니다.", [.. raw.ToArray(), .. photos[4]]);
        byte[] old = Itinerary();
        Put("가을", "일정.pdf", old, "최종 일정이 사라지고 이전 판만 남았습니다.", "열린다는 사실만으로 마지막 편집본인지 알 수 없습니다.", [.. old, .. "% later edit\n"u8]);
        foreach (var a in list) f.Delete(a.Folder + "\\" + a.Name);
        f.Overwrite(@"여름\고양이.jpg", Noise(photos[2].Length / 2, 23));
        return list;
    }

    static byte[] Itinerary()
    {
        const string text = "BT /F1 20 Tf 40 360 Td (Day 1 - beach / draft) Tj ET\n";
        var b = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (string body in new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 500] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {text.Length} >>\nstream\n{text}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"
        })
        {
            offsets.Add(b.Length);
            b.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        int x = b.Length;
        b.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (int at in offsets) b.Append($"{at:D10} 00000 n \n");
        b.Append($"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{x}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(b.ToString());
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
