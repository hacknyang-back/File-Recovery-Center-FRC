using System.Diagnostics;
using HackNyang.Frc.Store;

namespace HackNyang.Frc.Tests;

public class BatchTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void Compare_queries()
    {
        using var t = new Temp();
        using var db = new JobStore(t["job.db"]);
        db.Add(Enumerable.Range(0, 1000).Select(i => (new Candidate { Name = $"여행_{i:D5}.xyz", Size = i + 1 }, (IReadOnlyList<Extent>)[])));
        var ids = Enumerable.Range(1, 1000).Select(i => (long)i).Reverse().Append(1001L).Append(10L).ToArray();
        for (int i = 0; i < 8; i++)
        {
            double One(bool batch)
            {
                var clock = Stopwatch.StartNew();
                var found = batch ? ids.Chunk(128).SelectMany(x => db.Many(x)).Select(c => c.Id).ToArray()
                    : ids.Select(db.Find).OfType<Candidate>().Select(c => c.Id).ToArray();
                var elapsed = clock.Elapsed.TotalMilliseconds;
                Assert.Equal(ids.Where(id => id != 1001), found);
                return elapsed;
            }
            var a = One(i % 2 == 0);
            var b = One(i % 2 != 0);
            output.WriteLine($"round {i} single={(i % 2 == 0 ? b : a):F2} batch={(i % 2 == 0 ? a : b):F2}");
        }
    }
}
