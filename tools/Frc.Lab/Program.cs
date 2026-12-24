using System.Text;
using HackNyang.Frc.Engines;
using HackNyang.Frc.Native;
Console.OutputEncoding = Encoding.UTF8;
switch (args.FirstOrDefault())
{
    case "sql":
        using (var db = new Sqlite(args[1], readOnly: true))
            foreach (var row in db.Query(args[2], r => string.Join(" | ", Enumerable.Range(0, r.Count).Select(i => r.Text(i) ?? "∅")))) Console.WriteLine(row);
        return 0;
    case "run": // frc-lab run <작업 폴더> <exe> 인자...
        Directory.CreateDirectory(args[1]); EngineProcess.AllowLowIntegrity(args[1]);
        var (res, text) = await EngineProcess.CaptureAsync(new EngineSpec(Path.GetFullPath(args[2]), args[3..], Path.GetFullPath(args[1])), default);
        Console.WriteLine($"{res.End} 0x{res.ExitCode:X8} {res.Took.TotalSeconds:0.00}s 읽음 {res.ReadBytes} 씀 {res.WroteBytes}\n--out\n{text[..Math.Min(4000, text.Length)]}\n--err\n{res.StdErr}");
        return 0;
    default: Console.WriteLine("frc-lab sql <db> <query> | run <dir> <exe> args"); return 2;
}
