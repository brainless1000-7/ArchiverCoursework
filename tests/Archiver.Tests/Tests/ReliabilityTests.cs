using Archiver.Application.Facade;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Tests.Fakes;
using Archiver.Tests.Framework;

namespace Archiver.Tests.Tests;

/// <summary>Надійність (NFR-02) і безпека (NFR-06).</summary>
public sealed class ReliabilityTests
{
    [Test("Zip Slip у ZIP: розпакування скасовується, жоден файл не записується")]
    public async Task ZipSlip_Zip_IsBlocked()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("evil.zip");
        FormatTests.WriteRawZip(archive, ("good.txt", "ok"), ("../evil.txt", "pwned"));
        var (facade, history, _) = TestFacade.Create();

        var output = dir.Combine("out");
        await Assert.ThrowsAsync<UnsafeArchiveException>(() => facade.ExtractAsync(archive, output, null, null));
        Assert.False(File.Exists(dir.Combine("evil.txt")), "Файл не мав вийти за межі каталогу");
        Assert.False(File.Exists(Path.Combine(output, "good.txt")), "Перевірка виконується до запису першого файлу");
        Assert.False(history.Records.Single().Success);
    }

    [Test("Zip Slip у TAR.GZ (шлях «..» та абсолютний шлях) блокується")]
    public async Task ZipSlip_TarGz_IsBlocked()
    {
        using var dir = new TempDir();
        var (facade, _, _) = TestFacade.Create();

        var a1 = dir.Combine("evil1.tar.gz");
        FormatTests.WriteRawTarGz(a1, ("a/../../evil.txt", "pwned"));
        await Assert.ThrowsAsync<UnsafeArchiveException>(() => facade.ExtractAsync(a1, dir.Combine("out"), null, null));

        var a2 = dir.Combine("evil2.tar.gz");
        FormatTests.WriteRawTarGz(a2, ("/tmp/archiver-evil.txt", "pwned"));
        await Assert.ThrowsAsync<UnsafeArchiveException>(() => facade.ExtractAsync(a2, dir.Combine("out"), null, null));
        Assert.False(File.Exists(dir.Combine("evil.txt")));
    }

    [Test("тест цілісності: справний ZIP, пошкоджені дані запису, зруйнований центральний каталог")]
    public async Task Integrity_Zip()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("t.zip");
        FormatTests.WriteRawZip(archive, ("a.txt", new string('A', 20000)), ("b.txt", new string('B', 20000)));
        var (facade, _, _) = TestFacade.Create();

        var healthy = await facade.TestArchiveAsync(archive, null);
        Assert.True(healthy.IsHealthy);
        Assert.Equal(2, healthy.CheckedEntries);

        // Пошкоджуємо байти всередині стиснених даних першого запису.
        var bytes = File.ReadAllBytes(archive);
        for (var i = 40; i < 60; i++) bytes[i] ^= 0x5A;
        var damaged = dir.Combine("damaged.zip");
        File.WriteAllBytes(damaged, bytes);
        var report = await facade.TestArchiveAsync(damaged, null);
        Assert.False(report.IsHealthy);
        Assert.Equal(null, report.FatalError);
        Assert.Equal("a.txt", report.CorruptedEntries.Single().Path);

        // Обрізаний файл без центрального каталогу — критичне пошкодження.
        var truncated = dir.Combine("truncated.zip");
        File.WriteAllBytes(truncated, bytes[..(bytes.Length / 2)]);
        var fatal = await facade.TestArchiveAsync(truncated, null);
        Assert.NotNull(fatal.FatalError);
    }

    [Test("тест цілісності TAR.GZ виявляє пошкоджений потік")]
    public async Task Integrity_TarGz()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("t.tar.gz");
        var random = new Random(1);
        FormatTests.WriteRawTarGz(archive,
            ("a.txt", string.Concat(Enumerable.Range(0, 3000).Select(_ => random.Next().ToString()))),
            ("b.txt", string.Concat(Enumerable.Range(0, 3000).Select(_ => random.Next().ToString()))));
        var (facade, _, _) = TestFacade.Create();
        Assert.True((await facade.TestArchiveAsync(archive, null)).IsHealthy);

        var bytes = File.ReadAllBytes(archive);
        for (var i = bytes.Length / 2; i < bytes.Length / 2 + 16; i++) bytes[i] ^= 0xA5;
        var damaged = dir.Combine("damaged.tar.gz");
        File.WriteAllBytes(damaged, bytes);
        var report = await facade.TestArchiveAsync(damaged, null);
        Assert.False(report.IsHealthy, "Пошкодження в середині потоку GZip має бути виявлено");
    }

    [Test("скасована зміна архіву не змінює оригінал і не лишає тимчасових файлів")]
    public async Task CancelledModification_KeepsOriginal()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("keep.zip");
        FormatTests.WriteRawZip(archive, ("a.txt", "a"), ("b.txt", "b"));
        var before = File.ReadAllBytes(archive);
        var extra = dir.File("big.txt", new string('z', 5_000_000));
        var (facade, history, _) = TestFacade.Create();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            facade.AddFilesAsync(archive, new[] { extra }, "max", null, cts.Token));

        Assert.Sequence(before, File.ReadAllBytes(archive));
        Assert.Equal(0, Directory.GetFiles(dir.Path, "*.tmp").Length + Directory.GetFiles(dir.Path, ".*").Length);
        Assert.Equal("Скасовано користувачем", history.Records.Single().Details);
    }

    [Test("помилка посеред зміни (файл зник) не пошкоджує архів")]
    public async Task FailedModification_KeepsOriginal()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("keep.tar.gz");
        FormatTests.WriteRawTarGz(archive, ("a.txt", "a"));
        var before = File.ReadAllBytes(archive);
        var (facade, _, _) = TestFacade.Create();

        // 1) Фасад відхиляє неіснуючий файл ще до зміни архіву.
        await Assert.ThrowsAsync<ArchiveException>(() =>
            facade.AddFilesAsync(archive, new[] { dir.Combine("does-not-exist.txt") }, "fast", null));

        // 2) Збій посеред перезапису: перший файл записано, другий зник — оригінал цілий.
        var handler = new Archiver.Infrastructure.Formats.TarGz.TarGzArchiveHandler();
        var items = new[]
        {
            new SourceItem(dir.File("ok.txt", "ok"), "ok.txt", 2),
            new SourceItem(dir.Combine("vanished.txt"), "vanished.txt", 10)
        };
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            handler.AddAsync(archive, items, new Archiver.Application.Compression.FastStrategy(), null, default));

        Assert.Sequence(before, File.ReadAllBytes(archive));
        Assert.Equal(0, Directory.GetFiles(dir.Path, ".*").Length, "Тимчасовий файл має бути видалений");
    }

    [Test("пошкоджений файл не валить застосунок: зрозуміла помилка замість винятку середовища")]
    public async Task GarbageFile_GivesReadableError()
    {
        using var dir = new TempDir();
        var fake = dir.File("fake.zip", "PK\u0003\u0004 це не справжній архів");
        var (facade, _, _) = TestFacade.Create();
        var ex = await Assert.ThrowsAsync<ArchiveException>(() => facade.OpenArchiveAsync(fake));
        Assert.True(ex.Message.Contains("fake.zip"));

        var unknown = dir.File("notes.txt", "просто текст");
        await Assert.ThrowsAsync<UnknownArchiveFormatException>(() => facade.OpenArchiveAsync(unknown));
    }

    [Test("збій сховища журналу не перериває основну операцію")]
    public async Task HistoryFailure_DoesNotBreakOperation()
    {
        using var dir = new TempDir();
        var src = dir.File("a.txt", "a");
        var (facade, _, _) = TestFacade.Create(history: new FailingHistory());
        var result = await facade.CreateArchiveAsync(
            new CreateArchiveRequest(new[] { src }, dir.Combine("a.zip"), ArchiveFormat.Zip, "fast"), null);
        Assert.True(File.Exists(result.ArchivePath));
        Assert.Equal(0, facade.GetHistory().Count);
    }
}
