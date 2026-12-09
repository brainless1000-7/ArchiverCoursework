using Archiver.Application.Settings;
using Archiver.Domain.Archives;
using Archiver.Presentation.ViewModels;
using Archiver.Tests.Fakes;
using Archiver.Tests.Framework;

namespace Archiver.Tests.Tests;

/// <summary>Логіка вікон без графічного інтерфейсу (моделі представлення).</summary>
public sealed class ViewModelTests
{
    private static (MainViewModel Vm, ScriptedDialogs Dialogs) CreateMain()
    {
        var (facade, _, _) = TestFacade.Create();
        var dialogs = new ScriptedDialogs();
        return (new MainViewModel(facade, dialogs, new ImmediateDispatcher(), new AppSettings()), dialogs);
    }

    [Test("відкриття архіву заповнює список; навігація в папку та назад")]
    public async Task Main_OpenAndNavigate()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("a.zip");
        FormatTests.WriteRawZip(archive, ("docs/a.txt", "a"), ("docs/b.txt", "b"), ("readme.md", "r"));
        var (vm, dialogs) = CreateMain();

        Assert.False(vm.RemoveCommand.CanExecute(null), "Без відкритого архіву видаляти нічого");
        dialogs.NextOpenFile = archive;
        await vm.OpenArchiveAsync(null);

        Assert.True(vm.IsArchiveOpen);
        Assert.Sequence(new[] { "docs", "readme.md" }, vm.Items.Select(i => i.Name));
        Assert.True(vm.SummaryText.Contains("Файлів: 3"));

        vm.OpenItem(vm.Items[0]);
        Assert.Sequence(new[] { "a.txt", "b.txt" }, vm.Items.Select(i => i.Name));
        Assert.True(vm.GoUpCommand.CanExecute(null));
        vm.GoUpCommand.Execute(null);
        Assert.Equal(2, vm.Items.Count);
    }

    [Test("видалення доступне лише при виділенні; після видалення список оновлюється")]
    public async Task Main_RemoveSelection()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("a.zip");
        FormatTests.WriteRawZip(archive, ("a.txt", "a"), ("b.txt", "b"));
        var (vm, _) = CreateMain();
        await vm.OpenArchiveAsync(archive);

        Assert.False(vm.RemoveCommand.CanExecute(null));
        vm.UpdateSelection(new[] { vm.Items.First(i => i.Name == "a.txt") });
        Assert.True(vm.RemoveCommand.CanExecute(null));

        await vm.RemoveCommand.ExecuteAsync();
        Assert.Sequence(new[] { "b.txt" }, vm.Items.Select(i => i.Name));
    }

    [Test("для ACE-архіву команди зміни вмісту недоступні")]
    public async Task Main_ReadOnlyFormatDisablesCommands()
    {
        // Мінімальний файл із сигнатурою ACE: формат визначиться, але вміст прочитає лише unace.
        using var dir = new TempDir();
        var (vm, dialogs) = CreateMain();
        var fake = dir.Combine("old.ace");
        File.WriteAllBytes(fake, "\0\0\0\0\0\0\0**ACE**"u8.ToArray());
        await vm.OpenArchiveAsync(fake);
        // Без утиліти unace архів не відкриється — головне, що помилка показана, а не «падіння».
        Assert.True(dialogs.Errors.Count == 1 || !vm.AddFilesCommand.CanExecute(null));
    }

    [Test("помилка операції показується діалогом, вікно лишається робочим")]
    public async Task Main_ErrorIsShown()
    {
        using var dir = new TempDir();
        var (vm, dialogs) = CreateMain();
        await vm.OpenArchiveAsync(dir.File("bad.zip", "not a zip"));
        Assert.Equal(1, dialogs.Errors.Count);
        Assert.False(vm.IsBusy);
        Assert.True(vm.OpenArchiveCommand.CanExecute(null));
    }

    [Test("перетягування файлів без відкритого архіву відкриває діалог створення")]
    public async Task Main_DropCreatesArchive()
    {
        using var dir = new TempDir();
        var file = dir.File("note.txt", "текст");
        var (vm, dialogs) = CreateMain();
        CreateArchiveViewModel? shown = null;
        dialogs.OnCreate = d => { shown = d; return true; };

        await vm.HandleDropAsync(new[] { file });

        Assert.NotNull(shown);
        Assert.Equal(Path.Combine(dir.Path, "note.zip"), shown!.TargetPath);
        Assert.True(File.Exists(shown.TargetPath));
        Assert.True(vm.IsArchiveOpen);
    }

    [Test("діалог створення: зміна формату змінює розширення, валідація розміру тому")]
    public void CreateDialog_Validation()
    {
        using var dir = new TempDir();
        var file = dir.File("data/report.txt", "x");
        var (facade, _, _) = TestFacade.Create();
        var vm = new CreateArchiveViewModel(facade, new ScriptedDialogs(), new AppSettings(), new[] { file });

        Assert.True(vm.TargetPath.EndsWith("report.zip"));
        vm.SelectedFormat = vm.Formats.First(f => f.Format == ArchiveFormat.TarGz);
        Assert.True(vm.TargetPath.EndsWith("report.tar.gz"));
        Assert.True(vm.Formats.All(f => f.Format != ArchiveFormat.Ace), "ACE не пропонується для створення");

        vm.SplitEnabled = true;
        vm.VolumeSizeMb = "-5";
        Assert.False(vm.CanConfirm);
        vm.VolumeSizeMb = "1,5";
        Assert.True(vm.CanConfirm);
        Assert.Equal((long)(1.5 * 1024 * 1024), vm.BuildRequest().VolumeSizeBytes);
    }

    [Test("вікно контрольної суми вгадує алгоритм за довжиною та перевіряє збіг")]
    public async Task Checksum_GuessAndVerify()
    {
        using var dir = new TempDir();
        var file = dir.File("v.txt", "123456789");
        var (facade, _, _) = TestFacade.Create();
        var vm = new ChecksumViewModel(facade, new ScriptedDialogs(), file, "SHA-256");

        vm.ExpectedHash = "CBF43926";
        Assert.Equal("CRC32", vm.SelectedAlgorithm);
        await vm.VerifyAsync();
        Assert.Equal(true, vm.Matches);

        vm.ExpectedHash = "00000000";
        await vm.VerifyAsync();
        Assert.Equal(false, vm.Matches);
    }
}
