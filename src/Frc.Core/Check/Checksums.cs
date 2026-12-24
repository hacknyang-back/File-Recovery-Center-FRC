using System.Buffers.Binary;

namespace HackNyang.Frc.Check;
/// <summary>ZIP과 PNG가 쓰는 CRC-32. 한 번에 8바이트씩 계산한다.</summary>
public struct Crc32()
{
    static readonly uint[][] T = Build();
    static uint[][] Build()
    {
        var t = new uint[8][];
        for (int i = 0; i < 8; i++)
            t[i] = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            t[0][n] = c;
        }

        for (int n = 0; n < 256; n++)
            for (int k = 1; k < 8; k++)
                t[k][n] = t[0][t[k - 1][n] & 0xFF] ^ (t[k - 1][n] >> 8);
        return t;
    }

    uint _c = 0xFFFFFFFF;
    public readonly uint Value => ~_c;

    public void Add(ReadOnlySpan<byte> d)
    {
        uint c = _c;
        uint[] a = T[7], b = T[6], e = T[5], f = T[4], g = T[3], h = T[2], i = T[1], j = T[0];
        while (d.Length >= 8)
        {
            uint x = BinaryPrimitives.ReadUInt32LittleEndian(d) ^ c, y = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]);
            c = a[x & 0xFF] ^ b[(x >> 8) & 0xFF] ^ e[(x >> 16) & 0xFF] ^ f[x >> 24] ^ g[y & 0xFF] ^ h[(y >> 8) & 0xFF] ^ i[(y >> 16) & 0xFF] ^ j[y >> 24];
            d = d[8..];
        }

        foreach (byte v in d)
            c = j[(c ^ v) & 0xFF] ^ (c >> 8);
        _c = c;
    }

    public static uint Of(ReadOnlySpan<byte> d)
    {
        var c = new Crc32();
        c.Add(d);
        return c.Value;
    }
}

/// <summary>zlib 묶음 끝에 붙는 확인 값.</summary>
public struct Adler32()
{
    uint _a = 1, _b;
    public readonly uint Value => _b << 16 | _a;

    public void Add(ReadOnlySpan<byte> d)
    {
        uint a = _a, b = _b;
        while (d.Length > 0)
        {
            int n = Math.Min(d.Length, 5552);
            foreach (byte v in d[..n])
            {
                a += v;
                b += a;
            }

            a %= 65521;
            b %= 65521;
            d = d[n..];
        }

        _a = a;
        _b = b;
    }
}
