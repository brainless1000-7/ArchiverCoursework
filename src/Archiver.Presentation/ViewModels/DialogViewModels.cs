using System.Collections.ObjectModel;
using Archiver.Application.Checksums;
using Archiver.Application.Facade;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.History;
using Archiver.Domain.Network;
using Archiver.Presentation.Mvvm;
using Archiver.Presentation.Services;

namespace Archiver.Presentation.ViewModels;

/// <summary>Вікно метаданих архіву (FR-06).</summary>
public sealed class MetadataViewModel : ObservableObject
{
    private readonly ArchiveMetadata _source;
    private string? _comment;
    private string? _author;
    private string _tags;

    public MetadataViewModel(ArchiveMetadata source, ArchiveFormat format, ArchiveCapabilities capabilities)
    {
        _source = source;
        _comment = source.Comment;
        _author = source.Author;
        _tags = string.Join(", ", source.Tags);
        CommentLocationText = capabilities.HasFlag(ArchiveCapabilities.Comment)
            ? $"Коментар буде записано в заголовок архіву {format.DisplayName()}."
            : $"Формат {format.DisplayName()} не має поля коментаря: усі метадані зберігаються в базі застосунку.";
        LastUpdatedText = source.UpdatedAt is { } t ? $"Востаннє змінено: {t:dd.MM.yyyy HH:mm}" : "Метадані ще не редагувалися";
    }

    public string ArchiveName => Path.GetFileName(_source.ArchivePath);
    public string CommentLocationText { get; }
    public string LastUpdatedText { get; }
    public string? Comment { get => _comment; set => SetProperty(ref _comment, value); }
    public string? Author { get => _author; set => SetProperty(ref _author, value); }
    public string TagsText { get => _tags; set => SetProperty(ref _tags, value); }

    public ArchiveMetadata ToMetadata() => new()
    {
        ArchivePath = _source.ArchivePath,
        Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment,
        Author = string.IsNullOrWhiteSpace(Author) ? null : Author.Trim(),
        Tags = TagsText.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList()
    };
}

/// <summary>Вікно контрольної суми (FR-07): обчислення та порівняння з еталоном.</summary>
public sealed class ChecksumViewModel : ObservableObject
{
    private readonly IArchiverFacade _facade;
    private readonly IDialogService _dialogs;
    private string _algorithm;
    private string _computed = "";
    private string _expected = "";
    private string _result = "";
    private bool? _matches;
    private double _progress;
    private CancellationTokenSource? _cts;

    public ChecksumViewModel(IArchiverFacade facade, IDialogService dialogs, string filePath, string defaultAlgorithm)
    {
        _facade = facade;
        _dialogs = dialogs;
        FilePath = filePath;
        Algorithms = facade.ChecksumAlgorithms;
        _algorithm = Algorithms.Contains(defaultAlgorithm) ? defaultAlgorithm : Algorithms[0];

        ComputeCommand = new AsyncRelayCommand(ComputeAsync);
        VerifyCommand = new AsyncRelayCommand(VerifyAsync, () => !string.IsNullOrWhiteSpace(ExpectedHash));
        LoadExpectedCommand = new RelayCommand(LoadExpected);
        CancelCommand = new RelayCommand(() => _cts?.Cancel());
    }

    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);
    public IReadOnlyList<string> Algorithms { get; }
    public string SelectedAlgorithm { get => _algorithm; set => SetProperty(ref _algorithm, value); }
    public string ComputedHash { get => _computed; private set => SetProperty(ref _computed, value); }
    public string ResultText { get => _result; private set => SetProperty(ref _result, value); }
    public bool? Matches { get => _matches; private set => SetProperty(ref _matches, value); }
    public double ProgressPercent { get => _progress; private set => SetProperty(ref _progress, value); }

    public string ExpectedHash
    {
        get => _expected;
        set
        {
            if (!SetProperty(ref _expected, value)) return;
            // Алгоритм підбирається за довжиною вставленого хешу.
            if (ChecksumService.GuessAlgorithm(value) is { } guess && Algorithms.Contains(guess))
                SelectedAlgorithm = guess;
            VerifyCommand.RaiseCanExecuteChanged();
        }
    }

    public AsyncRelayCommand ComputeCommand { get; }
    public AsyncRelayCommand VerifyCommand { get; }
    public RelayCommand LoadExpectedCommand { get; }
    public RelayCommand CancelCommand { get; }

    public Task ComputeAsync() => RunAsync(async (progress, ct) =>
    {
        ComputedHash = await _facade.ComputeChecksumAsync(FilePath, SelectedAlgorithm, progress, ct);
        ResultText = $"{SelectedAlgorithm} обчислено";
        Matches = null;
    });

    public Task VerifyAsync() => RunAsync(async (progress, ct) =>
    {
        var verification = await _facade.VerifyChecksumAsync(FilePath, SelectedAlgorithm, ExpectedHash, progress, ct);
        ComputedHash = verification.Actual;
        Matches = verification.Matches;
        ResultText = verification.Matches
            ? "Контрольна сума збігається: файл не змінено."
            : "Контрольна сума НЕ збігається: файл пошкоджено або змінено.";
    });

    private void LoadExpected()
    {
        var path = _dialogs.OpenFile("Файл з контрольною сумою", "Контрольні суми|*.sha256;*.md5;*.sfv;*.txt|Усі файли|*.*");
        if (path is null) return;
        var hash = ChecksumService.ReadExpectedFromFile(path, FileName);
        if (hash is null) _dialogs.ShowError($"У файлі немає контрольної суми для «{FileName}».");
        else ExpectedHash = hash;
    }

    private async Task RunAsync(Func<IProgress<OperationProgress>, CancellationToken, Task> action)
    {
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            await action(new Progress<OperationProgress>(p => ProgressPercent = p.Percent), cts.Token);
        }
        catch (OperationCanceledException) { ResultText = "Скасовано"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArchiveException)
        {
            ResultText = $"Помилка: {ex.Message}";
        }
        finally
        {
            _cts = null;
            ProgressPercent = 0;
        }
    }
}

