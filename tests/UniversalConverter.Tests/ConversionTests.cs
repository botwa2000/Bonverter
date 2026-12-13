using Xunit;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using UniversalConverter.Core;

namespace UniversalConverter.Tests;

public class ConversionTests
{
    [Fact]
    public void Registry_discovers_supported_pairs_case_insensitively()
    {
        var registry = new ConversionEngineRegistry([new ImageConversionEngine()]);
        Assert.NotNull(registry.Find(".PNG", ".webp"));
        Assert.Null(registry.Find(".cr3", ".png"));
    }

    [Fact]
    public async Task Image_engine_converts_and_resizes_without_overwriting_source()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var source = Path.Combine(folder, "input.png");
            var output = Path.Combine(folder, "output.jpg");
            using (var image = new Image<Rgba32>(64, 32, new Rgba32(220, 30, 60, 255))) await image.SaveAsPngAsync(source);
            var engine = new ImageConversionEngine();
            await engine.ConvertAsync(new(source, output, "jpg", 80, 32, null));
            Assert.True(File.Exists(source));
            Assert.True(File.Exists(output));
            using var result = await Image.LoadAsync(output);
            Assert.Equal(32, result.Width);
            Assert.Equal(16, result.Height);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Engine_rejects_output_equal_to_input()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "input.png");
            using (var image = new Image<Rgba32>(2, 2)) await image.SaveAsPngAsync(path);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new ImageConversionEngine().ConvertAsync(new(path, path, "png")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
