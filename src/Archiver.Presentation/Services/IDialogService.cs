using Archiver.Domain.Archives;
using Archiver.Presentation.ViewModels;

namespace Archiver.Presentation.Services;

/// <summary>
/// Діалоги, які потрібні моделям представлення. Реалізація для WPF знаходиться
/// у проєкті Archiver.App, у тестах — проста заглушка.
/// </summary>
public interface IDialogService
{
    string? OpenArchiveFile();
    string? OpenFile(string title, string filter);
    IReadOnlyList<string>? PickFiles(string title);
    string? PickFolder(string title);
    string? SaveArchiveFile(ArchiveFormat format, string suggestedPath);

    /// <summary>Простий запит рядка (наприклад, розміру тому).</summary>
    string? Prompt(string title, string message, string defaultValue);

    bool ShowCreateArchive(CreateArchiveViewModel viewModel);
    bool ShowMetadata(MetadataViewModel viewModel);
    void ShowChecksum(ChecksumViewModel viewModel);
    void ShowIntegrityReport(IntegrityReportViewModel viewModel);
    void ShowPeers(PeersViewModel viewModel);
    void ShowHistory(HistoryViewModel viewModel);

    void ShowInfo(string message);
    void ShowError(string message);
    bool Confirm(string message);
}

/// <summary>Виконання дії в потоці інтерфейсу (події P2P приходять з фонових потоків).</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}
