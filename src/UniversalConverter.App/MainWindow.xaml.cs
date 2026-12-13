using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using UniversalConverter.Core;

namespace UniversalConverter.App;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<QueueFile> _files = [];
    private readonly ConversionEngineRegistry _registry = new([new ImageConversionEngine()]);
    private readonly LocalStore _store = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UniversalConverter", "converter.db"));
    private CancellationTokenSource? _conversion;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = new { Files = _files };
        QualitySlider.ValueChanged += (_, _) => QualityLabel.Text = $"{(int)QualitySlider.Value}%";
        Loaded += async (_, _) => await _store.InitializeAsync();
    }
    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Filter = "Supported images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*" };
        if (dialog.ShowDialog() == true) AddPaths(dialog.FileNames);
    }
    private void DropArea_DragOver(object sender, DragEventArgs e) => e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
    private void DropArea_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            AddPaths(paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.TopDirectoryOnly) : [p]));
    }
    private void AddPaths(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(p => _registry.Formats.Any(f => f.Extension.Equals(Path.GetExtension(p), StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!_files.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) _files.Add(new(path));
    }
    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (_files.Count == 0) { StatusText.Text = "Add one or more supported images first."; return; }
        ConvertButton.IsEnabled = false; CancelButton.IsEnabled = true; ProgressBar.Value = 0;
        _conversion = new CancellationTokenSource();
        var format = ((System.Windows.Controls.ComboBoxItem)FormatBox.SelectedItem).Content.ToString()!.ToLowerInvariant();
        var destination = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Universal Converter");
        var requests = _files.Where(x => x.Status != "Done").Select(f =>
            new ConversionRequest(f.Path, Path.Combine(destination, Path.GetFileNameWithoutExtension(f.Path) + "." + format), format,
                (int)QualitySlider.Value, Parse(WidthBox.Text), Parse(HeightBox.Text))).ToArray();
        StatusText.Text = "Converting locally…";
        try
        {
            var queue = new ConversionJobQueue(_registry, NullLogger<ConversionJobQueue>.Instance);
            var progressState = requests.ToDictionary(x => x.InputPath, _ => 0d, StringComparer.OrdinalIgnoreCase);
            var reporter = new Progress<(string Input, double Progress)>(p =>
            {
                progressState[p.Input] = p.Progress;
                ProgressBar.Value = progressState.Values.Average() * 100;
                var row = _files.FirstOrDefault(x => x.Path.Equals(p.Input, StringComparison.OrdinalIgnoreCase));
                if (row is not null) row.Status = $"Converting {(int)(p.Progress * 100)}%";
            });
            var results = await queue.RunAsync(requests, 2, reporter, _conversion.Token);
            foreach (var result in results)
            {
                var row = _files.First(x => x.Path == result.InputPath); row.Status = result.Success ? "Done" : result.Error ?? "Failed";
                await _store.AddHistoryAsync(result);
            }
            ProgressBar.Value = 100;
            var cancelled = results.Any(x => x.Error == "Cancelled.");
            StatusText.Text = cancelled
                ? $"Conversion cancelled. {results.Count(x => x.Success)} completed."
                : $"Finished: {results.Count(x => x.Success)} converted, {results.Count(x => !x.Success)} failed. Output: {destination}";
        }
        catch (OperationCanceledException) { StatusText.Text = "Conversion cancelled."; }
        catch (Exception ex) { StatusText.Text = $"Conversion could not complete: {ex.Message}"; }
        finally
        {
            _conversion?.Dispose();
            _conversion = null;
            ConvertButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }
    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _conversion?.Cancel();
        StatusText.Text = "Cancelling…";
    }
    private static int? Parse(string value) => int.TryParse(value, out var number) && number > 0 ? number : null;
    private void Clear_Click(object sender, RoutedEventArgs e) => _files.Clear();
}

public sealed class QueueFile(string path) : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Extension => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    private string _status = "Queued";
    public string Status { get => _status; set { _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
}
