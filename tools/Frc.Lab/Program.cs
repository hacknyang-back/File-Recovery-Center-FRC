using System.Text;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Native;

Console.OutputEncoding = Encoding.UTF8;
switch (args.FirstOrDefault())
{
    case "sql":
        using (var db = new Sqlite(args[1], readOnly: true))
            foreach (var row in db.Query(args[2], r => string.Join(" | ", Enumerable.Range(0, r.Count).Select(i => r.Text(i) ?? "∅"))))
                Console.WriteLine(row);
        return 0;
    case "run": // frc-lab run <작업 폴더> <exe> 인자...
        Directory.CreateDirectory(args[1]);
        EngineProcess.AllowLowIntegrity(args[1]);
        var (res, text) = await EngineProcess.CaptureAsync(new EngineSpec(Path.GetFullPath(args[2]), args[3..], Path.GetFullPath(args[1])), default);
        Console.WriteLine($"{res.End} 0x{res.ExitCode:X8} {res.Took.TotalSeconds:0.00}s 읽음 {res.ReadBytes} 씀 {res.WroteBytes}\n--out\n{text[..Math.Min(4000, text.Length)]}\n--err\n{res.StdErr}");
        return 0;
    case "score":
        return await HackNyang.Frc.Lab.Score.Run(args[1], args[2], args[3], args[4], args[5], args.ElementAtOrDefault(6) is { Length: > 0 } one ? one : null, args.ElementAtOrDefault(7), args.ElementAtOrDefault(8)); // <engines> <이미지 폴더> <정답 폴더> <작업 폴더> quick|deep [이름] [결과.json] [기준.json]
    case "interrupt":
        return await HackNyang.Frc.Lab.Bench.Interrupt.Run(args[1]);
    case "compare":
        return await HackNyang.Frc.Lab.Bench.Compare.Run(args[1], args[2], int.Parse(args[3]), args.ElementAtOrDefault(4) == "both");
    case "bench": // 만든 이미지로만 채점한다. 장치는 조회하지 않는다.
        return await HackNyang.Frc.Lab.Bench.Arena.Run(args[1..]);
    case "ntfs": // GitHub의 일회용 Windows에서만. 가상 디스크를 만들어 붙이므로 이 PC에서는 돌지 않는다
        return await HackNyang.Frc.Lab.Bench.Ntfs.Run(args[1..]);
    case "chaos": // 장애를 겹쳐 규칙을 깨 본다
        return await HackNyang.Frc.Lab.Bench.Chaos.Run(args[1..]);
    case "victim": // chaos가 띄웠다가 죽이는 쪽
        return await HackNyang.Frc.Lab.Bench.Chaos.Victim(args[1], args[2], args[3], args[4], args[5]);
    case "good":
        return await HackNyang.Frc.Lab.CheckLab.Good(args[1], args[2], args[3..].SelectMany(a => a.StartsWith('@') ? File.ReadAllLines(a[1..]) : [a]));
    case "harm":
        return await HackNyang.Frc.Lab.CheckLab.Harm(args[1], args[2], args[3], int.Parse(args[4]), args.ElementAtOrDefault(5));
    case "engines":
        return HackNyang.Frc.Lab.EnginePack.Run(args[1], args[2], args[3], args[4]);
    case "forge": // frc-lab forge <파일> fat32|exfat
        using (var f = new HackNyang.Frc.Learn.ImageForge(args[1], args[2] == "fat32" ? HackNyang.Frc.Learn.ForgeFs.Fat32 : HackNyang.Frc.Learn.ForgeFs.ExFat))
        {
            byte[] R(int n, int seed)
            {
                var b = new byte[n];
                new Random(seed).NextBytes(b);
                return b;
            }

            f.Write(@"DCIM\100CANON\IMG_0001.JPG", R(30000, 1));
            f.Write(@"사진\여름 휴가 😀.jpg", R(50000, 2), 3, 5);
            f.Write("keep.txt", R(700, 3));
            f.Delete(@"DCIM\100CANON\IMG_0001.JPG");
            f.Delete(@"사진\여름 휴가 😀.jpg");
        }

        return 0;
    default:
        Console.WriteLine("frc-lab engines <푼 폴더> <zip 폴더> <출력> <engines.json>\nfrc-lab sql <db> <query> | run <dir> <exe> args");
        return 2;
}
