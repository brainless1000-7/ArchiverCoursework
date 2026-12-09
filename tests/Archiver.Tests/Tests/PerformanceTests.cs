using System.Diagnostics;
using System.IO.Compression;
using Archiver.Application.Facade;
using Archiver.Domain.Archives;
using Archiver.Tests.Fakes;
using Archiver.Tests.Framework;

namespace Archiver.Tests.Tests;

/// <summary>
/// Перевірка NFR-01: відкриття архіву з 5000 елементів (зчитування списку + побудова
/// дерева) має займати не більше 1 секунди. Вимірюється медіана п'яти запусків після прогріву.
/// </summary>
public sealed class PerformanceTests
{
    private const int EntryCount = 5000;
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    [Test("NFR-01: відкриття ZIP із 5000 записів < 1 с")]
    public async Task OpenZip5000()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("many.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            for (var i = 0; i < EntryCount; i++)
            {
                using var w = new StreamWriter(zip.CreateEntry($"folder{i % 50}/sub{i % 7}/file{i}.txt").Open());
                w.Write($"content {i}");
            }
        }
        await Measure("ZIP", archive);
    }

    [Test("NFR-01: відкриття TAR.GZ із 5000 записів < 1 с")]
    public async Task OpenTarGz5000()
    {
        using var dir = new TempDir();
        var archive = dir.Combine("many.tar.gz");
        FormatTests.WriteRawTarGz(archive, Enumerable.Range(0, EntryCount)
            .Select(i => ($"folder{i % 50}/sub{i % 7}/file{i}.txt", $"content {i}")).ToArray());
        await Measure("TAR.GZ", archive);
    }

    [Test("продуктивність створення: 200 МБ даних, адаптивна стратегія (довідково)")]
    public async Task CreateThroughput()
    {
        using var dir = new TempDir();
        var random = new Random(3);
        var text = string.Concat(Enumerable.Range(0, 200_000).Select(_ => "рядок журналу " + random.Next() + "\n"));
        for (var i = 0; i < 20; i++)
        {
            var path = dir.Combine("src", $"log{i}.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text[..Math.Min(text.Length, 5_000_000)]);
            var bin = new byte[5 * 1024 * 1024];
            random.NextBytes(bin);
            await File.WriteAllBytesAsync(dir.Combine("src", $"media{i}.jpg"), bin);
        }
        var sourceBytes = Directory.GetFiles(dir.Combine("src")).Sum(f => new FileInfo(f).Length);

        var (facade, _, _) = TestFacade.Create();
        foreach (var strategy in new[] { "adaptive", "max" })
        {
            var sw = Stopwatch.StartNew();
            var result = await facade.CreateArchiveAsync(new CreateArchiveRequest(
                new[] { dir.Combine("src") }, dir.Combine($"out-{strategy}.zip"), ArchiveFormat.Zip, strategy), null);
            sw.Stop();
            Console.WriteLine($"    {strategy,-8}: {sourceBytes / 1048576.0:0} МБ → {result.ArchiveBytes / 1048576.0:0.0} МБ за {sw.Elapsed.TotalSeconds:0.00} с " +
                              $"({sourceBytes / 1048576.0 / sw.Elapsed.TotalSeconds:0} МБ/с)");
        }
    }

    private static async Task Measure(string label, string archive)
    {
        var (facade, _, _) = TestFacade.Create();
        await facade.OpenArchiveAsync(archive); // прогрів JIT і файлового кешу

        var samples = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            var contents = await facade.OpenArchiveAsync(archive);
            sw.Stop();
            Assert.Equal(EntryCount, contents.Entries.Count(e => !e.IsDirectory));
            samples.Add(sw.Elapsed.TotalMilliseconds);
        }
        samples.Sort();
        var median = samples[samples.Count / 2];
        Console.WriteLine($"    {label}: медіана {median:0.0} мс, мін {samples[0]:0.0} мс, макс {samples[^1]:0.0} мс " +
                          $"(розмір архіву {new FileInfo(archive).Length / 1024} КБ)");
        Assert.True(median < Limit.TotalMilliseconds, $"Відкриття тривало {median:0} мс — більше за 1 с");
    }
}
