using System.Formats.Tar;
using System.IO.Compression;
using Archiver.Application.Compression;
using Archiver.Application.Facade;
using Archiver.Application.Settings;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.FileTree;
using Archiver.Infrastructure;
using Archiver.Infrastructure.Formats.TarGz;
using Archiver.Infrastructure.Formats.Zip;
using Archiver.Tests.Fakes;
using Archiver.Tests.Framework;

namespace Archiver.Tests.Tests;

/// <summary>Повний цикл роботи з форматами ZIP і TAR.GZ через фасад.</summary>
public sealed class FormatTests
{
    private static (string Src, string Photo) PrepareSources(TempDir dir)
    {
        dir.File("src/docs/a.txt", string.Concat(Enumerable.Repeat("Текст для стиснення. ", 500)));
        dir.File("src/docs/sub/b.txt", "другий файл");
        var photo = dir.File("src/photo.jpg", new string('x', 4096));
        return (dir.Combine("src"), photo);
    }

    [Test("ZIP: створення, перегляд, додавання, видалення, розпакування, коментар")]
    public Task Zip_FullCycle() => FullCycle(ArchiveFormat.Zip, "test.zip", expectComment: true);

    [Test("TAR.GZ: створення, перегляд, додавання, видалення, розпакування; коментар у БД")]
    public Task TarGz_FullCycle() => FullCycle(ArchiveFormat.TarGz, "test.tar.gz", expectComment: false);

    private static async Task FullCycle(ArchiveFormat format, string name, bool expectComment)
    {
        using var dir = new TempDir();
        var (src, _) = PrepareSources(dir);
        var (facade, history, metadataRepo) = TestFacade.Create();
        var archive = dir.Combine(name);

        var created = await facade.CreateArchiveAsync(
            new CreateArchiveRequest(new[] { src }, archive, format, "adaptive"), null);
        Assert.Equal(3, created.FileCount);

        var contents = await facade.OpenArchiveAsync(archive);
        Assert.Equal(format, contents.Format);
        Assert.NotNull(contents.Root.Find("src/docs/sub/b.txt"));

        var extra = dir.File("extra/new.txt", "новий");
        await facade.AddFilesAsync(archive, new[] { extra }, "fast", null);
        contents = await facade.OpenArchiveAsync(archive);
        Assert.NotNull(contents.Root.Find("new.txt"), "Доданий файл має з'явитися в корені архіву");

        await facade.RemoveEntriesAsync(archive, new[] { contents.Root.Find("src/docs")! }, null);
        contents = await facade.OpenArchiveAsync(archive);
        Assert.True(contents.Root.Find("src/docs") is null, "Папку docs з вмістом мало бути видалено");
        Assert.NotNull(contents.Root.Find("src/photo.jpg"));

        var output = dir.Combine("out");
        await facade.ExtractAsync(archive, output, null, null);
        Assert.Equal(new string('x', 4096), File.ReadAllText(Path.Combine(output, "src", "photo.jpg")));
        Assert.Equal("новий", File.ReadAllText(Path.Combine(output, "new.txt")));

        var meta = await facade.GetMetadataAsync(archive);
        meta.Comment = "Резервна копія — грудень";
        meta.Author = "Бичик Б.";
        meta.Tags = new List<string> { "звіт", "2026" };
        await facade.SaveMetadataAsync(meta);

        var reread = await facade.GetMetadataAsync(archive);
        Assert.Equal("Резервна копія — грудень", reread.Comment);
        Assert.Equal("Бичик Б.", reread.Author);
        Assert.Equal(expectComment, reread.CommentStoredInArchive);
        Assert.NotNull(metadataRepo.Find(archive), "Автор і теги зберігаються в базі для будь-якого формату");

        Assert.True(history.Records.Count >= 5, "Кожна операція зміни має потрапити в журнал");
        Assert.True(history.Records.All(r => r.Success));
    }

    [Test("ZIP з адаптивною стратегією: JPEG зберігається без стиснення, текст стискається")]
    public async Task Zip_AdaptiveStrategyEffect()
    {
        using var dir = new TempDir();
        var (src, _) = PrepareSources(dir);
        var (facade, _, _) = TestFacade.Create();
        var archive = dir.Combine("a.zip");
        await facade.CreateArchiveAsync(new CreateArchiveRequest(new[] { src }, archive, ArchiveFormat.Zip, "adaptive"), null);

        using var zip = ZipFile.OpenRead(archive);
        var photo = zip.GetEntry("src/photo.jpg")!;
        var text = zip.GetEntry("src/docs/a.txt")!;
        Assert.Equal(photo.Length, photo.CompressedLength, "JPEG не мав стискатися");
        Assert.True(text.CompressedLength < text.Length / 5, "Повторюваний текст мав стиснутися щонайменше вп'ятеро");
    }

