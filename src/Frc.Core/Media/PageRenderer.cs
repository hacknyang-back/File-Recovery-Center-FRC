using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using HackNyang.Frc.Engines;

namespace HackNyang.Frc.Media;

internal static class PageRenderer
{
    public static bool Available => typeof(PageRenderer).Assembly.GetManifestResourceInfo("preview.sha256") is not null;

    public static async Task<Picture?> Render(string file, bool pdf, int page, int side, string work, CancellationToken ct)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "frc-preview.exe");
        using var manifest = typeof(PageRenderer).Assembly.GetManifestResourceStream("preview.sha256");
        if (manifest is null || !File.Exists(exe)) return null;
        using var expected = new StreamReader(manifest);
        using var held = File.OpenRead(exe);
        if (Convert.ToHexString(SHA256.HashData(held)) != expected.ReadToEnd().Trim()) return null;
        var spec = new EngineSpec(exe, [file, page.ToString(CultureInfo.InvariantCulture), side.ToString(CultureInfo.InvariantCulture), pdf ? "pdf" : "tiff"], work)
        {
            TimeLimit = TimeSpan.FromSeconds(20), StallLimit = TimeSpan.FromSeconds(12), MemoryLimit = 768L << 20
        };
        Picture? picture = null;
        var result = await EngineProcess.RunAsync(spec, async (s, cancel) =>
        {
            var h = new byte[16];
            if (await s.ReadAtLeastAsync(h, h.Length, false, cancel).ConfigureAwait(false) != h.Length) return;
            int Field(int offset) => BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(offset));
            int pages = Field(4), w = Field(8), height = Field(12);
            if (Field(0) != 0x30524346 || pages is < 1 or > 10000 || page >= pages ||
                w < 1 || height < 1 || w > side || height > side || side > 4096) return;
            byte[] bgr = new byte[3 * w * height], row = new byte[4 * w];
            for (int y = 0; y < height; y++)
            {
                await s.ReadExactlyAsync(row, cancel).ConfigureAwait(false);
                for (int x = 0; x < w; x++)
                    row.AsSpan(x * 4, 3).CopyTo(bgr.AsSpan((y * w + x) * 3));
            }
            picture = new(w, height, bgr) { Pages = pages };
        }, ct).ConfigureAwait(false);
        return result.Ok ? picture : null;
    }
}
