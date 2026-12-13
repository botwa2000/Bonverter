using System.Windows.Media;
using System.Windows.Media.Imaging;
using UniversalConverter.Core;
using Xunit;

namespace UniversalConverter.Tests;

public class ConversionTests
{
    [Fact]
    public void Registry_discovers_supported_pairs_case_insensitively()
    {
        var registry = new ConversionEngineRegistry([new ImageConversionEngine()]);
        Assert.NotNull(registry.Find(".PNG", ".tiff"));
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
            var pixels = Enumerable.Repeat(Colors.Crimson, 64 * 32).Select(c => c).ToArray();
            var bytes = new byte[64 * 32 * 4];
            for (var i = 0; i < pixels.Length; i++) { bytes[i * 4] = pixels[i].B; bytes[i * 4 + 1] = pixels[i].G; bytes[i * 4 + 2] = pixels[i].R; bytes[i * 4 + 3] = pixels[i].A; }
            var bitmap = BitmapSource.Create(64, 32, 96, 96, PixelFormats.Bgra32, null, bytes, 64 * 4);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(source)) encoder.Save(stream);

            var engine = new ImageConversionEngine();
            await engine.ConvertAsync(new(source, output, "jpg", 80, 32, null));
            Assert.True(File.Exists(source));
            Assert.True(File.Exists(output));
            var decoder = BitmapDecoder.Create(new Uri(output), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Assert.Equal(32, decoder.Frames[0].PixelWidth);
            Assert.Equal(16, decoder.Frames[0].PixelHeight);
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
            var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, new byte[16], 8);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
            await Assert.ThrowsAsync<InvalidOperationException>(() => new ImageConversionEngine().ConvertAsync(new(path, path, "png")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
