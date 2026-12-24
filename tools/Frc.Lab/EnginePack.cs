using System.Security.Cryptography;
using System.Text.Json;
using HackNyang.Frc.Engines;

namespace HackNyang.Frc.Lab;

/// <summary>공식 배포본을 푼 폴더에서 필요한 파일만 골라 engines 폴더와 engines.json을 만든다.</summary>
static class EnginePack
{
    static readonly string[] Tsk = ["tsk_loaddb.exe", "icat.exe", "libewf.dll", "libvhdi.dll", "libvmdk.dll", "zlib.dll", "libcrypto-1_1.dll", "msvcp140.dll", "vcruntime140.dll"];
    static readonly string[] Td = ["photorec_win.exe", "testdisk_win.exe", "cygwin1.dll", "cygewf-2.dll", "cygz.dll", "cygjpeg-8.dll", "cygncursesw-10.dll", "cyggcc_s-seh-1.dll", "cygiconv-2.dll", "63/cygwin", "COPYING.txt", "AUTHORS.txt", "VERSION.txt"];

    public static int Run(string unpacked, string zips, string outDir, string manifest)
    {
        string tsk = Path.Combine(unpacked, "sleuthkit-4.14.0-win32", "sleuthkit-4.14.0-win32"), td = Path.Combine(unpacked, "testdisk-7.2.win64", "testdisk-7.2");
        const string ffName = "ffmpeg-n9.1-latest-win64-lgpl-9.1"; string ff = Path.Combine(unpacked, ffName, ffName);
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        var packs = new List<EnginePackage>
        {
            Pack("sleuthkit", "The Sleuth Kit", "4.14.0", "IBM Public License 1.0, Common Public License 1.0", "https://github.com/sleuthkit/sleuthkit/releases/download/sleuthkit-4.14.0/sleuthkit-4.14.0-win32.zip",
                Path.Combine(zips, "sleuthkit-4.14.0-win32.zip"), "https://github.com/sleuthkit/sleuthkit/releases/tag/sleuthkit-4.14.0",
                "tsk_loaddb와 icat만 씁니다. 함께 오는 libewf, libvhdi, libvmdk(LGPL v3 이상), zlib(zlib 라이선스), OpenSSL 1.1(OpenSSL 라이선스), Microsoft Visual C++ 런타임은 공식 배포본에 든 그대로입니다.",
                outDir, [.. Tsk.Select(f => (Path.Combine(tsk, "bin", f), f)), (Path.Combine(tsk, "licenses", "IBM-LICENSE"), "IBM-LICENSE.txt"), (Path.Combine(tsk, "licenses", "cpl1.0.txt"), "cpl1.0.txt")]),
            Pack("testdisk", "PhotoRec, TestDisk", "7.2", "GNU General Public License v2 이상", "https://www.cgsecurity.org/testdisk-7.2.win64.zip",
                Path.Combine(zips, "testdisk-7.2.win64.zip"), "https://www.cgsecurity.org/testdisk-7.2.tar.bz2",
                "photorec_win과 testdisk_win만 씁니다. 함께 오는 Cygwin 1.dll과 libewf(LGPL v3 이상), libiconv(LGPL v2.1), ncurses(MIT), libjpeg(IJG), zlib, GCC 런타임(GPL v3 + 런타임 예외)은 공식 배포본에 든 그대로입니다.",
                outDir, [.. Td.Select(f => (Path.Combine(td, f), f))]),
            Pack("ffmpeg", "FFmpeg", "n9.1-34-g0cad0744d7 (LGPL 빌드, 2026-12-11)", "GNU Lesser General Public License v3", "https://github.com/BtbN/FFmpeg-Builds/releases",
                Path.Combine(zips, ffName + ".zip"), "https://github.com/FFmpeg/FFmpeg/tree/0cad0744d7",
                "ffmpeg.exe만 씁니다. GPL 부품(x264, x265)이 없는 LGPL 빌드입니다. 빌드 스크립트는 https://github.com/BtbN/FFmpeg-Builds 에 있습니다. 받은 압축 파일은 날마다 바뀌는 latest 주소의 것이라 같은 해시의 공식 기록을 찾지 못했습니다. 여기 적은 해시는 받은 파일에서 직접 잰 값입니다.",
                outDir, [(Path.Combine(ff, "bin", "ffmpeg.exe"), "ffmpeg.exe"), (Path.Combine(ff, "LICENSE.txt"), "LICENSE.txt")]),
        };
        File.WriteAllText(manifest, JsonSerializer.Serialize(new EngineManifest(packs), new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") + "\n");
        foreach (var p in packs) Console.WriteLine($"{p.Id}: 파일 {p.Files.Count}개, {p.Files.Sum(f => f.Size) / 1048576.0:0.0}MB, 배포본 {p.PackageSha256}");
        return 0;
    }

    static string Hash(string f) { using var s = File.OpenRead(f); return Convert.ToHexStringLower(SHA256.HashData(s)); }

    static EnginePackage Pack(string id, string name, string ver, string lic, string url, string zip, string src, string note, string outDir, (string From, string To)[] files)
    {
        var list = new List<EngineFile>();
        foreach (var (from, to) in files)
        {
            string dst = Path.Combine(outDir, id, to.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(from, dst, true); File.SetAttributes(dst, FileAttributes.Normal);
            list.Add(new EngineFile(to, new FileInfo(dst).Length, Hash(dst)));
        }
        return new EnginePackage(id, name, ver, lic, url, Hash(zip), src, note, list);
    }
}
