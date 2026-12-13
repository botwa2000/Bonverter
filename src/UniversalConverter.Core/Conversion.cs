using System.IO;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace UniversalConverter.Core;

public sealed record ConversionFormat(string Extension, string Category);
public sealed record ConversionRequest(string InputPath, string OutputPath, string OutputFormat, int Quality = 85, int? MaxWidth = null, int? MaxHeight = null);
public sealed record ConversionResult(string InputPath, string OutputPath, bool Success, string? Error = null);

public interface IConversionEngine
{
    string Name { get; }
    IReadOnlyCollection<ConversionFormat> Formats { get; }
    bool CanConvert(string inputExtension, string outputExtension);
    Task ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default);
}

public sealed class ConversionEngineRegistry(IEnumerable<IConversionEngine> engines)
{
    private readonly IReadOnlyList<IConversionEngine> _engines = engines.ToArray();
    public IReadOnlyList<IConversionEngine> Engines => _engines;
    public IReadOnlyCollection<ConversionFormat> Formats => _engines.SelectMany(x => x.Formats).DistinctBy(x => x.Extension).ToArray();
    public IConversionEngine? Find(string input, string output) => _engines.FirstOrDefault(x => x.CanConvert(input, output));
}

public sealed class ImageConversionEngine : IConversionEngine
{
    private static readonly string[] Supported = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff"];
    public string Name => "Windows Imaging Component (WIC)";
    public IReadOnlyCollection<ConversionFormat> Formats => Supported.Select(x => new ConversionFormat(x, "Images")).ToArray();
    public bool CanConvert(string inputExtension, string outputExtension) =>
        Supported.Contains(inputExtension, StringComparer.OrdinalIgnoreCase) && Supported.Contains(outputExtension, StringComparer.OrdinalIgnoreCase);

