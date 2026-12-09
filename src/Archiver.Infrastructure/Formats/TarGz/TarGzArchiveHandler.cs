using System.Formats.Tar;
using System.IO.Compression;
using Archiver.Application.Abstractions;
using Archiver.Application.Compression;
using Archiver.Application.Formats;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.Security;
using Archiver.Infrastructure.Formats.Common;

namespace Archiver.Infrastructure.Formats.TarGz;

/// <summary>
/// Обробник TAR.GZ на основі System.Formats.Tar і GZipStream. Формат потоковий:
/// зміна вмісту означає повний перезапис архіву, тому додавання й видалення
/// копіюють записи у новий файл. Коментар архіву формат не підтримує —
/// фасад зберігає його в базі даних застосунку.
/// </summary>
public sealed class TarGzArchiveHandler : IArchiveHandler
{
    public ArchiveFormat Format => ArchiveFormat.TarGz;

    public ArchiveCapabilities Capabilities =>
        ArchiveCapabilities.ReadOnly | ArchiveCapabilities.Create | ArchiveCapabilities.Modify;

    public Task<IReadOnlyList<ArchiveEntryInfo>> ListAsync(string archivePath, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<ArchiveEntryInfo>>(() =>
        {
            var result = new List<ArchiveEntryInfo>();
            WrapFormatErrors(archivePath, () =>
            {
                using var reader = OpenReader(archivePath);
                while (reader.GetNextEntry() is { } entry)
                {
                    ct.ThrowIfCancellationRequested();
                    if (IsDirectory(entry) || IsRegularFile(entry))
                    {
                        result.Add(new ArchiveEntryInfo(ArchiveEntryInfo.NormalizePath(entry.Name), IsDirectory(entry),
                            entry.Length, null, entry.ModificationTime, null));
                    }
                }
            });
            return result;
        }, ct);

    public Task CreateAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => AtomicFile.WriteAsync(archivePath, temp =>
        {
            var tracker = new ProgressTracker(progress, items.Sum(i => i.Size));
            using (var writer = OpenWriter(temp, strategy))
            {
                foreach (var item in items) WriteFile(writer, item, tracker, ct);
            }
            tracker.Complete();
        }), ct);