/// <summary>Звіт про тестування архіву (FR-08).</summary>
public sealed class IntegrityReportViewModel
{
    public IntegrityReportViewModel(IntegrityReport report)
    {
        Report = report;
        Items = report.CorruptedEntries;
    }

    public IntegrityReport Report { get; }
    public IReadOnlyList<CorruptedEntry> Items { get; }
    public bool IsHealthy => Report.IsHealthy;
    public string ArchiveName => Path.GetFileName(Report.ArchivePath);

    public string StatusText => Report switch
    {
        { FatalError: { } error } => $"Архів пошкоджено критично: {error}",
        { IsHealthy: true } => $"Пошкоджень не виявлено. Перевірено записів: {Report.CheckedEntries}.",
        _ => $"Виявлено пошкоджених записів: {Report.CorruptedEntries.Count} (перевірено: {Report.CheckedEntries})."
    };
}

/// <summary>Вікно P2P-обміну (FR-10).</summary>
public sealed class PeersViewModel : ObservableObject, IDisposable
{
    private readonly IArchiverFacade _facade;
    private readonly IDialogService _dialogs;
    private readonly IUiDispatcher _dispatcher;
    private PeerInfo? _selected;
    private string _address = "";
    private string _port = "47800";
    private string _name = "";
    private string _status = "";
    private double _progress;
    private string? _filePath;

    public PeersViewModel(IArchiverFacade facade, IDialogService dialogs, IUiDispatcher dispatcher, string? filePath)
    {
        _facade = facade;
        _dialogs = dialogs;
        _dispatcher = dispatcher;
        _filePath = filePath;

        RefreshCommand = new RelayCommand(Refresh);
        AddPeerCommand = new RelayCommand(AddPeer);
        ChooseFileCommand = new RelayCommand(() =>
        {
            if (_dialogs.OpenFile("Файл для надсилання", "Архіви|*.zip;*.tar.gz;*.tgz;*.rar;*.ace;*.0*|Усі файли|*.*") is { } f)
                FilePath = f;
        });
        SendCommand = new AsyncRelayCommand(SendAsync, () => SelectedPeer is not null && FilePath is not null);

        _facade.PeerDiscovered += OnPeerDiscovered;
        _facade.ArchiveReceived += OnArchiveReceived;
        Refresh();
    }

    public ObservableCollection<PeerInfo> Peers { get; } = new();
    public ObservableCollection<string> Log { get; } = new();

    public PeerInfo? SelectedPeer
    {
        get => _selected;
        set { if (SetProperty(ref _selected, value)) SendCommand.RaiseCanExecuteChanged(); }
    }

    public string? FilePath
    {
        get => _filePath;
        set { if (SetProperty(ref _filePath, value)) SendCommand.RaiseCanExecuteChanged(); }
    }

    public string ManualAddress { get => _address; set => SetProperty(ref _address, value); }
    public string ManualPort { get => _port; set => SetProperty(ref _port, value); }
    public string ManualName { get => _name; set => SetProperty(ref _name, value); }
    public string StatusText { get => _status; private set => SetProperty(ref _status, value); }
    public double ProgressPercent { get => _progress; private set => SetProperty(ref _progress, value); }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand AddPeerCommand { get; }
    public RelayCommand ChooseFileCommand { get; }
    public AsyncRelayCommand SendCommand { get; }

