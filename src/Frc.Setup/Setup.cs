#nullable enable
// 설치와 제거의 알맹이. Windows에 이미 있는 .NET Framework 4.8로 빌드해 설치 파일 하나로 돌고, 시험에서는 .NET 10으로도 빌드한다.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace HackNyang.Frc.Setup
{
    public sealed class SetupException(string message) : Exception(message);
    /// <summary>설치 폴더 밖에 남기는 것: 앱 목록 등록과 시작 메뉴 바로 가기.</summary>
    public interface IRegistration
    {
        void Add(string dir, string version, long bytes);
        void Remove();
    }

    public sealed class SetupFile(string path, long size, string sha256)
    {
        public string Path => path;
        public long Size => size;
        public string Sha256 => sha256;
    }

    /// <summary>설치한 파일의 목록(files.txt). 설치할 때 해시를 견주고, 제거할 때는 여기 적힌 것만 지운다.</summary>
    public static class FileList
    {
        public const string Name = "files.txt";
        public static List<SetupFile> Parse(string text)
        {
            var list = new List<SetupFile>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0))
            {
                string[] p = line.Split(new[] { ' ' }, 3);
                if (p.Length != 3 || p[0].Length != 64 || !long.TryParse(p[1], out long size) || size < 0 || !Inside(p[2]) || !seen.Add(p[2]))
                    throw new SetupException("설치 파일 목록이 올바르지 않습니다.");
                list.Add(new SetupFile(p[2], size, p[0]));
            }

            return list;
        }

        /// <summary>설치 폴더 안을 가리키는 평범한 상대 경로인지.</summary>
        public static bool Inside(string p) => p.Length > 0 && p.IndexOfAny(new[] { ':', '/', '*', '?', '"', '<', '>', '|', '\0' }) < 0 && !p.StartsWith("\\", StringComparison.Ordinal) && p.Split('\\').All(x => x.Length > 0 && x.Trim(' ', '.').Length > 0 && x.TrimEnd(' ', '.') == x);
    }

    public sealed class Installer(string dir, IRegistration registration)
    {
        public const string App = "Bokgunyang.exe", Reader = "frc-reader.exe", Uninstaller = "uninstall.exe";
        const string InUse = "복구냥이 열려 있습니다. 복구냥을 닫고 다시 시도해 주세요.";
        public string Dir => dir;

        string Fresh => dir + ".new";
        /// <summary>시험에서 등록 직전에 멈춰 되돌리기를 확인한다.</summary>
        public Action? BeforeRegister { get; set; }

        public static long Needs(Stream zip)
        {
            using var z = new ZipArchive(zip, ZipArchiveMode.Read, true);
            return List(z).Sum(f => f.Size);
        }

        static List<SetupFile> List(ZipArchive z)
        {
            var e = z.GetEntry(FileList.Name) ?? throw new SetupException("설치 파일이 온전하지 않습니다. 다시 받아 주세요.");
            using var r = new StreamReader(e.Open(), Encoding.UTF8);
            return FileList.Parse(r.ReadToEnd());
        }

        /// <summary>
        /// 새 폴더에 모두 풀고 해시를 견준 다음에야 자리를 바꾼다. 도중에 실패하면 예전 판이 그대로 남는다.
        /// </summary>
        public void Install(Stream zip, string version, Action<double>? progress = null)
        {
            string parent = Path.GetDirectoryName(dir)!;
            Directory.CreateDirectory(parent);
            NoLink(parent);
            if (Directory.Exists(dir))
                NoLink(dir);
            Clear(Fresh);
            foreach (string o in Olds())
                Try(() => Clear(o));
            using var z = new ZipArchive(zip, ZipArchiveMode.Read, true);
            var files = List(z);
            long total = files.Sum(f => f.Size), done = 0;
            long free = new DriveInfo(Path.GetPathRoot(parent)!).AvailableFreeSpace;
            if (free < total + (200L << 20))
                throw new SetupException($"설치할 공간이 부족합니다. {(total >> 20) + 200}MB가 필요하지만 {free >> 20}MB만 남아 있습니다.");
            var entries = z.Entries.ToDictionary(e => e.FullName.Replace('/', '\\'), StringComparer.OrdinalIgnoreCase);
            entries.Remove(FileList.Name);
            if (entries.Count != files.Count)
                throw new SetupException("설치 파일이 온전하지 않습니다. 다시 받아 주세요.");
            try
            {
                foreach (var f in files)
                {
                    if (!entries.TryGetValue(f.Path, out var e))
                        throw new SetupException("설치 파일이 온전하지 않습니다. 다시 받아 주세요.");
                    string to = Path.Combine(Fresh, f.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    long size = 0;
                    using var sha = SHA256.Create();
                    using (var from = e.Open())
                    using (var o = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] b = new byte[1 << 17];
                        int n;
                        while ((n = from.Read(b, 0, b.Length)) > 0)
                        {
                            size += n;
                            if (size > f.Size)
                                break;
                            o.Write(b, 0, n);
                            sha.TransformBlock(b, 0, n, null, 0);
                            done += n;
                            progress?.Invoke(total == 0 ? 1 : (double)done / total);
                        }

                        sha.TransformFinalBlock(b, 0, 0);
                    }

                    if (size != f.Size || !string.Equals(BitConverter.ToString(sha.Hash!).Replace("-", ""), f.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new SetupException($"설치 파일의 내용이 다릅니다({f.Path}). 다시 받아 주세요.");
                }

                File.WriteAllText(Path.Combine(Fresh, FileList.Name), string.Concat(files.Select(f => $"{f.Sha256} {f.Size} {f.Path}\n")), new UTF8Encoding(false));
            }
            catch
            {
                Clear(Fresh);
                throw;
            }

            bool had = Directory.Exists(dir);
            string old = Enumerable.Range(0, 1000).Select(n => dir + ".old" + (n == 0 ? "" : n.ToString())).First(p => !Directory.Exists(p) && !File.Exists(p));
            if (had)
                try
                {
                    Directory.Move(dir, old);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Clear(Fresh);
                    throw new SetupException(InUse);
                }

            try
            {
                Move(Fresh, dir);
                BeforeRegister?.Invoke();
                registration.Add(dir, version, total);
            }
            catch
            {
                // 예전 판을 제자리에 돌려놓는 일이 먼저다. 새 판을 치우는 일은 실패해도 다음 설치가 다시 한다.
                if (Directory.Exists(dir) && !Directory.Exists(Fresh))
                    Try(() => Move(dir, Fresh));
                if (had)
                    try
                    {
                        Move(old, dir);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        throw new SetupException($"설치하지 못했고, 예전 판을 되돌리지도 못했습니다. PC를 다시 켠 뒤 설치 파일을 다시 실행해 주세요. 예전 판은 {old} 폴더에 그대로 있습니다.");
                    }
                else
                    Try(registration.Remove);
                Try(() => Clear(Fresh));
                throw;
            }

            if (had)
                Try(() => Clear(old)); // 새 판은 이미 설치됐다. 남은 것은 다음 설치나 제거가 치운다.
        }

        static void Try(Action a)
        {
            try
            {
                a();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SetupException or System.Security.SecurityException)
            {
            }
        }

        /// <summary>폴더 이름을 바꾼다. 방금 쓴 파일을 백신이 잠깐 붙잡고 있을 수 있어 몇 번 다시 해 본다.</summary>
        static void Move(string from, string to)
        {
            for (int n = 0; ; n++)
                try
                {
                    Directory.Move(from, to);
                    return;
                }
                catch (Exception e) when (n < 15 && (e is IOException || e is UnauthorizedAccessException))
                {
                    System.Threading.Thread.Sleep(200);
                }
        }

        /// <summary>목록에 적힌 파일만 지운다. 돌고 있는 제거 프로그램은 남기고, 나머지는 <see cref = "LeftOver"/>가 맡는다.</summary>
        public void Uninstall(string? running = null)
        {
            if (!File.Exists(Path.Combine(dir, FileList.Name)))
                throw new SetupException("설치한 파일 목록을 찾을 수 없어 제거하지 못했습니다.");
            NoLink(dir);
            // 하나라도 쓰는 중이면 아무것도 지우지 않는다. 반쯤 지우고 멈추면 다시 제거할 길이 없어진다.
            foreach (var f in FileList.Parse(File.ReadAllText(Path.Combine(dir, FileList.Name), Encoding.UTF8)).Select(f => Path.Combine(dir, f.Path)))
                if (!string.Equals(f, running, StringComparison.OrdinalIgnoreCase) && Busy(f))
                    throw new SetupException(InUse);
            Clear(dir, running);
            foreach (string o in Olds())
                Try(() => Clear(o));
            Try(() => Clear(Fresh));
            registration.Remove(); // 맨 나중에 한다. 도중에 막히면 앱 목록에 남아 있어야 다시 제거할 수 있다.
        }

        /// <summary>자리를 바꾸다 남은 예전 폴더들. 우리가 설치하지 않은 파일이 들어 있으면 지우지 않고 남겨 둔 것이다.</summary>
        string[] Olds() => Directory.Exists(Path.GetDirectoryName(dir)) ? Directory.GetDirectories(Path.GetDirectoryName(dir)!, Path.GetFileName(dir) + ".old*") : [];
        static bool Busy(string f)
        {
            if (!File.Exists(f))
                return false;
            try
            {
                using var s = new FileStream(f, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        static void NoLink(string d)
        {
            if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                throw new SetupException("설치 폴더가 다른 곳을 가리키는 링크라서 멈췄습니다.");
        }

        /// <summary>설치 목록에 있는 파일과 빈 폴더만 지운다. 목록이 없으면(풀다가 멈춘 폴더) 우리가 만든 이름의 폴더일 때만 통째로 지운다.</summary>
        void Clear(string d, string? keep = null)
        {
            if (!Directory.Exists(d))
                return;
            NoLink(d);
            string list = Path.Combine(d, FileList.Name);
            if (!File.Exists(list))
            {
                if (d == Fresh)
                    Directory.Delete(d, true);
                else
                    Empty(d);
                return;
            }

            var files = FileList.Parse(File.ReadAllText(list, Encoding.UTF8));
            foreach (var f in files)
            {
                string p = Path.Combine(d, f.Path);
                if (keep is not null && string.Equals(p, keep, StringComparison.OrdinalIgnoreCase) || !File.Exists(p))
                    continue;
                File.SetAttributes(p, FileAttributes.Normal);
                File.Delete(p);
            }

            File.Delete(list);
            foreach (string sub in files.SelectMany(f => Parents(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Length))
                Empty(Path.Combine(d, sub));
            Empty(d);
        }

        static IEnumerable<string> Parents(string p)
        {
            for (string? x = Path.GetDirectoryName(p); !string.IsNullOrEmpty(x); x = Path.GetDirectoryName(x))
                yield return x!;
        }

        static void Empty(string d)
        {
            if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any())
                Directory.Delete(d);
        }

        /// <summary>제거 프로그램이 끝난 뒤 자기 파일과 빈 폴더를 지우는 명령. rd에 /s를 쓰지 않으므로 다른 파일이 있으면 폴더가 남는다.</summary>
        public static string LeftOver(string exe)
        {
            string d = Path.GetDirectoryName(exe)!, up = Path.GetDirectoryName(d)!;
            return $"/d /q /c \"for /l %i in (1,1,30) do @(del /f /q \"{exe}\" 2>nul & if not exist \"{exe}\" (rd \"{d}\" 2>nul & rd \"{up}\" 2>nul & exit) else ping -n 2 127.0.0.1 >nul)\"";
        }
    }
}
