using Microsoft.Win32.SafeHandles;
using HackNyang.Frc.Native;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.Jobs;

public sealed class UnsupportedImageException(string message) : IOException(message);
/// <summary>원본을 읽는 손. 읽기 전용으로만 열고, 여는 동안 다른 프로그램이 이미지에 쓰지 못하게 막는다.</summary>
public sealed class SourceReader : IDisposable
{
    readonly SafeFileHandle _h;
    readonly int _sector;
    public string Path { get; }
    public long Length { get; }
    public bool IsDevice { get; }
    public int Sector => _sector;

    SourceReader(string path, SafeFileHandle h, long length, int sector, bool device)
    {
        Path = path;
        _h = h;
        Length = length;
        _sector = sector;
        IsDevice = device;
    }

    public static SourceReader OpenImage(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        if (full.StartsWith(@"\\.\", StringComparison.Ordinal) || full.StartsWith(@"\\?\", StringComparison.Ordinal))
            throw new UnsupportedImageException("이미지 파일만 열 수 있습니다.");
        // 공유에 Write가 없으므로 이 핸들이 열려 있는 동안 엔진을 포함한 누구도 이미지에 쓸 수 없다.
        var h = File.OpenHandle(full, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            long len = RandomAccess.GetLength(h);
            Span<byte> head = stackalloc byte[512], tail = stackalloc byte[512];
            if (len < 512)
                throw new UnsupportedImageException("디스크 이미지로 보기에 너무 작은 파일입니다.");
            RandomAccess.Read(h, head, 0);
            RandomAccess.Read(h, tail, len - 512);
            if (head[..8].SequenceEqual("vhdxfile"u8))
                throw Refuse("VHDX");
            if (head[..8].SequenceEqual("conectix"u8))
                throw Refuse("크기가 늘어나는 VHD");
            if (head[..3].SequenceEqual("EVF"u8))
                throw Refuse("E01");
            if (head[..4].SequenceEqual("KDMV"u8))
                throw Refuse("VMDK");
            if (head[..3].SequenceEqual("QFI"u8))
                throw Refuse("QCOW");
            if (head[..2].SequenceEqual("PK"u8) || head[..2].SequenceEqual(new byte[] { 0x1F, 0x8B }))
                throw new UnsupportedImageException("압축된 파일입니다. 먼저 압축을 푼 뒤 안에 든 이미지를 골라 주세요.");
            if (tail[..8].SequenceEqual("conectix"u8))
                len -= 512; // 고정 크기 VHD는 뒤에 꼬리표 512바이트만 붙은 raw 이미지다
            return new SourceReader(full, h, len, 512, false);
        }
        catch
        {
            h.Dispose();
            throw;
        }
    }

    static UnsupportedImageException Refuse(string kind) => new($"{kind} 형식은 이 판에서 읽지 못합니다. raw 이미지(.img, .dd, .raw, .bin)나 고정 크기 VHD를 골라 주세요.");
    /// <summary>
    /// 이동식 드라이브를 일반 권한으로 연다. 요청하는 권한은 GENERIC_READ뿐이다.
    /// 이 경로는 실제 장치로 확인하지 않았다(docs/TO_VERIFY.md).
    /// </summary>
    public static SourceReader OpenVolume(char letter, long length, int sector)
    {
        if (!char.IsAsciiLetter(letter))
            throw new ArgumentException("드라이브 문자가 아닙니다.");
        string path = $@"\\.\{char.ToUpperInvariant(letter)}:";
        var h = Win32.CreateFileW(path, Win32.GENERIC_READ, Win32.SHARE_READ | Win32.SHARE_WRITE, IntPtr.Zero, Win32.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var e = Win32.Last("장치를 읽을 수 없습니다");
            h.Dispose();
            throw e;
        }

        // 파일시스템이 볼륨보다 조금 작을 때도 볼륨의 마지막 섹터까지 읽게 한다. 이 핸들의 읽기 범위만 바꾸고 장치에는 아무것도 쓰지 않는다.
        Win32.Ioctl(h, Win32.FSCTL_ALLOW_EXTENDED_DASD_IO, []);
        return new SourceReader(path, h, length, Math.Max(512, sector), true);
    }

    /// <summary>디스크 전체를 읽기 전용으로 연다. 관리자 권한으로 도는 읽기 도구만 부른다.</summary>
    public static SourceReader OpenDisk(int number, long length, int sector)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(number);
        string path = $@"\\.\PhysicalDrive{number}";
        var h = Win32.CreateFileW(path, Win32.GENERIC_READ, Win32.SHARE_READ | Win32.SHARE_WRITE, IntPtr.Zero, Win32.OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            var e = Win32.Last("장치를 읽을 수 없습니다");
            h.Dispose();
            throw e;
        }

        return new SourceReader(path, h, length, Math.Max(512, sector), true);
    }

    /// <summary>원본의 [offset, offset+buffer) 부분을 읽는다. 끝을 넘으면 읽은 만큼만 돌려준다. 장치는 섹터 단위로 맞춰 읽는다.</summary>
    public int Read(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= Length)
            return 0;
        int want = (int)Math.Min(buffer.Length, Length - offset), done = 0;
        if (!IsDevice)
        {
            while (done < want)
            {
                int n = RandomAccess.Read(_h, buffer[done..want], offset + done);
                if (n == 0)
                    break;
                done += n;
            }

            return done;
        }

        long a = offset / _sector * _sector, b = (offset + want + _sector - 1) / _sector * _sector;
        byte[] tmp = System.Buffers.ArrayPool<byte>.Shared.Rent((int)(b - a));
        try
        {
            int got = 0, all = (int)(b - a);
            while (got < all)
            {
                int n = RandomAccess.Read(_h, tmp.AsSpan(got, all - got), a + got);
                if (n == 0)
                    break;
                got += n;
            }

            done = Math.Clamp(got - (int)(offset - a), 0, want);
            tmp.AsSpan((int)(offset - a), done).CopyTo(buffer);
            return done;
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(tmp);
        }
    }

    public void Dispose() => _h.Dispose();
}
