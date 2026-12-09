using System.IO;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Threading;
using Archiver.App.Services;
using Archiver.App.Views;
using Archiver.Infrastructure;
using Archiver.Infrastructure.Network;
using Archiver.Infrastructure.Settings;
using Archiver.Presentation.ViewModels;
using Archiver.Storage.LiteDb;
using AppSettings = Archiver.Application.Settings.AppSettings;

namespace Archiver.App;

/// <summary>
/// Точка складання застосунку (composition root): тут створюються всі об'єкти
/// і зв'язуються між собою. Решта коду отримує залежності через конструктори.
/// </summary>
public partial class App : System.Windows.Application
{
    private ArchiverDatabase? _database;
    private PeerNode? _peerNode;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandledException;

        var settings = AppSettingsLoader.Load(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
        if (string.IsNullOrWhiteSpace(settings.NodeName)) settings.NodeName = Environment.MachineName;
        var dialogs = new WpfDialogService();

        try
        {
            _database = new ArchiverDatabase(AppSettings.Expand(settings.DatabasePath));
        }
        catch (IOException)
        {
            dialogs.ShowError("Файл бази даних уже використовується. Можливо, «Архіватор» уже запущено.");
            Shutdown();
            return;
        }

        _peerNode = CoreComposition.CreatePeerNode(settings);
        var facade = CoreComposition.CreateFacade(settings,
            new LiteDbHistoryRepository(_database),
            new LiteDbMetadataRepository(_database),
            new LiteDbPeerRepository(_database),
            _peerNode);

        var viewModel = new MainViewModel(facade, dialogs, new WpfUiDispatcher(Dispatcher), settings);
        var window = new MainWindow { DataContext = viewModel };
        dialogs.Owner = window;
        MainWindow = window;
        window.Show();

        if (settings.StartNetworkOnLaunch)
        {
            try
            {
                await _peerNode.StartAsync();
            }
            catch (SocketException ex)
            {
                dialogs.ShowError($"P2P-вузол не запущено: порт {settings.PeerPort} недоступний ({ex.Message}). " +
                                  "Обмін архівами вимкнено, решта функцій працює.");
            }
        }

        // Відкриття архіву, переданого в командному рядку («Відкрити за допомогою…»).
        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
            await viewModel.OpenArchiveAsync(e.Args[0]);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_peerNode is not null) Task.Run(() => _peerNode.StopAsync()).Wait(TimeSpan.FromSeconds(2));
        _database?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Остання лінія захисту: необроблена помилка показується, а застосунок продовжує роботу (NFR-02).</summary>
    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(MainWindow!, $"Сталася помилка: {e.Exception.Message}", "Архіватор",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
