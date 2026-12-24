// 관리자 권한으로 도는 유일한 프로그램. 하는 일은 하나뿐이다.
// 고른 장치를 읽기 전용으로 열어 처음부터 끝까지 한 번 읽고, 읽은 내용을 화면 프로그램에 관으로 보낸다.
// 파일을 만들지 않고, 장치에 쓰지 않고, 다른 프로그램을 부르지 않는다.
using System.Globalization;
using System.IO.Pipes;
using System.Text.RegularExpressions;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;

if (args.Length != 5 || !Regex.IsMatch(args[0], "^frc-[0-9a-f]{32}$") || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int disk) || !Regex.IsMatch(args[2], "^[0-9a-f]{64}$") || args[3] is not "disk" && !Regex.IsMatch(args[3], "^[A-Z]$") || !long.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out long length))
    return 2;
try
{
    // 번호는 뽑았다 꽂으면 바뀐다. 화면에서 고른 바로 그 장치인지 지문으로 다시 확인한다.
    var d = new DeviceCatalog().List().FirstOrDefault(x => x.Number == disk && x.Fingerprint == args[2]);
    if (d is null)
        return 3;
    if (d.IsSystem || d.Undeterminable)
        return 4;
    bool whole = args[3] == "disk";
    if (!whole && !d.Volumes.Any(v => v.Letter is { Length: > 0 } l && l[0] == args[3][0] && v.Disks.Count == 1))
        return 3;
    using var src = whole ? SourceReader.OpenDisk(disk, length, d.SectorSize) : SourceReader.OpenVolume(args[3][0], length, d.SectorSize);
    using var pipe = new NamedPipeClientStream(".", args[0], PipeDirection.Out, PipeOptions.None, System.Security.Principal.TokenImpersonationLevel.Anonymous);
    pipe.Connect(15000);
    ReaderPipe.Serve(pipe, new BlockWalk(src));
    return 0;
}
catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
{
    return 1;
}