    [Test("формат визначається за сигнатурою, навіть якщо розширення змінено")]
    public async Task Factory_DetectsBySignature()
    {
        using var dir = new TempDir();
        var (src, _) = PrepareSources(dir);
        var (facade, _, _) = TestFacade.Create();
        var zip = dir.Combine("x.zip");
        var tgz = dir.Combine("x.tar.gz");
        await facade.CreateArchiveAsync(new CreateArchiveRequest(new[] { src }, zip, ArchiveFormat.Zip, "fast"), null);
        await facade.CreateArchiveAsync(new CreateArchiveRequest(new[] { src }, tgz, ArchiveFormat.TarGz, "fast"), null);
        File.Move(zip, dir.Combine("renamed.bin"));
        File.Move(tgz, dir.Combine("renamed.dat"));

        var provider = CoreComposition.CreateHandlerProvider(new AppSettings());
        Assert.Equal(ArchiveFormat.Zip, provider.DetectFormat(dir.Combine("renamed.bin")));
        Assert.Equal(ArchiveFormat.TarGz, provider.DetectFormat(dir.Combine("renamed.dat")));
        Assert.Equal(ArchiveFormat.Rar, provider.DetectFormat(dir.Combine("missing.rar")));
        Assert.True(provider.GetHandler(ArchiveFormat.Zip) is ZipArchiveHandler);
        Assert.True(provider.GetHandler(ArchiveFormat.TarGz) is TarGzArchiveHandler);
    }

    [Test("ACE — лише читання: спроба створити архів відхиляється до будь-яких дій")]
    public async Task Ace_CreateIsRejected()
    {
        using var dir = new TempDir();
        var (src, _) = PrepareSources(dir);
        var (facade, history, _) = TestFacade.Create();
        var ex = await Assert.ThrowsAsync<CapabilityNotSupportedException>(() =>
            facade.CreateArchiveAsync(new CreateArchiveRequest(new[] { src }, dir.Combine("x.ace"), ArchiveFormat.Ace, "fast"), null));
        Assert.Equal(ArchiveCapabilities.Create, ex.Capability);
        Assert.False(File.Exists(dir.Combine("x.ace")));
        Assert.False(history.Records.Single().Success, "Невдала спроба теж фіксується в журналі");
    }

    [Test("архів, розбитий під час створення, дає томи і маніфест; томи збираються назад")]
    public async Task Create_WithVolumes_AndMerge()
    {
        using var dir = new TempDir();
        var data = new byte[3 * 1024 * 1024 + 123];
        new Random(42).NextBytes(data); // випадкові дані не стискаються, тож архів буде > 3 МБ
        File.WriteAllBytes(dir.Combine("big.bin"), data);
        var (facade, _, _) = TestFacade.Create();
        var archive = dir.Combine("big.zip");

        var result = await facade.CreateArchiveAsync(new CreateArchiveRequest(
            new[] { dir.Combine("big.bin") }, archive, ArchiveFormat.Zip, "store", VolumeSizeBytes: 1024 * 1024), null);

        Assert.Equal(5, result.OutputFiles.Count, "Очікувалось 4 томи + маніфест");
        Assert.False(File.Exists(archive), "Цілий архів після розбиття не зберігається");
        Assert.True(File.Exists(archive + ".001") && File.Exists(archive + ".004") && File.Exists(archive + ".sha256"));

        var merged = await facade.MergeVolumesAsync(archive + ".001", null);
        var contents = await facade.OpenArchiveAsync(merged);
        Assert.Equal((long)data.Length, ((FileNode)contents.Root.Find("big.bin")!).Size);

        // Підміна байта в томі 2 має бути виявлена за маніфестом.
        File.Delete(merged);
        var part2 = File.ReadAllBytes(archive + ".002");
        part2[100] ^= 0xFF;
        File.WriteAllBytes(archive + ".002", part2);
        var ex = await Assert.ThrowsAsync<ArchiveException>(() => facade.MergeVolumesAsync(archive + ".001", null));
        Assert.True(ex.Message.Contains(".002"));
        Assert.False(File.Exists(merged), "Після невдалого збирання не має лишатися частково зібраного файлу");
    }

    // Допоміжне для інших тестів: архів з довільними іменами записів (у тому числі шкідливими).
    internal static void WriteRawZip(string path, params (string Name, string Content)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(content);
        }
    }

    internal static void WriteRawTarGz(string path, params (string Name, string Content)[] entries)
    {
        using var file = File.Create(path);
        using var gz = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gz, TarEntryFormat.Pax);
        foreach (var (name, content) in entries)
        {
            var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
            {
                DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content))
            };
            tar.WriteEntry(entry);
        }
    }
}
