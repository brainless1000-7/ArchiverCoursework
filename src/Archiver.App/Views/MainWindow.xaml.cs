using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Archiver.Presentation.ViewModels;

namespace Archiver.App.Views;

/// <summary>
/// Код вікна містить лише те, що неможливо виразити прив'язками: передачу виділення,
/// подвійне клацання і перетягування файлів. Уся логіка — у <see cref="MainViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow() => InitializeComponent();

    private MainViewModel ViewModel => (MainViewModel)DataContext;

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.UpdateSelection(EntriesGrid.SelectedItems.OfType<EntryItemViewModel>());

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (EntriesGrid.SelectedItem is EntryItemViewModel item) ViewModel.OpenItem(item);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            await ViewModel.HandleDropAsync(paths);
    }

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();
}
