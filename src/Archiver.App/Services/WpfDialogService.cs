using System.IO;
using System.Windows;
using System.Windows.Threading;
using Archiver.App.Views;
using Archiver.Domain.Archives;
using Archiver.Presentation.Services;
using Archiver.Presentation.ViewModels;
using Microsoft.Win32;

namespace Archiver.App.Services;

/// <summary>Реалізація діалогів засобами WPF.</summary>
public sealed class WpfDialogService : IDialogService
{
    private const string ArchiveFilter =
        "Архіви|*.zip;*.tar.gz;*.tgz;*.rar;*.ace;*.001|ZIP|*.zip|TAR.GZ|*.tar.gz;*.tgz|RAR|*.rar|ACE|*.ace|Усі файли|*.*";

    public Window? Owner { get; set; }

    public string? OpenArchiveFile() => OpenFile("Відкрити архів", ArchiveFilter);

    public string? OpenFile(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return Show(dialog) ? dialog.FileName : null;
    }

    public IReadOnlyList<string>? PickFiles(string title)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = "Усі файли|*.*", Multiselect = true };
        return Show(dialog) ? dialog.FileNames : null;
    }

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return Show(dialog) ? dialog.FolderName : null;
    }

    public string? SaveArchiveFile(ArchiveFormat format, string suggestedPath)
    {
        var ext = format.DefaultExtension();
        var dialog = new SaveFileDialog
        {
            Title = "Зберегти архів як",
            Filter = $"{format.DisplayName()}|*{ext}",
            FileName = Path.GetFileName(suggestedPath),
            AddExtension = false,
            OverwritePrompt = true
        };
        var directory = Path.GetDirectoryName(suggestedPath);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory)) dialog.InitialDirectory = directory;
        if (!Show(dialog)) return null;
        return dialog.FileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase) ? dialog.FileName : dialog.FileName + ext;
    }

    public string? Prompt(string title, string message, string defaultValue)
    {
        var window = new PromptWindow(title, message, defaultValue) { Owner = Owner };
        return window.ShowDialog() == true ? window.Value : null;
    }

    public bool ShowCreateArchive(CreateArchiveViewModel viewModel) =>
        new CreateArchiveWindow { DataContext = viewModel, Owner = Owner }.ShowDialog() == true;

    public bool ShowMetadata(MetadataViewModel viewModel) =>
        new MetadataWindow { DataContext = viewModel, Owner = Owner }.ShowDialog() == true;

    public void ShowChecksum(ChecksumViewModel viewModel) =>
        new ChecksumWindow { DataContext = viewModel, Owner = Owner }.ShowDialog();

    public void ShowIntegrityReport(IntegrityReportViewModel viewModel) =>
        new IntegrityReportWindow { DataContext = viewModel, Owner = Owner }.ShowDialog();

    public void ShowPeers(PeersViewModel viewModel)
    {
        new PeersWindow { DataContext = viewModel, Owner = Owner }.ShowDialog();
        viewModel.Dispose();
    }

    public void ShowHistory(HistoryViewModel viewModel) =>
        new HistoryWindow { DataContext = viewModel, Owner = Owner }.ShowDialog();

    public void ShowInfo(string message) => Message(message, MessageBoxButton.OK, MessageBoxImage.Information);

    public void ShowError(string message) => Message(message, MessageBoxButton.OK, MessageBoxImage.Warning);

    public bool Confirm(string message) =>
        Message(message, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private MessageBoxResult Message(string text, MessageBoxButton buttons, MessageBoxImage image) =>
        Owner is { IsVisible: true }
            ? MessageBox.Show(Owner, text, "Архіватор", buttons, image)
            : MessageBox.Show(text, "Архіватор", buttons, image);

    private bool Show(CommonDialog dialog) =>
        (Owner is { IsVisible: true } ? dialog.ShowDialog(Owner) : dialog.ShowDialog()) == true;
}

public sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;

    public WpfUiDispatcher(Dispatcher dispatcher) => _dispatcher = dispatcher;

    public void Post(Action action) => _dispatcher.BeginInvoke(action);
}
