using Archiver.Application.Compression;
using Archiver.Application.Facade;
using Archiver.Application.Settings;
using Archiver.Domain.Archives;
using Archiver.Infrastructure;
using Archiver.Infrastructure.Formats.Ace;
using Archiver.Infrastructure.Formats.Rar;
using Archiver.Infrastructure.Processes;
using Archiver.Tests.Fakes;
using Archiver.Tests.Framework;

namespace Archiver.Tests.Tests;

/// <summary>Адаптери зовнішніх утиліт RAR і UnACE.</summary>
public sealed class AdapterTests
{
    private const string RarListing = """
        RAR 7.00   Copyright (c) 1993-2024 Alexander Roshal   26 Feb 2024

        Archive: t.rar
        Details: RAR 5

                Name: a.txt
                Type: File
                Size: 6
         Packed size: 6
               Ratio: 100%
               mtime: 2026-12-05 12:08:53,201336470
          Attributes: -rw-r--r--
               CRC32: 363A3020

                Name: sub/b.txt
                Type: File
                Size: 1 048 576
         Packed size: 4 096
               CRC32: DD3861A8

                Name: sub
                Type: Directory
               mtime: 2026-12-05 12:08:53,201336470
        """;

    [Test("розбір лістингу «rar vt»: імена, типи, розміри, CRC32, дата")]
    public void RarListingParser_Parses()
    {
        var entries = RarListingParser.Parse(RarListing);
        Assert.Equal(3, entries.Count);
        Assert.Equal(new ArchiveEntryInfo("a.txt", false, 6, 6, entries[0].Modified, 0x363A3020), entries[0]);
        Assert.Equal(1048576L, entries[1].Size);
        Assert.Equal(4096L, entries[1].CompressedSize);
        Assert.True(entries[2].IsDirectory);
        Assert.Equal(2026, entries[0].Modified!.Value.Year);
    }

    [Test("адаптер перетворює стратегію стиснення на ключі RAR і групує файли за коренем вибору")]
    public async Task RarAdapter_BuildsCommandLine()
    {
        var runner = new FakeProcessRunner
        {
            // Як і справжній rar, «створюємо» архів: це ім'я файлу одразу після "--".
            Respond = args =>
            {
                File.WriteAllText(args[args.ToList().IndexOf("--") + 1], "Rar!");
                return new ProcessResult(0, "", "");
            }
        };
        var adapter = new RarArchiveAdapter(new RarCommandLine(runner, "rar"));
        using var dir = new TempDir();
        var items = new[]
        {
            new SourceItem(dir.Combine("proj", "a.txt"), "proj/a.txt", 1),
            new SourceItem(dir.Combine("proj", "src", "b.cs"), "proj/src/b.cs", 1)
        };

        await adapter.CreateAsync(dir.Combine("out.rar"), items, new MaximumStrategy(), null, default);

        var args = runner.Calls.Single();
        Assert.Equal("a", args[0]);
        Assert.True(args.Contains("-m5"), "Максимальна стратегія → -m5");
        Assert.True(args.Contains("--"), "Імена файлів відокремлено від ключів");
        Assert.True(args.Contains(Path.Combine("proj", "src", "b.cs")), "Шлях усередині архіву збережено");
    }

    [Test("код завершення 3 і рядки «checksum error» стають записами звіту про пошкодження")]
    public async Task RarAdapter_ParsesTestFailure()
    {
        var runner = new FakeProcessRunner
        {
            Respond = args => args[0] switch
            {
                "vt" => new ProcessResult(0, RarListing, ""),
                "t" => new ProcessResult(RarCommandLine.CrcError, "sub/b.txt            - checksum error\n", ""),
                _ => new ProcessResult(0, "", "")
            }
        };
        var adapter = new RarArchiveAdapter(new RarCommandLine(runner, "rar"));
        var report = await adapter.TestAsync("x.rar", null, default);
        Assert.False(report.IsHealthy);
        Assert.Equal("sub/b.txt", report.CorruptedEntries.Single().Path);
        Assert.Equal(2, report.CheckedEntries);
    }

    [Test("RAR через справжню утиліту rar: створення, вміст, коментар, видалення, тест (якщо rar встановлено)")]
    public async Task Rar_RealTool()
    {
        var provider = CoreComposition.CreateHandlerProvider(new AppSettings());
        if (!provider.GetHandler(ArchiveFormat.Rar).Capabilities.HasFlag(ArchiveCapabilities.Create))
        {
            Console.WriteLine("    (утиліту rar не знайдено — перевірку пропущено)");
            return;
        }

        using var dir = new TempDir();
        dir.File("src/a.txt", "перший");
        dir.File("src/sub/b.txt", string.Concat(Enumerable.Repeat("дані ", 2000)));
        var (facade, _, _) = TestFacade.Create();
        var archive = dir.Combine("t.rar");

        await facade.CreateArchiveAsync(new CreateArchiveRequest(new[] { dir.Combine("src") }, archive, ArchiveFormat.Rar, "max"), null);
        var contents = await facade.OpenArchiveAsync(archive);
        Assert.NotNull(contents.Root.Find("src/sub/b.txt"));

        var meta = await facade.GetMetadataAsync(archive);
        meta.Comment = "Коментар українською";
        await facade.SaveMetadataAsync(meta);
        Assert.Equal("Коментар українською", (await facade.GetMetadataAsync(archive)).Comment);

        await facade.RemoveEntriesAsync(archive, new[] { contents.Root.Find("src/a.txt")! }, null);
        contents = await facade.OpenArchiveAsync(archive);
        Assert.True(contents.Root.Find("src/a.txt") is null);

        Assert.True((await facade.TestArchiveAsync(archive, null)).IsHealthy);

        var output = dir.Combine("out");
        await facade.ExtractAsync(archive, output, null, null);
        Assert.True(File.Exists(Path.Combine(output, "src", "sub", "b.txt")));
    }

    [Test("розбір лістингу UnACE за форматом рядка утиліти")]
    public void AceListing_Parses()
    {
        const string output = """
            UNACE v1.2    public version

            Processing archive: old.ace
            Date    |Time |Packed     |Size     |Ratio|File
            05.03.99|14:20|       1234|     5678|  21%| docs\readme.txt
            06.03.99|09:05|        100|      100| 100%| image.bmp
                             1334|     5778|  23%| 2 files
            """;
        var entries = AceArchiveAdapter.ParseListing(output);
        Assert.Equal(2, entries.Count);
        Assert.Equal("docs/readme.txt", entries[0].Path);
        Assert.Equal(5678L, entries[0].Size);
        Assert.Equal(1234L, entries[0].CompressedSize);
        Assert.Equal(1999, entries[0].Modified!.Value.Year);
    }

    [Test("адаптер ACE: можливості лише для читання, помилки CRC потрапляють у звіт")]
    public async Task AceAdapter_ReadOnlyAndTest()
    {
        var runner = new FakeProcessRunner
        {
            Respond = _ => new ProcessResult(1,
                "Testing    docs\\readme.txt     CRC OK\nTesting    image.bmp          CRC-check error\nOne or more CRC-errors were found.", "")
        };
        var adapter = new AceArchiveAdapter(new UnAceCommandLine(runner, "unace"));
        Assert.Equal(ArchiveCapabilities.ReadOnly, adapter.Capabilities);

        var report = await adapter.TestAsync("old.ace", null, default);
        Assert.Equal("image.bmp", report.CorruptedEntries.Single().Path);
        Assert.Equal(2, report.CheckedEntries);
        Assert.Sequence(new[] { "t", "-y" }, runner.Calls.Single().Take(2));
    }
}
