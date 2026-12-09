using System.Collections.ObjectModel;
using Archiver.Application.Facade;
using Archiver.Application.Settings;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.FileTree;
using Archiver.Domain.FileTree.Visitors;
using Archiver.Domain.Network;
using Archiver.Presentation.Mvvm;
using Archiver.Presentation.Services;

namespace Archiver.Presentation.ViewModels;

/// <summary>
/// Модель головного вікна: навігація вмістом архіву, команди над ним,
/// індикатор прогресу і скасування. Усі дії делегуються фасаду.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly IArchiverFacade _facade;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private readonly AppSettings _settings;

    private ArchiveContents? _contents;
    private DirectoryNode? _currentDirectory;
    private IReadOnlyList<EntryItemViewModel> _selection = Array.Empty<EntryItemViewModel>();
    private CancellationTokenSource? _cts;
    private bool _isBusy;
    private double _progress;
    private string _status = "Готово";
    private string? _operation;

    public MainViewModel(IArchiverFacade facade, IDialogService dialogs, IUiDispatcher dispatcher, AppSettings settings)
    {
        _facade = facade;
        _dialogs = dialogs;
        _dispatcher = dispatcher;
        _settings = settings;

        OpenArchiveCommand = Async(() => OpenArchiveAsync(null), () => !IsBusy);
        CreateArchiveCommand = Async(() => CreateArchiveAsync(Array.Empty<string>()), () => !IsBusy);
        CloseArchiveCommand = new RelayCommand(CloseArchive, () => !IsBusy && IsArchiveOpen);
        AddFilesCommand = Async(() => AddAsync(_dialogs.PickFiles("Оберіть файли для додавання")), () => Can(ArchiveCapabilities.Modify));
        AddFolderCommand = Async(() => AddAsync(_dialogs.PickFolder("Оберіть папку для додавання") is { } f ? new[] { f } : null), () => Can(ArchiveCapabilities.Modify));
        RemoveCommand = Async(RemoveSelectedAsync, () => Can(ArchiveCapabilities.Modify) && _selection.Count > 0);
        ExtractAllCommand = Async(() => ExtractAsync(selectedOnly: false), () => Can(ArchiveCapabilities.Extract));
        ExtractSelectedCommand = Async(() => ExtractAsync(selectedOnly: true), () => Can(ArchiveCapabilities.Extract) && _selection.Count > 0);
        EditMetadataCommand = Async(EditMetadataAsync, () => !IsBusy && IsArchiveOpen);
        TestCommand = Async(TestAsync, () => !IsBusy);
        ChecksumCommand = new RelayCommand(ShowChecksum, () => !IsBusy);
        SplitCommand = Async(SplitAsync, () => !IsBusy && IsArchiveOpen);
        MergeCommand = Async(MergeAsync, () => !IsBusy);
        PeersCommand = new RelayCommand(ShowPeers, () => !IsBusy);
        HistoryCommand = new RelayCommand(() => _dialogs.ShowHistory(new HistoryViewModel(_facade)));
        GoUpCommand = new RelayCommand(GoUp, () => _currentDirectory is { IsRoot: false });
        OpenItemCommand = new RelayCommand(p => OpenItem(p as EntryItemViewModel), p => p is EntryItemViewModel { IsDirectory: true });
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);

        _facade.ArchiveReceived += (_, archive) => _dispatcher.Post(() => OnArchiveReceived(archive));
    }

    // ---------- Властивості для прив'язки ----------

    public ObservableCollection<EntryItemViewModel> Items { get; } = new();

    public bool IsArchiveOpen => _contents is not null;
    public string Title => _contents is null ? "Архіватор" : $"{Path.GetFileName(_contents.ArchivePath)} — Архіватор";
    public string? ArchivePath => _contents?.ArchivePath;
    public string CurrentPath => _contents is null ? "" : $"{Path.GetFileName(_contents.ArchivePath)}/{_currentDirectory?.Path}";

    public string FormatText => _contents is null
        ? ""
        : $"{_contents.Format.DisplayName()}{(_contents.Capabilities.HasFlag(ArchiveCapabilities.Modify) ? "" : " · лише читання")}";

    public string SummaryText
    {
        get
        {
            if (_contents is null) return "Відкрийте архів або перетягніть файли у вікно";
            var stats = new StatisticsVisitor();
            _contents.Root.Accept(stats);
            var ratio = stats.TotalBytes > 0 ? 100.0 * _contents.ArchiveBytes / stats.TotalBytes : 100;
            return $"Файлів: {stats.FileCount}, папок: {stats.DirectoryCount}, " +
                   $"обсяг: {Format.Bytes(stats.TotalBytes)}, архів: {Format.Bytes(_contents.ArchiveBytes)} ({ratio:0}%)";
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value)) RefreshCommands();
        }
    }

    public double ProgressPercent { get => _progress; private set => SetProperty(ref _progress, value); }
    public string StatusText { get => _status; private set => SetProperty(ref _status, value); }
    public string? CurrentOperation { get => _operation; private set => SetProperty(ref _operation, value); }

    // ---------- Команди ----------

    public AsyncRelayCommand OpenArchiveCommand { get; }
    public AsyncRelayCommand CreateArchiveCommand { get; }
    public RelayCommand CloseArchiveCommand { get; }
    public AsyncRelayCommand AddFilesCommand { get; }
    public AsyncRelayCommand AddFolderCommand { get; }
    public AsyncRelayCommand RemoveCommand { get; }
    public AsyncRelayCommand ExtractAllCommand { get; }
    public AsyncRelayCommand ExtractSelectedCommand { get; }
    public AsyncRelayCommand EditMetadataCommand { get; }
    public AsyncRelayCommand TestCommand { get; }
    public RelayCommand ChecksumCommand { get; }
    public AsyncRelayCommand SplitCommand { get; }
    public AsyncRelayCommand MergeCommand { get; }
    public RelayCommand PeersCommand { get; }
    public RelayCommand HistoryCommand { get; }
    public RelayCommand GoUpCommand { get; }
    public RelayCommand OpenItemCommand { get; }
    public RelayCommand CancelCommand { get; }

    /// <summary>Викликається вікном при зміні виділення у списку.</summary>
    public void UpdateSelection(IEnumerable<EntryItemViewModel> selected)
    {
        _selection = selected.ToList();
        RefreshCommands();
    }

    // ---------- Сценарії ----------

    public async Task OpenArchiveAsync(string? path)
    {
        path ??= _dialogs.OpenArchiveFile();
        if (path is null) return;
        await RunAsync("Відкриття архіву", async (_, ct) =>
        {
            var contents = await _facade.OpenArchiveAsync(path, ct);
            ShowContents(contents, keepPath: null);
            StatusText = $"Відкрито {Path.GetFileName(path)}";
        });
    }

    /// <summary>Перетягування файлів у вікно (NFR-03).</summary>
    public async Task HandleDropAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || IsBusy) return;
        if (_contents is not null && _contents.Capabilities.HasFlag(ArchiveCapabilities.Modify))
        {
            await AddAsync(paths);
        }
        else if (paths.Count == 1 && File.Exists(paths[0]) && LooksLikeArchive(paths[0]))
        {
            await OpenArchiveAsync(paths[0]);
        }
        else
        {
            await CreateArchiveAsync(paths);
        }
    }

    public async Task CreateArchiveAsync(IReadOnlyList<string> initialSources)
    {
        var dialog = new CreateArchiveViewModel(_facade, _dialogs, _settings, initialSources);
        if (!_dialogs.ShowCreateArchive(dialog)) return;

        var request = dialog.BuildRequest();
        await RunAsync("Створення архіву", async (progress, ct) =>
        {
            var result = await _facade.CreateArchiveAsync(request, progress, ct);
            if (result.OutputFiles.Count == 1)
            {
                ShowContents(await _facade.OpenArchiveAsync(result.ArchivePath, ct), keepPath: null);
                StatusText = $"Створено {Path.GetFileName(result.ArchivePath)} ({result.FileCount} файлів)";
            }
            else
            {
                StatusText = $"Створено {result.OutputFiles.Count - 1} том(ів) у {Path.GetDirectoryName(result.ArchivePath)}";
                _dialogs.ShowInfo($"Архів розбито на томи:{Environment.NewLine}" +
                                  string.Join(Environment.NewLine, result.OutputFiles.Select(Path.GetFileName)));
            }
        });
    }

    private async Task AddAsync(IReadOnlyList<string>? sources)
    {
        if (sources is null || sources.Count == 0 || _contents is null) return;
        var path = _contents.ArchivePath;
        await RunAsync("Додавання файлів", async (progress, ct) =>
        {
            await _facade.AddFilesAsync(path, sources, _settings.DefaultCompression, progress, ct);
            await ReloadAsync(ct);
            StatusText = $"Додано: {sources.Count} елемент(ів)";
        });
    }

    private async Task RemoveSelectedAsync()
    {
        if (_contents is null || _selection.Count == 0) return;
        var names = string.Join(", ", _selection.Take(3).Select(s => s.Name)) + (_selection.Count > 3 ? " …" : "");
        if (!_dialogs.Confirm($"Видалити з архіву: {names}?")) return;

        var nodes = _selection.Select(s => s.Node).ToList();
        var path = _contents.ArchivePath;
        await RunAsync("Видалення", async (progress, ct) =>
        {
            await _facade.RemoveEntriesAsync(path, nodes, progress, ct);
            await ReloadAsync(ct);
            StatusText = "Елементи видалено";
        });
    }

    private async Task ExtractAsync(bool selectedOnly)
    {
        if (_contents is null) return;
        var destination = _dialogs.PickFolder("Оберіть папку для розпакування");
        if (destination is null) return;

        var nodes = selectedOnly ? _selection.Select(s => s.Node).ToList() : null;
        var path = _contents.ArchivePath;
        await RunAsync("Розпакування", async (progress, ct) =>
        {
            await _facade.ExtractAsync(path, destination, nodes, progress, ct);
            StatusText = $"Розпаковано до {destination}";
        });
    }

    private async Task EditMetadataAsync()
    {
        if (_contents is null) return;
        var path = _contents.ArchivePath;
        ArchiveMetadata? metadata = null;
        await RunAsync("Читання метаданих", async (_, ct) => metadata = await _facade.GetMetadataAsync(path, ct));
        if (metadata is null) return;

        var dialog = new MetadataViewModel(metadata, _contents.Format, _contents.Capabilities);
        if (!_dialogs.ShowMetadata(dialog)) return;

        await RunAsync("Збереження метаданих", async (_, ct) =>
        {
            await _facade.SaveMetadataAsync(dialog.ToMetadata(), ct);
            await ReloadAsync(ct);
            StatusText = "Метадані збережено";
        });
    }

    private async Task TestAsync()
    {
        var path = _contents?.ArchivePath ?? _dialogs.OpenArchiveFile();
        if (path is null) return;
        await RunAsync("Тестування архіву", async (progress, ct) =>
        {
            var report = await _facade.TestArchiveAsync(path, progress, ct);
            StatusText = report.IsHealthy ? "Пошкоджень не виявлено" : "Виявлено пошкодження";
            _dialogs.ShowIntegrityReport(new IntegrityReportViewModel(report));
        });
    }

    private void ShowChecksum()
    {
        var path = _contents?.ArchivePath ?? _dialogs.OpenFile("Файл для перевірки контрольної суми", "Усі файли|*.*");
        if (path is null) return;
        _dialogs.ShowChecksum(new ChecksumViewModel(_facade, _dialogs, path, _settings.DefaultChecksum));
    }

    private async Task SplitAsync()
    {
        if (_contents is null) return;
        var input = _dialogs.Prompt("Розбиття на томи", "Розмір одного тому, МБ:", _settings.DefaultVolumeSizeMb.ToString());
        if (input is null) return;
        if (!double.TryParse(input.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var mb) || mb <= 0)
        {
            _dialogs.ShowError("Введіть додатне число мегабайтів.");
            return;
        }

        var path = _contents.ArchivePath;
        await RunAsync("Розбиття на томи", async (progress, ct) =>
        {
            var parts = await _facade.SplitArchiveAsync(path, (long)(mb * 1024 * 1024), progress, ct);
            StatusText = $"Створено томів: {parts.Count}";
            _dialogs.ShowInfo($"Створено томів: {parts.Count}. Маніфест контрольних сум: {Path.GetFileName(path)}.sha256");
        });
    }

    private async Task MergeAsync()
    {
        var first = _dialogs.OpenFile("Оберіть перший том", "Перший том|*.001|Усі файли|*.*");
        if (first is null) return;
        await RunAsync("Збирання томів", async (progress, ct) =>
        {
            var output = await _facade.MergeVolumesAsync(first, progress, ct);
            StatusText = $"Зібрано {Path.GetFileName(output)}";
            if (_dialogs.Confirm($"Томи зібрано у «{Path.GetFileName(output)}». Відкрити архів?"))
                ShowContents(await _facade.OpenArchiveAsync(output, ct), keepPath: null);
        });
    }

    private void ShowPeers() =>
        _dialogs.ShowPeers(new PeersViewModel(_facade, _dialogs, _dispatcher, _contents?.ArchivePath));

    private void OnArchiveReceived(ReceivedArchive archive)
    {
        if (!archive.ChecksumVerified)
        {
            StatusText = $"Відхилено файл від {archive.SenderName}: контрольна сума не збіглася";
            return;
        }
        StatusText = $"Отримано {Path.GetFileName(archive.SavedPath)} від {archive.SenderName}";
        if (!IsBusy && _dialogs.Confirm(
                $"Вузол «{archive.SenderName}» надіслав архів «{Path.GetFileName(archive.SavedPath)}».{Environment.NewLine}" +
                $"Контрольну суму SHA-256 перевірено. Відкрити?"))
        {
            _ = OpenArchiveAsync(archive.SavedPath);
        }
    }

    // ---------- Навігація ----------

    private void CloseArchive()
    {
        _contents = null;
        _currentDirectory = null;
        Items.Clear();
        NotifyArchiveChanged();
    }

    private void GoUp()
    {
        if (_currentDirectory?.Parent is { } parent) Navigate(parent);
    }

    public void OpenItem(EntryItemViewModel? item)
    {
        if (item?.Node is DirectoryNode dir) Navigate(dir);
    }

    private void Navigate(DirectoryNode directory)
    {
        _currentDirectory = directory;
        Items.Clear();
        foreach (var node in directory.Children
                     .OrderByDescending(n => n is DirectoryNode)
                     .ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase))
            Items.Add(new EntryItemViewModel(node));
        _selection = Array.Empty<EntryItemViewModel>();
        OnPropertyChanged(nameof(CurrentPath));
        RefreshCommands();
    }

    private void ShowContents(ArchiveContents contents, string? keepPath)
    {
        _contents = contents;
        var target = keepPath is null ? null : contents.Root.Find(keepPath) as DirectoryNode;
        Navigate(target ?? contents.Root);
        NotifyArchiveChanged();
    }

    private async Task ReloadAsync(CancellationToken ct)
    {
        if (_contents is null) return;
        ShowContents(await _facade.OpenArchiveAsync(_contents.ArchivePath, ct), _currentDirectory?.Path);
    }

    private void NotifyArchiveChanged()
    {
        OnPropertyChanged(nameof(IsArchiveOpen));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(ArchivePath));
        OnPropertyChanged(nameof(CurrentPath));
        OnPropertyChanged(nameof(FormatText));
        OnPropertyChanged(nameof(SummaryText));
        RefreshCommands();
    }

    // ---------- Інфраструктура команд ----------

    /// <summary>
    /// Запуск тривалої операції: індикатор прогресу, можливість скасування і перетворення
    /// винятків на повідомлення. Жодна помилка операції не завершує роботу застосунку (NFR-02).
    /// </summary>
    private async Task RunAsync(string operation, Func<IProgress<OperationProgress>, CancellationToken, Task> action)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        CurrentOperation = operation;
        ProgressPercent = 0;
        StatusText = $"{operation}…";
        IsBusy = true;

        // Progress<T>, створений у потоці інтерфейсу, сам переносить звіти в цей потік.
        var progress = new Progress<OperationProgress>(p =>
        {
            ProgressPercent = p.Percent;
            if (p.CurrentItem is not null) StatusText = $"{operation}: {p.CurrentItem}";
        });

        try
        {
            await action(progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = $"{operation}: скасовано";
        }
        catch (ArchiveException ex)
        {
            StatusText = $"{operation}: помилка";
            _dialogs.ShowError(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusText = $"{operation}: помилка доступу до файлу";
            _dialogs.ShowError(ex.Message);
        }
        catch (Exception ex)
        {
            StatusText = $"{operation}: неочікувана помилка";
            _dialogs.ShowError($"Неочікувана помилка: {ex.Message}");
        }
        finally
        {
            _cts = null;
            CurrentOperation = null;
            ProgressPercent = 0;
            IsBusy = false;
        }
    }

    private bool Can(ArchiveCapabilities capability) =>
        !IsBusy && _contents is not null && _contents.Capabilities.HasFlag(capability);

    private AsyncRelayCommand Async(Func<Task> execute, Func<bool> canExecute) => new(execute, canExecute);

    private static bool LooksLikeArchive(string path) =>
        new[] { ".zip", ".tar.gz", ".tgz", ".rar", ".ace", ".001" }
            .Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase));

    private void RefreshCommands()
    {
        foreach (var command in new object[]
                 {
                     OpenArchiveCommand, CreateArchiveCommand, CloseArchiveCommand, AddFilesCommand, AddFolderCommand,
                     RemoveCommand, ExtractAllCommand, ExtractSelectedCommand, EditMetadataCommand, TestCommand,
                     ChecksumCommand, SplitCommand, MergeCommand, PeersCommand, GoUpCommand, OpenItemCommand, CancelCommand
                 })
        {
            switch (command)
            {
                case RelayCommand r: r.RaiseCanExecuteChanged(); break;
                case AsyncRelayCommand a: a.RaiseCanExecuteChanged(); break;
            }
        }
    }
}

/// <summary>Рядок таблиці вмісту архіву.</summary>
public sealed class EntryItemViewModel
{
    public EntryItemViewModel(ArchiveNode node) => Node = node;

    public ArchiveNode Node { get; }
    public string Name => Node.Name;
    public bool IsDirectory => Node is DirectoryNode;
    public string Icon => IsDirectory ? "📁" : "📄";

    public string SizeText => Node switch
    {
        FileNode f => Format.Bytes(f.Size),
        DirectoryNode d => $"{d.Children.Count} ел.",
        _ => ""
    };

    public string CompressedText => Node is FileNode { CompressedSize: { } c } ? Format.Bytes(c) : "";

    public string RatioText => Node is FileNode { CompressedSize: { } c, Size: > 0 } f ? $"{100.0 * c / f.Size:0}%" : "";

    public string ModifiedText => Node switch
    {
        FileNode { Modified: { } m } => m.LocalDateTime.ToString("dd.MM.yyyy HH:mm"),
        DirectoryNode { Modified: { } m } => m.LocalDateTime.ToString("dd.MM.yyyy HH:mm"),
        _ => ""
    };

    public string CrcText => Node is FileNode { Crc32: { } crc } ? crc.ToString("X8") : "";
}
