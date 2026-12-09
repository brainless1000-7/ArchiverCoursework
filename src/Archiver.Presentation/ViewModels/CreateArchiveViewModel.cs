using System.Collections.ObjectModel;
using Archiver.Application.Compression;
using Archiver.Application.Facade;
using Archiver.Application.Settings;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Presentation.Mvvm;
using Archiver.Presentation.Services;

namespace Archiver.Presentation.ViewModels;

/// <summary>Діалог «Створити архів»: вибір файлів, формату, стратегії стиснення і розміру тому.</summary>
public sealed class CreateArchiveViewModel : ObservableObject
{
    private readonly IArchiverFacade _facade;
    private readonly IDialogService _dialogs;
    private FormatInfo? _format;
    private ICompressionStrategy? _strategy;
    private string _targetPath = "";
    private bool _splitEnabled;
    private string _volumeSizeMb;
    private string _analysis = "";
    private bool _skipUnreadable;
    private int _unreadableCount;

    public CreateArchiveViewModel(IArchiverFacade facade, IDialogService dialogs, AppSettings settings,
        IReadOnlyList<string> initialSources)
    {
        _facade = facade;
        _dialogs = dialogs;
        _volumeSizeMb = settings.DefaultVolumeSizeMb.ToString();

        Formats = facade.GetFormats().Where(f => f.Capabilities.HasFlag(ArchiveCapabilities.Create)).ToList();
        Strategies = facade.CompressionStrategies;
        _format = Formats.FirstOrDefault();
        _strategy = Strategies.FirstOrDefault(s => s.Id == settings.DefaultCompression) ?? Strategies.FirstOrDefault();

        foreach (var s in initialSources) Sources.Add(s);
        if (Sources.Count > 0) SuggestTargetPath();

        AddFilesCommand = new RelayCommand(() => AddSources(_dialogs.PickFiles("Оберіть файли")));
        AddFolderCommand = new RelayCommand(() => AddSources(_dialogs.PickFolder("Оберіть папку") is { } f ? new[] { f } : null));
        RemoveSourceCommand = new RelayCommand(p => { if (p is string s) Sources.Remove(s); OnSourcesChanged(); });
        BrowseTargetCommand = new RelayCommand(BrowseTarget);
        AnalyzeCommand = new AsyncRelayCommand(AnalyzeAsync, () => Sources.Count > 0);

        if (Sources.Count > 0) _ = AnalyzeAsync();
    }

    public ObservableCollection<string> Sources { get; } = new();
    public IReadOnlyList<FormatInfo> Formats { get; }
    public IReadOnlyList<ICompressionStrategy> Strategies { get; }

    public FormatInfo? SelectedFormat
    {
        get => _format;
        set
        {
            if (SetProperty(ref _format, value)) ReplaceExtension();
        }
    }

    public ICompressionStrategy? SelectedStrategy { get => _strategy; set => SetProperty(ref _strategy, value); }
    public string TargetPath { get => _targetPath; set { if (SetProperty(ref _targetPath, value)) Revalidate(); } }
    public bool SplitEnabled { get => _splitEnabled; set { if (SetProperty(ref _splitEnabled, value)) Revalidate(); } }
    public string VolumeSizeMb { get => _volumeSizeMb; set { if (SetProperty(ref _volumeSizeMb, value)) Revalidate(); } }
    public string AnalysisText { get => _analysis; private set => SetProperty(ref _analysis, value); }
    public bool HasUnreadable => _unreadableCount > 0;
    public bool SkipUnreadable { get => _skipUnreadable; set { if (SetProperty(ref _skipUnreadable, value)) Revalidate(); } }

    public RelayCommand AddFilesCommand { get; }
    public RelayCommand AddFolderCommand { get; }
    public RelayCommand RemoveSourceCommand { get; }
    public RelayCommand BrowseTargetCommand { get; }
    public AsyncRelayCommand AnalyzeCommand { get; }

