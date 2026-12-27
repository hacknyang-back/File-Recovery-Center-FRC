using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Store;
using Microsoft.Win32.SafeHandles;

namespace HackNyang.Frc.Lab.Bench;

/// <summary>
/// NTFS 채점. NTFS는 우리가 만들 수 없어서 Windows가 직접 포맷하고 쓰고 지우게 한다.
/// 가상 디스크를 붙이려면 관리자 권한과 진짜 장치 조회가 필요하므로 GitHub의 일회용 Windows에서만 돈다.
/// 정답의 자리는 파일을 지우기 전에 Windows에 물어 적는다.
/// </summary>
static class Ntfs
{
    const string Drive = @"R:\";

    [DllImport("kernel32", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref long input, int inputSize, byte[] output, int outputSize, out int got, IntPtr overlapped);

    static void Part(string folder, params string[] lines)
    {
        string f = Path.Combine(folder, "diskpart.txt");
        File.WriteAllLines(f, lines);
        using var p = Process.Start(new ProcessStartInfo("diskpart.exe", ["/s", f]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        string text = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new IOException("diskpart 실패: " + text);
    }

    /// <summary>파일이 놓인 클러스터. 목록(MFT) 안에 통째로 든 작은 파일은 빈 목록이다.</summary>
    static List<(long Lcn, long Count)> Runs(string file)
    {
        using var h = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var o = new byte[1 << 16];
        long from = 0;
        if (!DeviceIoControl(h, 0x00090073 /* FSCTL_GET_RETRIEVAL_POINTERS */, ref from, 8, o, o.Length, out _, IntPtr.Zero))
            return Marshal.GetLastWin32Error() == 38 ? [] : throw new IOException("파일의 자리를 묻지 못함 " + Marshal.GetLastWin32Error());
        int n = BinaryPrimitives.ReadInt32LittleEndian(o);
        long vcn = BinaryPrimitives.ReadInt64LittleEndian(o.AsSpan(8));
        var list = new List<(long, long)>();
        for (int i = 0; i < n; i++)
        {
            long next = BinaryPrimitives.ReadInt64LittleEndian(o.AsSpan(16 + i * 16)), lcn = BinaryPrimitives.ReadInt64LittleEndian(o.AsSpan(24 + i * 16));
            list.Add((lcn, next - vcn));
            vcn = next;
        }

        return list;
    }

    static Scene Make(int seed, string folder, IReadOnlyList<byte[]> clips, bool format)
    {
        var r = new Random(seed * 7919 + 101);
        var make = new Making(r, clips);
        Directory.CreateDirectory(folder);
        string vhd = Path.Combine(folder, "disk.vhd"), image = Path.Combine(folder, "disk.img");
        int unit = 512 << r.Next(0, 5);
        Part(folder, $"create vdisk file=\"{vhd}\" maximum={r.Next(40, 90)} type=fixed", $"select vdisk file=\"{vhd}\"", "attach vdisk", "create partition primary", $"format fs=ntfs quick unit={unit}", $"assign letter={Drive[0]}");
        var puts = new List<(string Name, Made M, bool Live, List<(long Lcn, long Count)> Runs)>();
        try
        {
            string[] dirs = ["", @"DCIM\100CANON\", @"문서\", @"사진\2026 여름\"];
            for (int i = r.Next(20, 45); i > 0; i--)
            {
                var m = r.Next(12) == 0 ? make.Tiny() : make.Any();
                string name = dirs[r.Next(dirs.Length)] + (r.Next(3) == 0 ? "IMG_" + r.Next(3) : "파일 " + i) + "." + m.Ext, full = Drive + name;
                if (File.Exists(full))
                    continue;
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                using (var s = new FileStream(full, FileMode.CreateNew))
                {
                    s.Write(m.Data);
                    s.Flush(true);
                }

                puts.Add((name, m, false, Runs(full)));
            }

            if (!format)
                for (int i = 0; i < puts.Count; i++)
                    if (r.Next(6) == 0)
                        puts[i] = puts[i] with { Live = true };
                    else
                        File.Delete(Drive + puts[i].Name);
        }
        finally
        {
            string[] end = [$"select vdisk file=\"{vhd}\"", "detach vdisk"];
            Part(folder, format ? [end[0], "select partition 1", $"format fs=ntfs quick unit={unit}", end[1]] : end);
        }

        // 크기가 고정된 VHD는 디스크의 바이트 그대로에 512바이트 꼬리말이 붙은 것이다.
        File.Move(vhd, image);
        long part, cluster;
        using (var s = new FileStream(image, FileMode.Open, FileAccess.ReadWrite))
        {
            s.SetLength(s.Length - 512);
            var b = new byte[512];
            s.ReadExactly(b);
            part = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(454)) * 512L;
            s.Position = part;
            s.ReadExactly(b);
            if (!b.AsSpan(3, 4).SequenceEqual("NTFS"u8))
                throw new IOException("NTFS 이미지가 아닙니다.");
            cluster = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(11)) * (long)b[13];
        }

        if (cluster != unit)
            throw new IOException($"클러스터 크기가 다릅니다. {cluster} {unit}");
        var listed = new List<(string, Made, List<Extent>, bool)>();
        var small = new List<Truth>();
        foreach (var (name, m, live, runs) in puts)
        {
            var ex = new List<Extent>();
            long left = m.Data.Length;
            foreach (var (lcn, count) in runs)
            {
                long n = Math.Min(left, count * cluster);
                if (n <= 0)
                    break;
                if (ex.Count > 0 && ex[^1].Start + ex[^1].Length == part + lcn * cluster)
                    ex[^1] = ex[^1] with { Length = ex[^1].Length + n };
                else
                    ex.Add(new Extent(part + lcn * cluster, n));
                left -= n;
            }

            if (left == 0)
                listed.Add((name, m, ex, live));
            else // 목록 안에 든 작은 파일. 자리로 확인할 수 없으므로 "온전히 남은 파일"로 세지 않고 내용만 정답에 둔다.
                small.Add(new Truth(name, m.Ext, m.What, m.Data.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(m.Data)), [], live, false, []));
        }

        return new Scene(image, format ? "NTFS 빠른 포맷" : "NTFS 지우기", [.. Corpus.Truths(image, listed), .. small], [], true);
    }

    public static async Task<int> Run(string[] args)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
        {
            Console.WriteLine("가상 디스크를 붙이는 일이라 GitHub의 일회용 Windows에서만 돕니다.");
            return 2;
        }

        var o = args.Select(a => a.Split('=', 2)).ToDictionary(a => a[0], a => a.ElementAtOrDefault(1) ?? "");
        string work = Path.GetFullPath(o["work"]);
        int seed = int.Parse(o.GetValueOrDefault("seed", "1")), count = int.Parse(o.GetValueOrDefault("count", "20"));
        using var engines = new EngineCatalog(o["engines"]);
        var clips = Making.Clips(engines.Ffmpeg, Path.Combine(work, "clips"));
        // 빠른 포맷은 TRIM을 보내고, 가상 디스크는 그때그때 옛 내용을 0으로 비운다. 비워지면 되살릴 것이 없어 아무것도 재지 못한다.
        using (var p = Process.Start(new ProcessStartInfo("fsutil.exe", "behavior set DisableDeleteNotify NTFS 1") { UseShellExecute = false })!)
        {
            p.WaitForExit();
            if (p.ExitCode != 0)
                throw new IOException("TRIM을 끄지 못함 " + p.ExitCode);
        }

        var scenes = new List<Scene>();
        for (int n = seed; n < seed + count; n++)
            scenes.Add(Make(n, Path.Combine(work, "n" + n), clips, n % 3 == 0));
        int code = 0;
        foreach (string way in o.GetValueOrDefault("way", "photorec,both").Split(','))
        {
            var report = new Report { Method = way, Set = $"NTFS seed {seed}, {count}개" };
            var clock = Stopwatch.StartNew();
            foreach (var (s, n) in scenes.Select((s, i) => (s, i)))
                try
                {
                    await Arena.One(engines, s, Path.Combine(work, $"job-{way}-{n}"), way, report, new Lock(), (seed + n).ToString());
                }
                catch (Exception e)
                {
                    report.Unfinished++;
                    report.Notes.Add($"{seed + n}: 끝까지 가지 못함 {e}");
                }

            foreach (var (name, t) in report.Scenes.Where(x => x.Value.Findable == 0))
            {
                Console.WriteLine($"재지 못함: {name}에 찾을 수 있는 파일이 하나도 없음");
                code |= 1;
            }

            code |= Arena.Finish(report, clock.Elapsed.TotalSeconds, way == "both" ? o.GetValueOrDefault("out") : null, null);
        }

        return code;
    }
}
