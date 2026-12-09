using System.Windows;

namespace Archiver.App.Views;

// Кодові файли діалогових вікон: лише закриття з результатом. Дані — у моделях представлення.

public partial class CreateArchiveWindow : Window
{
    public CreateArchiveWindow() => InitializeComponent();
    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}

public partial class MetadataWindow : Window
{
    public MetadataWindow() => InitializeComponent();
    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}

public partial class ChecksumWindow : Window
{
    public ChecksumWindow() => InitializeComponent();
}

public partial class IntegrityReportWindow : Window
{
    public IntegrityReportWindow() => InitializeComponent();
}

public partial class PeersWindow : Window
{
    public PeersWindow() => InitializeComponent();
}

public partial class HistoryWindow : Window
{
    public HistoryWindow() => InitializeComponent();
}

public partial class PromptWindow : Window
{
    public PromptWindow(string title, string message, string defaultValue)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        ValueBox.Text = defaultValue;
        Loaded += (_, _) =>
        {
            ValueBox.Focus();
            ValueBox.SelectAll();
        };
    }

    public string Value => ValueBox.Text;

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
}