    /// <summary>null — дані коректні; інакше текст помилки для вікна.</summary>
    public string? ValidationError
    {
        get
        {
            if (Sources.Count == 0) return "Додайте хоча б один файл або папку.";
            if (SelectedFormat is null) return "Немає доступних форматів для створення архіву.";
            if (string.IsNullOrWhiteSpace(TargetPath)) return "Вкажіть шлях до архіву.";
            if (SplitEnabled && ParseVolumeBytes() is null) return "Розмір тому має бути додатним числом (МБ).";
            if (HasUnreadable && !SkipUnreadable) return "Частину файлів неможливо прочитати: увімкніть «Пропустити недоступні» або закрийте програми, що їх блокують.";
            return null;
        }
    }

    public bool CanConfirm => ValidationError is null;

    public CreateArchiveRequest BuildRequest()
    {
        if (ValidationError is { } error) throw new ArchiveException(error);
        return new CreateArchiveRequest(
            Sources.ToList(),
            TargetPath,
            SelectedFormat!.Format,
            SelectedStrategy?.Id ?? "adaptive",
            SplitEnabled ? ParseVolumeBytes() : null,
            SkipUnreadable);
    }

    public async Task AnalyzeAsync()
    {
        try
        {
            AnalysisText = "Аналіз вибраних файлів…";
            var summary = await _facade.AnalyzeSelectionAsync(Sources.ToList());
            _unreadableCount = summary.UnreadableFiles.Count;
            AnalysisText = $"Файлів: {summary.FileCount}, папок: {summary.DirectoryCount}, обсяг: {Format.Bytes(summary.TotalBytes)}" +
                           (HasUnreadable ? $". Недоступно для читання: {_unreadableCount}" : "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArchiveException)
        {
            AnalysisText = $"Не вдалося проаналізувати: {ex.Message}";
        }
        OnPropertyChanged(nameof(HasUnreadable));
        Revalidate();
    }

    private void Revalidate()
    {
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(CanConfirm));
    }

    private void AddSources(IReadOnlyList<string>? paths)
    {
        if (paths is null) return;
        foreach (var p in paths.Where(p => !Sources.Contains(p))) Sources.Add(p);
        if (string.IsNullOrWhiteSpace(TargetPath)) SuggestTargetPath();
        OnSourcesChanged();
    }

    private void OnSourcesChanged()
    {
        AnalyzeCommand.RaiseCanExecuteChanged();
        Revalidate();
        if (Sources.Count > 0) _ = AnalyzeAsync();
        else AnalysisText = "";
    }

    private void BrowseTarget()
    {
        if (SelectedFormat is null) return;
        var path = _dialogs.SaveArchiveFile(SelectedFormat.Format, TargetPath);
        if (path is not null) TargetPath = path;
    }

    private void SuggestTargetPath()
    {
        if (SelectedFormat is null || Sources.Count == 0) return;
        var first = Sources[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var directory = Path.GetDirectoryName(first) ?? "";
        var name = Sources.Count == 1 ? Path.GetFileNameWithoutExtension(first) : Path.GetFileName(directory);
        if (string.IsNullOrEmpty(name)) name = "archive";
        TargetPath = Path.Combine(directory, name + SelectedFormat.Format.DefaultExtension());
    }

    private void ReplaceExtension()
    {
        if (SelectedFormat is null || string.IsNullOrWhiteSpace(TargetPath)) return;
        var path = TargetPath;
        foreach (var ext in new[] { ".tar.gz", ".tgz", ".zip", ".rar", ".ace" })
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^ext.Length];
                break;
            }
        }
        TargetPath = path + SelectedFormat.Format.DefaultExtension();
    }

    private long? ParseVolumeBytes() =>
        double.TryParse(VolumeSizeMb.Replace(',', '.'), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var mb) && mb > 0
            ? (long)(mb * 1024 * 1024)
            : null;
}
