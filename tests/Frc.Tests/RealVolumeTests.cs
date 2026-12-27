using System.Diagnostics;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

/// <summary>GitHub의 일회용 Windows에서만 도는 시험. 가상 디스크를 붙여 진짜 볼륨을 만든다. 개발 PC에서는 디스크를 건드리지 않도록 건너뛴다.</summary>
public sealed class VolumeTheoryAttribute : TheoryAttribute
{
    public VolumeTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true")
            Skip = "GitHub의 일회용 Windows에서만 돕니다.";
        else if (Lab.EngineRoot is null)
            Skip = "engines 폴더가 없습니다.";
    }
}

/// <summary>
/// 2026-12-27 v0.1.4의 정밀 검색이 진짜 USB에서 시작하자마자 실패했다. PhotoRec(Cygwin)이 \\.\F:라는 이름을 열지 못했다.
/// 이미지 파일로 하는 시험은 이 이름을 한 번도 쓰지 않아 모두 통과했다. 그래서 여기서는 Windows가 붙인 진짜 볼륨을 제품과 같은 길로 연다.
/// </summary>
public class RealVolumeTests
{
    const char Letter = 'V';

    sealed class Volume(string? engineName) : IDeviceCatalog
    {
        public readonly VolumeInfo Info = new DeviceCatalog().List().SelectMany(d => d.Volumes).Single(v => v.Letter?.StartsWith(Letter) == true);
        public DiskInfo Card => Fakes.Card() with { Volumes = [Info] };
        public IReadOnlyList<DiskInfo> List() => [Fakes.System(), Card];
        public string? Used;
        public SourceReader OpenVolume(char letter, long length, int sector)
        {
            var s = SourceReader.OpenVolume(letter, length, sector);
            if (engineName != null)
                s.Named(engineName);
            Used = s.EngineName;
            return s;
        }
    }

    sealed class Shorter(string image, string seen) : IDeviceCatalog
    {
        public DiskInfo Card => Fakes.Card() with { Volumes = [new VolumeInfo(@"\\?\Volume{Q}", "Q:\\", null, "FAT32", new FileInfo(image).Length, 0, false, [3])] };
        public IReadOnlyList<DiskInfo> List() => [Fakes.System(), Card];
        public SourceReader OpenVolume(char letter, long length, int sector) => SourceReader.Pretend(image, () => false, engineName: seen);
    }

    static void Diskpart(Temp t, params string[] lines)
    {
        File.WriteAllLines(t["diskpart.txt"], lines);
        using var p = Process.Start(new ProcessStartInfo("diskpart.exe", ["/s", t["diskpart.txt"]]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        string said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, said);
    }

    [VolumeTheory]
    [InlineData(null)] // 제품이 고른 이름
    [InlineData("//./V:")] // 번호가 없는 장치에서 쓰는 이름. 끝부분이 빠진다
    [InlineData(@"\\.\V:")] // v0.1.4가 쓰던 이름. 이것이 실패해야 이 시험이 결함을 알아챈다는 뜻이다
    public async Task 진짜_볼륨에서_정밀_검색을_끝까지_한다(string? name)
    {
        using var t = new Temp();
        string vhd = t["disk.vhd"];
        Diskpart(t, $"create vdisk file=\"{vhd}\" maximum=64 type=fixed", $"select vdisk file=\"{vhd}\"", "attach vdisk", "create partition primary", "format fs=fat32 quick", $"assign letter={Letter}");
        try
        {
            byte[][] files = [Samples.Jpeg(1), Samples.Png(2), Samples.Pdf(3), Samples.Docx(4)];
            for (int i = 0; i < files.Length; i++)
                using (var s = new FileStream($@"{Letter}:\파일 {i}.bin", FileMode.CreateNew))
                {
                    s.Write(files[i]);
                    s.Flush(true);
                }

            var v = new Volume(name);
            await using var j = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), v, t["work"], JobPlan.ForDevice(v.Card, v.Info, Situation.Formatted, Method.Direct, [FileKind.Photo, FileKind.Document]));
            var r = await j.DeepAsync([FileKind.Photo, FileKind.Document]);
            if (name == @"\\.\V:")
            {
                Assert.Equal(CarveEnd.EngineFailed, r.End);
                Assert.Contains("코드 1", r.Message);
                return;
            }

            Assert.True(r.End == CarveEnd.Completed, $"{v.Used}: {r.Message}");
            var found = j.Store.Many(j.Store.Ids(new Filter())).Where(c => c.Stage != null).Select(c => File.ReadAllBytes(Path.Combine(j.Ws.Path, c.Stage!))).ToList();
            Assert.All(files, f => Assert.Contains(found, g => g.AsSpan().SequenceEqual(f)));
            if (name is null)
            {
                Assert.Matches("^/dev/sd[a-z]+[0-9]+$", v.Used);
                Assert.DoesNotContain("맨 끝", r.Message); // 끝까지 다 봤다
            }
            else
                Assert.Contains("맨 끝", r.Message);
        }
        finally
        {
            Diskpart(t, $"select vdisk file=\"{vhd}\"", "detach vdisk");
        }
    }

    [Theory]
    [InlineData(0, 1, "/dev/sda1")]
    [InlineData(1, 1, "/dev/sdb1")]
    [InlineData(25, 2, "/dev/sdz2")]
    [InlineData(26, 1, "/dev/sdaa1")]
    [InlineData(127, 15, "/dev/sddx15")]
    [InlineData(1, 0, "//./F:")] // 파티션이 없는 장치
    [InlineData(-1, -1, "//./F:")] // 번호를 대답하지 않는 장치
    [InlineData(128, 1, "//./F:")]
    [InlineData(1, 16, "//./F:")]
    public void 엔진에_넘길_이름(int disk, int part, string name) => Assert.Equal(name, SourceReader.CygwinName(@"\\.\F:", disk, part));

    /// <summary>엔진이 장치를 진짜보다 작게 알면, 다 봤다고 하지 않고 빠진 만큼을 말한다.</summary>
    [EngineFact]
    public async Task 엔진이_끝부분을_보지_못했으면_그렇게_말한다()
    {
        using var t = new Temp();
        var d = new byte[8 << 20];
        Samples.Jpeg(1).CopyTo(d, 1 << 20);
        File.WriteAllBytes(t["whole.img"], d);
        File.WriteAllBytes(t["short.img"], d[..(6 << 20)]);
        foreach (string seen in new[] { "short", "whole" })
        {
            var v = new Shorter(t["whole.img"], t[seen + ".img"]);
            await using var j = RecoveryJob.Create(Lab.Engines, new FakeLocator(p => FakeLocator.On(0, p)), v, t["work-" + seen], JobPlan.ForDevice(v.Card, v.Card.Volumes[0], Situation.Formatted, Method.Direct, [FileKind.Photo]));
            var r = await j.DeepAsync([FileKind.Photo]);
            Assert.True(r.End == CarveEnd.Completed, r.Message);
            Assert.Equal(seen == "short", r.Message.Contains($"맨 끝 {Text.Size(2 << 20)}"));
            Assert.Equal(r.Message, j.View.Get("deep")); // 화면과 다음에 다시 열 때 보이는 말
        }
    }
}
