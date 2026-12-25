using System.Windows.Controls;
using HackNyang.Frc.Jobs;
using HackNyang.Frc.Safety;

namespace HackNyang.Frc.Tests;
/// <summary>탐색기에는 "TRAVEL (F:)"로 보이는 USB가 복구냥에는 제조사 이름으로만 나와 같은 장치인지 알기 어려웠다.</summary>
[Collection("ui")]
public class DeviceNameTests
{
    static DiskInfo Named(string? label)
    {
        var c = Fakes.Card();
        return c with
        {
            Volumes = [c.Volumes[0] with { Label = label }]
        };
    }

    [Fact]
    public void 드라이브에_붙인_이름이_있으면_그_이름으로_부른다()
    {
        var d = Named("TRAVEL");
        Assert.Equal("USB 장치 TRAVEL (Q:) 119GB", DeviceText.Name(d, d.Volumes[0]));
        d = Named(null);
        Assert.Equal("USB 장치 SanDisk Extreme (Q:) 119GB", DeviceText.Name(d, d.Volumes[0]));
        d = Named("  ");
        Assert.Equal("USB 장치 SanDisk Extreme (Q:) 119GB", DeviceText.Name(d, d.Volumes[0]));
        Assert.Equal("USB 장치 SanDisk Extreme 128GB", DeviceText.Name(d, null));
        d = Named("\u202Egpj\u0007"); // 이름은 장치에 적힌 믿을 수 없는 글자다
        Assert.Equal("USB 장치 □gpj□ (Q:) 119GB", DeviceText.Name(d, d.Volumes[0]));
    }

    [Fact]
    public Task 장치_화면에_탐색기와_같은_이름과_제조사_이름이_함께_나온다() => Ui0.Run(async () =>
    {
        using var t = new Temp();
        var s = Ui0.Open(t, [Named("TRAVEL")]);
        await Ui0.Click(s, "SituationDeleted");
        await Ui0.Listed(s);
        Assert.Contains("TRAVEL (Q:)", Ui0.Words(s));
        Assert.Contains("SanDisk Extreme", Ui0.Words(s));
    });
}
