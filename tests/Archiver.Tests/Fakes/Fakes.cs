using System.Collections.Concurrent;
using Archiver.Application.Abstractions;
using Archiver.Application.Facade;
using Archiver.Application.Settings;
using Archiver.Domain.Archives;
using Archiver.Domain.History;
using Archiver.Domain.Network;
using Archiver.Infrastructure;
using Archiver.Infrastructure.Processes;
using Archiver.Presentation.Services;
using Archiver.Presentation.ViewModels;

namespace Archiver.Tests.Fakes;

public sealed class InMemoryHistory : IOperationHistoryRepository
{
    public ConcurrentQueue<OperationRecord> Records { get; } = new();
    public void Add(OperationRecord record) => Records.Enqueue(record);
    public IReadOnlyList<OperationRecord> GetRecent(int count) => Records.Reverse().Take(count).ToList();
    public IReadOnlyList<OperationRecord> GetForArchive(string archivePath) => Records.Where(r => r.ArchivePath == archivePath).ToList();
}

public sealed class InMemoryMetadata : IMetadataRepository
{
    private readonly Dictionary<string, ArchiveMetadata> _items = new(StringComparer.OrdinalIgnoreCase);
    public ArchiveMetadata? Find(string archivePath) => _items.GetValueOrDefault(Path.GetFullPath(archivePath));
    public void Save(ArchiveMetadata metadata) => _items[Path.GetFullPath(metadata.ArchivePath)] = metadata;
}

public sealed class InMemoryPeers : IPeerRepository
{
    private readonly Dictionary<Guid, PeerInfo> _items = new();
    public IReadOnlyList<PeerInfo> GetAll() => _items.Values.ToList();
    public void Upsert(PeerInfo peer) => _items[peer.NodeId] = peer;
    public void Remove(Guid nodeId) => _items.Remove(nodeId);
}

/// <summary>Сховище, яке завжди падає — для перевірки, що збій журналу не ламає операцію.</summary>
public sealed class FailingHistory : IOperationHistoryRepository
{
    public void Add(OperationRecord record) => throw new IOException("Диск переповнено");
    public IReadOnlyList<OperationRecord> GetRecent(int count) => throw new IOException("Диск переповнено");
    public IReadOnlyList<OperationRecord> GetForArchive(string archivePath) => throw new IOException();
}

/// <summary>Підміна запуску процесів: запам'ятовує аргументи і повертає заданий результат.</summary>
public sealed class FakeProcessRunner : IProcessRunner
{
    public List<IReadOnlyList<string>> Calls { get; } = new();
    public Func<IReadOnlyList<string>, ProcessResult> Respond { get; set; } = _ => new ProcessResult(0, "", "");

    public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, CancellationToken ct)
    {
        Calls.Add(arguments);
        return Task.FromResult(Respond(arguments));
    }
}

public static class TestFacade
{
    public static (ArchiverFacade Facade, InMemoryHistory History, InMemoryMetadata Metadata) Create(
        IPeerNetwork? network = null, IOperationHistoryRepository? history = null)
    {
        var h = new InMemoryHistory();
        var m = new InMemoryMetadata();
        var facade = CoreComposition.CreateFacade(new AppSettings(), history ?? h, m, new InMemoryPeers(), network);
        return (facade, h, m);
    }
}

public sealed class ImmediateDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}

/// <summary>Сценарний діалоговий сервіс: відповіді задаються в тесті.</summary>
public sealed class ScriptedDialogs : IDialogService
{
    public string? NextOpenFile { get; set; }
    public string? NextFolder { get; set; }
    public IReadOnlyList<string>? NextFiles { get; set; }
    public bool ConfirmAnswer { get; set; } = true;
    public Func<CreateArchiveViewModel, bool>? OnCreate { get; set; }
    public List<string> Errors { get; } = new();
    public List<string> Infos { get; } = new();
    public IntegrityReportViewModel? LastReport { get; private set; }

    public string? OpenArchiveFile() => NextOpenFile;
    public string? OpenFile(string title, string filter) => NextOpenFile;
    public IReadOnlyList<string>? PickFiles(string title) => NextFiles;
    public string? PickFolder(string title) => NextFolder;
    public string? SaveArchiveFile(ArchiveFormat format, string suggestedPath) => suggestedPath;
    public string? Prompt(string title, string message, string defaultValue) => defaultValue;
    public bool ShowCreateArchive(CreateArchiveViewModel viewModel) => OnCreate?.Invoke(viewModel) ?? false;
    public bool ShowMetadata(MetadataViewModel viewModel) => true;
    public void ShowChecksum(ChecksumViewModel viewModel) { }
    public void ShowIntegrityReport(IntegrityReportViewModel viewModel) => LastReport = viewModel;
    public void ShowPeers(PeersViewModel viewModel) { }
    public void ShowHistory(HistoryViewModel viewModel) { }
    public void ShowInfo(string message) => Infos.Add(message);
    public void ShowError(string message) => Errors.Add(message);
    public bool Confirm(string message) => ConfirmAnswer;
}