    public Task ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(request.InputPath)) throw new FileNotFoundException("The input file was not found.", request.InputPath);
        var sourcePath = Path.GetFullPath(request.InputPath);
        var outputFormat = NormalizeExtension(request.OutputFormat);
        var destination = Path.ChangeExtension(Path.GetFullPath(request.OutputPath), outputFormat);
        if (string.Equals(sourcePath, destination, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Output cannot overwrite the source file.");
        if (!CanConvert(Path.GetExtension(sourcePath), outputFormat)) throw new NotSupportedException("This image format pair is not supported.");
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.tmp");
            try
            {
                BitmapFrame frame;
                using (var input = File.OpenRead(sourcePath))
                {
                    var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    frame = decoder.Frames[0];
                    frame.Freeze();
                }
                BitmapSource image = frame;
                if (request.MaxWidth is > 0 || request.MaxHeight is > 0)
                {
                    var widthScale = request.MaxWidth is > 0 ? (double)request.MaxWidth.Value / image.PixelWidth : double.PositiveInfinity;
                    var heightScale = request.MaxHeight is > 0 ? (double)request.MaxHeight.Value / image.PixelHeight : double.PositiveInfinity;
                    var scale = Math.Min(1d, Math.Min(widthScale, heightScale));
                    if (scale < 1d)
                    {
                        var resized = new TransformedBitmap(image, new ScaleTransform(scale, scale));
                        resized.Freeze();
                        image = resized;
                    }
                }
                progress?.Report(.25);
                BitmapEncoder encoder = outputFormat switch
                {
                    ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = Math.Clamp(request.Quality, 1, 100) },
                    ".png" => new PngBitmapEncoder(),
                    ".bmp" => new BmpBitmapEncoder(),
                    ".gif" => new GifBitmapEncoder(),
                    ".tif" or ".tiff" => new TiffBitmapEncoder(),
                    _ => throw new NotSupportedException($"Output format {outputFormat} is not supported.")
                };
                BitmapFrame outputFrame;
                try { outputFrame = BitmapFrame.Create(image, frame.Thumbnail, frame.Metadata as BitmapMetadata, frame.ColorContexts); }
                catch (Exception) { outputFrame = BitmapFrame.Create(image); }
                encoder.Frames.Add(outputFrame);
                using (var output = File.Create(temporary)) encoder.Save(output);
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(.9);
                var actualOutput = CollisionSafePath(destination);
                File.Move(temporary, actualOutput);
                progress?.Report(1);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }, cancellationToken);
    }

    public static string NormalizeExtension(string format) => format.StartsWith('.') ? format.ToLowerInvariant() : "." + format.ToLowerInvariant();

    public static string CollisionSafePath(string path)
    {
        if (!File.Exists(path)) return path;
        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(folder, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}

public sealed class ConversionJobQueue(ConversionEngineRegistry registry, ILogger<ConversionJobQueue> logger)
{
    public async Task<IReadOnlyList<ConversionResult>> RunAsync(IEnumerable<ConversionRequest> requests, int parallelism = 2,
        IProgress<(string Input, double Progress)>? progress = null, CancellationToken cancellationToken = default)
    {
        using var gate = new SemaphoreSlim(Math.Clamp(parallelism, 1, 8));
        var results = new ConcurrentBag<ConversionResult>();
        await Task.WhenAll(requests.Select(async request =>
        {
            var acquired = false;
            try
            {
                await gate.WaitAsync(cancellationToken);
                acquired = true;
                var outputFormat = ImageConversionEngine.NormalizeExtension(request.OutputFormat);
                var engine = registry.Find(Path.GetExtension(request.InputPath), outputFormat);
                if (engine is null) throw new NotSupportedException("No installed engine supports this conversion pair.");
                var actualOutput = ImageConversionEngine.CollisionSafePath(Path.ChangeExtension(request.OutputPath, outputFormat));
                request = request with { OutputPath = actualOutput, OutputFormat = outputFormat };
                var reporter = new Progress<double>(p => progress?.Report((request.InputPath, p)));
                await engine.ConvertAsync(request, reporter, cancellationToken);
                results.Add(new(request.InputPath, actualOutput, true));
            }
            catch (OperationCanceledException) { results.Add(new(request.InputPath, request.OutputPath, false, "Cancelled.")); }
            catch (Exception ex) { logger.LogError(ex, "Conversion failed for {InputPath}", request.InputPath); results.Add(new(request.InputPath, request.OutputPath, false, ex.Message)); }
            finally { if (acquired) gate.Release(); }
        }));
        return results.OrderBy(x => x.InputPath, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}

public sealed class LocalStore(string databasePath)
{
    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();
    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        await using var db = new SqliteConnection(ConnectionString);
        await db.OpenAsync();
        var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL); CREATE TABLE IF NOT EXISTS History (Id INTEGER PRIMARY KEY, InputPath TEXT NOT NULL, OutputPath TEXT NOT NULL, Success INTEGER NOT NULL, Error TEXT, CreatedUtc TEXT NOT NULL);";
        await cmd.ExecuteNonQueryAsync();
    }
    public async Task SetSettingAsync(string key, string value)
    {
        await using var db = new SqliteConnection(ConnectionString); await db.OpenAsync();
        var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO Settings(Key,Value) VALUES($k,$v) ON CONFLICT(Key) DO UPDATE SET Value=$v";
        cmd.Parameters.AddWithValue("$k", key); cmd.Parameters.AddWithValue("$v", value); await cmd.ExecuteNonQueryAsync();
    }
    public async Task<string?> GetSettingAsync(string key)
    {
        await using var db = new SqliteConnection(ConnectionString); await db.OpenAsync();
        var cmd = db.CreateCommand(); cmd.CommandText = "SELECT Value FROM Settings WHERE Key=$k"; cmd.Parameters.AddWithValue("$k", key);
        return await cmd.ExecuteScalarAsync() as string;
    }
    public async Task AddHistoryAsync(ConversionResult result)
    {
        await using var db = new SqliteConnection(ConnectionString); await db.OpenAsync();
        var cmd = db.CreateCommand(); cmd.CommandText = "INSERT INTO History(InputPath,OutputPath,Success,Error,CreatedUtc) VALUES($i,$o,$s,$e,$t)";
        cmd.Parameters.AddWithValue("$i", result.InputPath); cmd.Parameters.AddWithValue("$o", result.OutputPath); cmd.Parameters.AddWithValue("$s", result.Success ? 1 : 0);
        cmd.Parameters.AddWithValue("$e", (object?)result.Error ?? DBNull.Value); cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O")); await cmd.ExecuteNonQueryAsync();
    }
}