    public Task AddAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var replaced = items.Select(i => i.EntryPath).ToHashSet(StringComparer.Ordinal);
        return RewriteAsync(archivePath, strategy, keep: name => !replaced.Contains(name),
            afterCopy: (writer, _) =>
            {
                var tracker = new ProgressTracker(progress, items.Sum(i => i.Size));
                foreach (var item in items) WriteFile(writer, item, tracker, ct);
                tracker.Complete();
            }, ct);
    }

    public Task RemoveAsync(string archivePath, IReadOnlyCollection<string> entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var targets = entryPaths.Select(ArchiveEntryInfo.NormalizePath).ToHashSet(StringComparer.Ordinal);
        return RewriteAsync(archivePath, new AdaptiveStrategy(),
            keep: name => !targets.Contains(name) && !targets.Any(t => name.StartsWith(t + "/", StringComparison.Ordinal)),
            afterCopy: (_, _) => progress?.Report(new OperationProgress(100, null)), ct);
    }

    public Task ExtractAsync(string archivePath, string destinationDirectory, IReadOnlyCollection<string>? entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            var selected = entryPaths?.ToHashSet(StringComparer.Ordinal);
            // Відсоток рахуємо за байтами стисненого файлу, бо загальний обсяг TAR наперед невідомий.
            var compressedLength = new FileInfo(archivePath).Length;
            using var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new TarReader(gzip);

            WrapFormatErrors(archivePath, () =>
            {
                while (reader.GetNextEntry() is { } entry)
                {
                    ct.ThrowIfCancellationRequested();
                    var name = ArchiveEntryInfo.NormalizePath(entry.Name);
                    if (selected is not null && !selected.Contains(name)) continue;

                    // Символьні та жорсткі посилання пропускаються: через них теж можна вийти за межі каталогу.
                    if (!IsDirectory(entry) && !IsRegularFile(entry)) continue;

                    var destination = PathGuard.ResolveSafeDestination(destinationDirectory, entry.Name);
                    if (IsDirectory(entry))
                    {
                        Directory.CreateDirectory(destination);
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        entry.DataStream?.CopyTo(output);
                    }
                    File.SetLastWriteTime(destination, entry.ModificationTime.LocalDateTime);
                    progress?.Report(new OperationProgress(Math.Min(99, file.Position * 100.0 / Math.Max(1, compressedLength)), name));
                }
            });
            progress?.Report(new OperationProgress(100, null));
        }, ct);

    public Task<IntegrityReport> TestAsync(string archivePath, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            var compressedLength = new FileInfo(archivePath).Length;
            var checkedEntries = 0;
            string? current = null;
            try
            {
                using var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                using var reader = new TarReader(gzip);
                while (reader.GetNextEntry() is { } entry)
                {
                    ct.ThrowIfCancellationRequested();
                    current = entry.Name;
                    // Повне читання даних запису перевіряє цілісність потоку GZip (CRC32 і довжина в кінці потоку).
                    entry.DataStream?.CopyTo(Stream.Null);
                    checkedEntries++;
                    progress?.Report(new OperationProgress(Math.Min(99, file.Position * 100.0 / Math.Max(1, compressedLength)), current));
                }
                // Дочитуємо хвіст, щоб GZipStream перевірив контрольну суму всього потоку.
                gzip.CopyTo(Stream.Null);
                progress?.Report(new OperationProgress(100, null));
                return new IntegrityReport(archivePath, checkedEntries, Array.Empty<CorruptedEntry>(), null);
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException)
            {
                if (checkedEntries == 0 && current is null)
                    return IntegrityReport.Fatal(archivePath, $"Заголовок архіву пошкоджено: {ex.Message}");

                // У потоковому форматі після першої помилки подальші записи прочитати неможливо.
                var corrupted = new List<CorruptedEntry>
                {
                    new(current ?? "(кінець архіву)", $"Пошкоджені дані: {ex.Message}"),
                    new("(подальші записи)", "Не перевірені: потік GZip перервано пошкодженням")
                };
                return new IntegrityReport(archivePath, checkedEntries, corrupted, null);
            }
        }, ct);

    public Task<string?> ReadCommentAsync(string archivePath, CancellationToken ct) => Task.FromResult<string?>(null);

    public Task WriteCommentAsync(string archivePath, string? comment, CancellationToken ct) =>
        throw new CapabilityNotSupportedException(Format, ArchiveCapabilities.Comment);

    // ---------- допоміжне ----------

    private static TarReader OpenReader(string archivePath)
    {
        var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var gzip = new GZipStream(file, CompressionMode.Decompress);
        return new TarReader(gzip, leaveOpen: false);
    }

    private static TarWriter OpenWriter(string path, ICompressionStrategy strategy)
    {
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var gzip = new GZipStream(file, strategy.StreamLevel);
        return new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: false);
    }

    private static void WriteFile(TarWriter writer, SourceItem item, ProgressTracker tracker, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        tracker.CurrentItem = item.EntryPath;
        using var data = new ProgressReadStream(
            new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
            tracker, ct);
        var entry = new PaxTarEntry(TarEntryType.RegularFile, item.EntryPath)
        {
            ModificationTime = File.GetLastWriteTimeUtc(item.FullPath),
            DataStream = data
        };
        writer.WriteEntry(entry);
    }

    /// <summary>Копіює в новий архів записи, для яких <paramref name="keep"/> повертає true, потім викликає afterCopy.</summary>
    private static Task RewriteAsync(string archivePath, ICompressionStrategy strategy, Func<string, bool> keep,
        Action<TarWriter, CancellationToken> afterCopy, CancellationToken ct) =>
        Task.Run(() => AtomicFile.WriteAsync(archivePath, temp =>
        {
            using (var writer = OpenWriter(temp, strategy))
            {
                WrapFormatErrors(archivePath, () =>
                {
                    using var reader = OpenReader(archivePath);
                    while (reader.GetNextEntry(copyData: false) is { } entry)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!keep(ArchiveEntryInfo.NormalizePath(entry.Name))) continue;

                        if (entry.DataStream is null)
                        {
                            writer.WriteEntry(entry);
                            continue;
                        }

                        // Обидва потоки (читання з GZip і запис у GZip) не підтримують позиціювання,
                        // тому дані запису проміжно буферизуються: малі — у пам'яті, великі — у тимчасовому файлі.
                        using var buffer = CreateBuffer(entry.Length);
                        entry.DataStream.CopyTo(buffer);
                        buffer.Position = 0;
                        entry.DataStream = buffer;
                        writer.WriteEntry(entry);
                    }
                });
                afterCopy(writer, ct);
            }
        }), ct);

    private const long InMemoryBufferLimit = 16 * 1024 * 1024;

    private static Stream CreateBuffer(long length) => length <= InMemoryBufferLimit
        ? new MemoryStream((int)Math.Max(0, length))
        : new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None,
            ProgressTracker.BufferSize, FileOptions.DeleteOnClose);

    private static void WrapFormatErrors(string archivePath, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException)
        {
            throw new ArchiveException($"Файл «{Path.GetFileName(archivePath)}» пошкоджено або це не TAR.GZ-архів.", ex);
        }
    }

    private static bool IsDirectory(TarEntry e) => e.EntryType == TarEntryType.Directory;

    private static bool IsRegularFile(TarEntry e) =>
        e.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile;
}

public sealed class TarGzHandlerCreator : ArchiveHandlerCreator
{
    public override ArchiveFormat Format => ArchiveFormat.TarGz;
    public override IReadOnlyList<string> Extensions { get; } = new[] { ".tar.gz", ".tgz" };
    protected override IReadOnlyList<byte[]> Signatures { get; } = new[] { new byte[] { 0x1F, 0x8B } };
    public override IArchiveHandler CreateHandler() => new TarGzArchiveHandler();
}
