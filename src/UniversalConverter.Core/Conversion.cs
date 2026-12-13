using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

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
    private static readonly string[] Supported = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];
    public string Name => "ImageSharp";
    public IReadOnlyCollection<ConversionFormat> Formats => Supported.Select(x => new ConversionFormat(x, "Images")).ToArray();
    public bool CanConvert(string inputExtension, string outputExtension) =>
        Supported.Contains(inputExtension, StringComparer.OrdinalIgnoreCase) && Supported.Contains(outputExtension, StringComparer.OrdinalIgnoreCase);

    public async Task ConvertAsync(ConversionRequest request, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(request.InputPath)) throw new FileNotFoundException("The input file was not found.", request.InputPath);
        var source = Path.GetFullPath(request.InputPath);
        var destination = Path.GetFullPath(request.OutputPath);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Output cannot overwrite the source file.");
        var extension = NormalizeExtension(request.OutputFormat);
        if (!CanConvert(Path.GetExtension(source), extension)) throw new NotSupportedException("This image format pair is not supported.");
        if (!string.Equals(Path.GetExtension(destination), extension, StringComparison.OrdinalIgnoreCase))
            destination = Path.ChangeExtension(destination, extension);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.tmp");
        string? finalPath = null;
        try
        {
            using var image = await Image.LoadAsync(source, cancellationToken);
            if (request.MaxWidth is > 0 || request.MaxHeight is > 0)
            {
                var width = request.MaxWidth is > 0 ? request.MaxWidth.Value : Math.Max(1, (int)Math.Round(image.Width * (double)request.MaxHeight!.Value / image.Height));
                var height = request.MaxHeight is > 0 ? request.MaxHeight.Value : Math.Max(1, (int)Math.Round(image.Height * (double)request.MaxWidth!.Value / image.Width));
                image.Mutate(x => x.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(width, height) }));
            }
            progress?.Report(.25);
            IImageEncoder encoder = extension switch
            {
                ".jpg" or ".jpeg" => new JpegEncoder { Quality = Math.Clamp(request.Quality, 1, 100) },
                ".webp" => new WebpEncoder { Quality = Math.Clamp(request.Quality, 1, 100) },
                ".png" => new PngEncoder(),
                ".bmp" => new SixLabors.ImageSharp.Formats.Bmp.BmpEncoder(),
                ".gif" => new SixLabors.ImageSharp.Formats.Gif.GifEncoder(),
                _ => throw new NotSupportedException($"Output format {extension} is not supported.")
            };
            await image.SaveAsync(temporary, encoder, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(.9);
            finalPath = CollisionSafePath(destination);
            File.Move(temporary, finalPath);
            progress?.Report(1);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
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
            await gate.WaitAsync(cancellationToken);
            try
            {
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
            finally { gate.Release(); }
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
