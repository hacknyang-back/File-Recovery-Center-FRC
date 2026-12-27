using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace HackNyang.Frc.Check;
/// <summary>사진 속 촬영 날짜와 카메라 이름만 읽는다. 위치 정보(GPS)는 일부러 읽지 않는다.</summary>
public static class Exif
{
    public static (DateTime? Taken, string? Camera) Read(ReadOnlySpan<byte> t)
    {
        if (t.Length < 8)
            return default;
        bool le = t[0] == 'I' && t[1] == 'I';
        if (!le && !(t[0] == 'M' && t[1] == 'M'))
            return default;
        string? make = null, model = null, when = null, whenBase = null;
        long sub = 0;
        uint U32(ReadOnlySpan<byte> s, int at) => le ? BinaryPrimitives.ReadUInt32LittleEndian(s[at..]) : BinaryPrimitives.ReadUInt32BigEndian(s[at..]);
        int U16(ReadOnlySpan<byte> s, int at) => le ? BinaryPrimitives.ReadUInt16LittleEndian(s[at..]) : BinaryPrimitives.ReadUInt16BigEndian(s[at..]);
        if (U16(t, 2) != 42)
            return default;
        long at = U32(t, 4);
        for (int pass = 0; pass < 2 && at >= 8; pass++)
        {
            if (at + 2 > t.Length)
                break;
            int n = U16(t, (int)at);
            for (int i = 0; i < n && at + 2 + (i + 1) * 12 <= t.Length; i++)
            {
                var e = t.Slice((int)at + 2 + i * 12, 12);
                int tag = U16(e, 0), type = U16(e, 2);
                long count = U32(e, 4);
                if (tag == 0x8769)
                {
                    sub = U32(e, 8);
                    continue;
                }

                if (type != 2 || count is < 1 or > 256 || tag is not (0x010F or 0x0110 or 0x0132 or 0x9003))
                    continue;
                long pos = count <= 4 ? at + 2 + i * 12 + 8 : U32(e, 8);
                if (pos + count > t.Length)
                    continue;
                string s = Clean(Encoding.UTF8.GetString(t.Slice((int)pos, (int)count)));
                if (tag == 0x010F)
                    make = s;
                else if (tag == 0x0110)
                    model = s;
                else if (tag == 0x0132)
                    whenBase = s;
                else
                    when = s;
            }

            at = sub;
            sub = 0;
        }

        DateTime? taken = DateTime.TryParseExact(when ?? whenBase, "yyyy:MM:dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year is > 1980 and < 2100 ? d : null;
        string? camera = string.IsNullOrEmpty(model) ? make : string.IsNullOrEmpty(make) || model.StartsWith(make.Split(' ')[0], StringComparison.OrdinalIgnoreCase) ? model : make + " " + model;
        return (taken, string.IsNullOrWhiteSpace(camera) ? null : camera);
    }

    /// <summary>작은 미리보기 JPEG의 자리와 크기. 적혀 있지 않거나 조각을 벗어나면 없다.</summary>
    internal static (int At, int Size)? Thumb(ReadOnlySpan<byte> t)
    {
        if (t.Length < 8 || !(t[0] == 'I' && t[1] == 'I' || t[0] == 'M' && t[1] == 'M'))
            return null;
        bool le = t[0] == 'I';
        uint U32(ReadOnlySpan<byte> s, long at) => le ? BinaryPrimitives.ReadUInt32LittleEndian(s[(int)at..]) : BinaryPrimitives.ReadUInt32BigEndian(s[(int)at..]);
        int U16(ReadOnlySpan<byte> s, long at) => le ? BinaryPrimitives.ReadUInt16LittleEndian(s[(int)at..]) : BinaryPrimitives.ReadUInt16BigEndian(s[(int)at..]);
        long first = U32(t, 4);
        if (U16(t, 2) != 42 || first + 2 > t.Length)
            return null;
        long next = first + 2 + U16(t, first) * 12;
        if (next + 4 > t.Length)
            return null;
        long second = U32(t, next), at = 0, size = 0;
        if (second < 8 || second + 2 > t.Length)
            return null;
        for (int i = 0, n = U16(t, second); i < n && second + 2 + (i + 1) * 12 <= t.Length; i++)
        {
            long e = second + 2 + i * 12;
            if (U16(t, e) == 0x0201)
                at = U32(t, e + 8);
            else if (U16(t, e) == 0x0202)
                size = U32(t, e + 8);
        }

        return at >= 8 && size > 0 && at + size <= t.Length ? ((int)at, (int)size) : null;
    }

    /// <summary>파일 속 글자를 화면에 올리기 전에 제어 글자와 방향을 뒤집는 글자를 뺀다.</summary>
    internal static string Clean(string s)
    {
        int z = s.IndexOf('\0');
        if (z >= 0)
            s = s[..z];
        return new string([.. s.Where(c => !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.Format or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate)).Take(80)]).Trim();
    }
}
