using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.Jobs;
/// <summary>관리자 권한 읽기 도구를 띄우고 이어 준다. 화면 프로그램은 끝까지 일반 권한이다. 실제 장치로는 확인하지 않았다(docs/TO_VERIFY.md).</summary>
public static class ElevatedReader
{
    public static async Task<IBlockWalk> StartAsync(string exe, DiskInfo d, VolumeInfo? v, long length, CancellationToken cancel)
    {
        string name = "frc-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4 << 20, 0);
        Process? p = null;
        try
        {
            string what = v?.Letter is { Length: > 0 } l ? l[..1].ToUpperInvariant() : "disk";
            try
            {
                p = Process.Start(new ProcessStartInfo(exe, $"{name} {d.Number.ToString(CultureInfo.InvariantCulture)} {d.Fingerprint} {what} {length.ToString(CultureInfo.InvariantCulture)}") { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe)! });
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                throw new IOException("관리자 권한을 허락하지 않아 장치를 읽지 않았습니다.");
            }

            if (p is null)
                throw new IOException("읽기 도구를 시작하지 못했습니다.");
            var connected = pipe.WaitForConnectionAsync(cancel);
            var ended = p.WaitForExitAsync(cancel);
            if (await Task.WhenAny(connected, ended).ConfigureAwait(false) == ended && !connected.IsCompleted)
                throw new IOException(p.ExitCode switch
                {
                    3 => "아까와 다른 장치입니다. 장치를 다시 골라 주세요.",
                    4 => "이 장치는 이 판에서 읽을 수 없습니다.",
                    _ => "장치를 읽을 수 없습니다. 다른 프로그램이 쓰고 있거나 연결이 끊겼을 수 있습니다."
                });
            await connected.ConfigureAwait(false);
            return new ReaderPipe.Client(pipe, length, p);
        }
        catch
        {
            pipe.Dispose();
            p?.Dispose();
            throw;
        }
    }
}