    public void Refresh()
    {
        Peers.Clear();
        foreach (var p in _facade.GetPeers().OrderBy(p => p.Name)) Peers.Add(p);
        StatusText = Peers.Count == 0
            ? "Вузлів не знайдено. Додайте вузол вручну за IP-адресою та портом."
            : $"Доступно вузлів: {Peers.Count}";
    }

    private void AddPeer()
    {
        if (string.IsNullOrWhiteSpace(ManualAddress) || !int.TryParse(ManualPort, out var port) || port is < 1 or > 65535)
        {
            _dialogs.ShowError("Вкажіть IP-адресу (або ім'я ПК) і порт від 1 до 65535.");
            return;
        }
        var peer = new PeerInfo
        {
            Address = ManualAddress.Trim(),
            Port = port,
            Name = string.IsNullOrWhiteSpace(ManualName) ? ManualAddress.Trim() : ManualName.Trim(),
            LastSeen = DateTime.Now
        };
        _facade.SavePeer(peer);
        Refresh();
        SelectedPeer = Peers.FirstOrDefault(p => p.Endpoint == peer.Endpoint);
    }

    public async Task SendAsync()
    {
        if (SelectedPeer is null || FilePath is null) return;
        var peer = SelectedPeer;
        try
        {
            StatusText = $"Надсилання {Path.GetFileName(FilePath)} вузлу {peer}…";
            var result = await _facade.SendToPeerAsync(FilePath, peer,
                new Progress<OperationProgress>(p => ProgressPercent = p.Percent));
            StatusText = "Надіслано. Отримувач підтвердив контрольну суму SHA-256.";
            Log.Insert(0, $"{DateTime.Now:HH:mm:ss}  → {peer.Name}: {Path.GetFileName(FilePath)} ({Format.Bytes(result.BytesSent)})");
        }
        catch (ArchiveException ex)
        {
            StatusText = ex.Message;
            Log.Insert(0, $"{DateTime.Now:HH:mm:ss}  ✗ {peer.Name}: {ex.Message}");
        }
        finally
        {
            ProgressPercent = 0;
        }
    }

    private void OnPeerDiscovered(object? sender, PeerInfo peer) => _dispatcher.Post(Refresh);

    private void OnArchiveReceived(object? sender, ReceivedArchive archive) => _dispatcher.Post(() =>
        Log.Insert(0, archive.ChecksumVerified
            ? $"{DateTime.Now:HH:mm:ss}  ← {archive.SenderName}: {Path.GetFileName(archive.SavedPath)} (SHA-256 OK)"
            : $"{DateTime.Now:HH:mm:ss}  ✗ {archive.SenderName}: файл відхилено, контрольна сума не збіглася"));

    public void Dispose()
    {
        _facade.PeerDiscovered -= OnPeerDiscovered;
        _facade.ArchiveReceived -= OnArchiveReceived;
    }
}

/// <summary>Журнал операцій (FR-11).</summary>
public sealed class HistoryViewModel : ObservableObject
{
    private readonly IArchiverFacade _facade;

    public HistoryViewModel(IArchiverFacade facade)
    {
        _facade = facade;
        RefreshCommand = new RelayCommand(Refresh);
        Refresh();
    }

    public ObservableCollection<HistoryItem> Records { get; } = new();
    public RelayCommand RefreshCommand { get; }

    public void Refresh()
    {
        Records.Clear();
        foreach (var r in _facade.GetHistory()) Records.Add(new HistoryItem(r));
    }

    public sealed class HistoryItem(OperationRecord record)
    {
        public string Time => record.Timestamp.ToString("dd.MM.yyyy HH:mm:ss");
        public string Operation => Describe(record.Type);
        public string Archive => Path.GetFileName(record.ArchivePath);
        public string FullPath => record.ArchivePath;
        public string Result => record.Success ? "Успішно" : "Помилка";
        public bool Success => record.Success;
        public string Details => record.Details ?? "";
        public string Duration => record.Duration.TotalSeconds < 1 ? $"{record.Duration.TotalMilliseconds:0} мс" : $"{record.Duration.TotalSeconds:0.0} с";

        private static string Describe(OperationType type) => type switch
        {
            OperationType.Create => "Створення",
            OperationType.Open => "Відкриття",
            OperationType.Add => "Додавання",
            OperationType.Remove => "Видалення",
            OperationType.Extract => "Розпакування",
            OperationType.EditMetadata => "Метадані",
            OperationType.Checksum => "Контрольна сума",
            OperationType.Test => "Тестування",
            OperationType.Split => "Розбиття на томи",
            OperationType.Merge => "Збирання томів",
            OperationType.PeerSend => "P2P: надсилання",
            OperationType.PeerReceive => "P2P: отримання",
            _ => type.ToString()
        };
    }
}
