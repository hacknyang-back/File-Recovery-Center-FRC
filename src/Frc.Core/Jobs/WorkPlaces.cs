using HackNyang.Frc.Safety;

namespace HackNyang.Frc.Jobs;

public sealed record WorkPlace(string Root, string Path, bool Ok, string Reason, long Free, string? FileSystem, bool Internal, Health Health);
/// <summary>작업 폴더와 저장 폴더로 쓸 곳을 고른다. 못 쓰는 곳도 까닭과 함께 돌려준다. 여기서는 묻기만 하고 아무것도 쓰지 않는다.</summary>
public static class WorkPlaces
{
    public static List<WorkPlace> List(IDeviceCatalog devices, WriteGuard guard, string folderName, long need, bool largeFiles, string? preferred = null)
    {
        var list = new List<WorkPlace>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in devices.List())
            foreach (var v in d.Volumes)
            {
                if (v.Letter is not { Length: >= 2 } l || !seen.Add(l))
                    continue;
                string root = l.EndsWith('\\') ? l : l + "\\";
                string path = System.IO.Path.Combine(root, folderName);
                list.Add(Judge(guard, root, path, need, largeFiles, !d.External, d.Health, v.Free));
            }

        list = [.. list.OrderByDescending(p => p.Ok).ThenByDescending(p => p.Internal).ThenBy(p => p.Health == Health.Warning).ThenByDescending(p => p.Free)];
        if (preferred is not null)
        {
            var p = Judge(guard, System.IO.Path.GetPathRoot(preferred) ?? preferred, preferred, need, largeFiles, true, Health.Unknown, WriteGuard.FreeSpace(preferred) ?? 0);
            if (p.Ok)
                list.Insert(0, p);
        }

        return list;
    }

    static WorkPlace Judge(WriteGuard guard, string root, string path, long need, bool large, bool inner, Health h, long free)
    {
        var v = guard.Check(path, 0, large);
        string why = v.Ok ? free < need ? $"남은 공간이 부족합니다(필요 {Text.Size(need)}, 남은 {Text.Size(free)})." : v.Message : v.Message;
        return new WorkPlace(root, path, v.Ok && free >= need, why, free, v.Place.FileSystem, inner, h);
    }

    /// <summary>필요한 공간의 어림값. 보장하는 상한이 아니다.</summary>
    public static (long Base, long Image, long Deep) Need(long source, Method m, bool deep) => (1L << 30, m == Method.Preserve ? source + (1L << 30) : 0, deep ? source : 0);
}
