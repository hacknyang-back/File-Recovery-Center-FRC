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
    /// <summary>읽는 도중에 장치가 사라졌는지. 한 번 끊긴 핸들은 다시 꽂아도 살아나지 않으므로 새로 열어야 한다.</summary>
    public bool Lost { get; private set; }

    /// <summary>
    /// PhotoRec에 넘길 이름. PhotoRec은 Cygwin 프로그램이라 진짜 장치의 \\.\F: 꼴을 열지 못한다(2026-12-27 진짜 USB에서 나온 결함).
    /// 이미 열어 둔 핸들에 디스크와 파티션 번호를 물으므로, 이름은 언제나 지금 읽고 있는 바로 그 볼륨이다. 다시 꽂으면 번호가 바뀔 수 있어 켤 때마다 묻는다.
    /// </summary>
    public string EngineName
    {
        get
        {
            if (_engineName != null)
                return _engineName;
            if (!IsDevice || !Path.StartsWith(@"\\.\", StringComparison.Ordinal))
                return Path;
            return Win32.Ioctl(_h, Win32.IOCTL_STORAGE_GET_DEVICE_NUMBER, [], 12) is { Length: >= 12 } n && BitConverter.ToInt32(n, 0) == Win32.FILE_DEVICE_DISK ? CygwinName(Path, BitConverter.ToInt32(n, 4), BitConverter.ToInt32(n, 8)) : CygwinName(Path, -1, -1);
        }
    }

    /// <summary>
    /// 1번 디스크의 첫째 파티션은 /dev/sdb1, 26번 디스크는 sdaa다. 번호가 없거나 Cygwin이 아는 범위를 넘으면 //./F:로 연다.
    /// //./F:는 크기를 조금 작게 알려 줘서 끝부분이 빠질 수 있으므로 다른 길이 없을 때만 쓴다. 빠졌는지는 <see cref="Engines.PhotoRecEngine"/>이 재서 알린다.
    /// </summary>
    internal static string CygwinName(string path, int disk, int part)
    {
        if (disk is < 0 or > 127 || part is < 1 or > 15)
            return PlainName(path);
        string letters = disk < 26 ? "" : ((char)('a' + disk / 26 - 1)).ToString();
        return $"/dev/sd{letters}{(char)('a' + disk % 26)}{part}";
    }

    internal static string PlainName(string path) => "//./" + path[4..];
    public const string LostMessage = "원본 장치의 연결이 끊겼습니다.";
    /// <summary>장치 없음, 준비 안 됨, 연결 끊김처럼 "사라졌다"는 뜻의 Windows 오류. 읽기 오류(불량 섹터)와는 다르다.</summary>
    static bool MeansLost(int code) => code is 1167 or 21 or 55 or 433 or 1617 or 1006 or 6 or 2;
    /// <summary>
    /// 장치가 지금도 읽히는지 맨 앞과 맨 끝을 읽어 본다. 엔진은 장치가 사라져도 정상으로 끝났다고 할 때가 있어서 따로 묻는다.
    /// 이미지 파일이면 묻지 않는다.
    /// </summary>
    public bool StillThere()
    {
        if (!IsDevice)
            return true;
        int failed = 0;
        Span<byte> b = stackalloc byte[4096];
        foreach (long at in (ReadOnlySpan<long>)[0, Math.Max(0, Length - b.Length)])
            try
            {
                if (Read(at, b) == 0)
                    failed++;
            }
            catch (SourceLostException)
            {
                return false;
            }
            catch (IOException)
            {
                failed++;
            }

        if (failed == 2)
            Lost = true; // 양 끝이 다 안 읽히면 어떤 오류든 쓸 수 없는 장치다
        return !Lost;
    }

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

    /// <summary>시험용. 이미지 파일을 도중에 사라질 수 있는 장치인 척 연다.</summary>
    internal static SourceReader Pretend(string image, Func<bool> gone, Func<long, int, bool>? bad = null, string? engineName = null)
    {
        var h = File.OpenHandle(image, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        return new SourceReader(image, h, RandomAccess.GetLength(h), 512, true)
        {
            _gone = gone,
            _bad = bad,
            _engineName = engineName
        };
    }

    /// <summary>시험용. 이 장치를 엔진에게 다른 이름으로 알려 준다.</summary>
    internal SourceReader Named(string engineName)
    {
        _engineName = engineName;
        return this;
    }

    string? _engineName;
    Func<bool>? _gone;
    Func<long, int, bool>? _bad;
    static UnsupportedImageException Refuse(string kind) => new($"{kind} 형식은 이 판에서 읽지 못합니다. raw 이미지(.img, .dd, .raw, .bin)나 고정 크기 VHD를 골라 주세요.");
    /// <summary>
    /// 이동식 드라이브를 일반 권한으로 연다. 요청하는 권한은 GENERIC_READ뿐이다.
    /// 2026-12-25에 진짜 USB로 확인했다(docs/VERIFICATION.md).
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

        if (Lost)
            throw new SourceLostException(LostMessage);
        long a = offset / _sector * _sector, b = (offset + want + _sector - 1) / _sector * _sector;
        byte[] tmp = System.Buffers.ArrayPool<byte>.Shared.Rent((int)(b - a));
        try
        {
            int got = 0, all = (int)(b - a);
            while (got < all)
            {
                if (_gone?.Invoke() == true)
                    throw new IOException("없는 장치를 지정했습니다.", unchecked((int)0x800701B1)); // 433
                if (_bad?.Invoke(a + got, all - got) == true)
                    throw new IOException("읽기 오류", unchecked((int)0x80070017)); // 23
                int n = RandomAccess.Read(_h, tmp.AsSpan(got, all - got), a + got);
                if (n == 0)
                    break;
                got += n;
            }

            done = Math.Clamp(got - (int)(offset - a), 0, want);
            tmp.AsSpan((int)(offset - a), done).CopyTo(buffer);
            return done;
        }
        catch (IOException e) when (MeansLost(e.HResult & 0xFFFF))
        {
            Lost = true;
            throw new SourceLostException(LostMessage);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(tmp);
        }
    }

    public void Dispose() => _h.Dispose();
}
