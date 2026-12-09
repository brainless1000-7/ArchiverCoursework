using System.IO.Compression;
using System.Text;
using Archiver.Application.Abstractions;
using Archiver.Application.Compression;
using Archiver.Application.Formats;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.Security;
using Archiver.Infrastructure.Formats.Common;
using Archiver.Infrastructure.Hashing;

namespace Archiver.Infrastructure.Formats.Zip;

/// <summary>Обробник ZIP на основі System.IO.Compression. Підтримує всі операції, зокрема коментар архіву.</summary>
public sealed class ZipArchiveHandler : IArchiveHandler
{
    public ArchiveFormat Format => ArchiveFormat.Zip;
    public ArchiveCapabilities Capabilities => ArchiveCapabilities.Full;

    public Task<IReadOnlyList<ArchiveEntryInfo>> ListAsync(string archivePath, CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<ArchiveEntryInfo>>(() =>
        {
            using var zip = OpenRead(archivePath);
            var result = new List<ArchiveEntryInfo>(zip.Entries.Count);
            foreach (var e in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var isDir = IsDirectory(e);
                result.Add(new ArchiveEntryInfo(ArchiveEntryInfo.NormalizePath(e.FullName), isDir,
                    e.Length, e.CompressedLength, e.LastWriteTime, isDir ? null : e.Crc32));
            }
            return result;
        }, ct);

    public Task CreateAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() => AtomicFile.WriteAsync(archivePath, temp =>
        {
            var tracker = new ProgressTracker(progress, items.Sum(i => i.Size));
            using (var zip = new ZipArchive(new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite),
                       ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: Encoding.UTF8))
            {
                foreach (var item in items) WriteEntry(zip, item, strategy, tracker, ct);
            }
            tracker.Complete();
        }), ct);

    public Task AddAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        ModifyAsync(archivePath, zip =>
        {
            var tracker = new ProgressTracker(progress, items.Sum(i => i.Size));
            foreach (var item in items)
            {
                zip.GetEntry(item.EntryPath)?.Delete(); // заміна однойменного запису
                WriteEntry(zip, item, strategy, tracker, ct);
            }
            tracker.Complete();
        }, ct);

    public Task RemoveAsync(string archivePath, IReadOnlyCollection<string> entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        ModifyAsync(archivePath, zip =>
        {
            var targets = entryPaths.Select(ArchiveEntryInfo.NormalizePath).ToHashSet(StringComparer.Ordinal);
            var toDelete = zip.Entries
                .Where(e =>
                {
                    var name = ArchiveEntryInfo.NormalizePath(e.FullName);
                    return targets.Contains(name) || targets.Any(t => name.StartsWith(t + "/", StringComparison.Ordinal));
                })
                .ToList();
            for (var i = 0; i < toDelete.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                toDelete[i].Delete();
                progress?.Report(new OperationProgress((i + 1) * 100.0 / toDelete.Count, toDelete[i].FullName));
            }
        }, ct);

    public Task ExtractAsync(string archivePath, string destinationDirectory, IReadOnlyCollection<string>? entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var zip = OpenRead(archivePath);
            var selected = entryPaths?.ToHashSet(StringComparer.Ordinal);
            var entries = zip.Entries
                .Where(e => selected is null || selected.Contains(ArchiveEntryInfo.NormalizePath(e.FullName)))
                .ToList();

            var tracker = new ProgressTracker(progress, entries.Sum(e => e.Length));
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                var destination = PathGuard.ResolveSafeDestination(destinationDirectory, entry.FullName);
                if (IsDirectory(entry))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                tracker.CurrentItem = entry.FullName;
                using (var input = entry.Open())
                using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    tracker.Copy(input, output, ct);
                }
                File.SetLastWriteTime(destination, entry.LastWriteTime.LocalDateTime);
            }
            tracker.Complete();
        }, ct);

    public Task<IntegrityReport> TestAsync(string archivePath, IProgress<OperationProgress>? progress, CancellationToken ct) =>
        Task.Run(() =>
        {
            ZipArchive zip;
            try
            {
                zip = ZipFile.OpenRead(archivePath);
            }
            catch (InvalidDataException ex)
            {
                return IntegrityReport.Fatal(archivePath, $"Центральний каталог ZIP пошкоджено: {ex.Message}");
            }

            using (zip)
            {
                var corrupted = new List<CorruptedEntry>();
                var files = zip.Entries.Where(e => !IsDirectory(e)).ToList();
                var tracker = new ProgressTracker(progress, files.Sum(e => e.Length));
                var buffer = new byte[ProgressTracker.BufferSize];

                foreach (var entry in files)
                {
                    ct.ThrowIfCancellationRequested();
                    tracker.CurrentItem = entry.FullName;
                    try
                    {
                        // Тестова декомпресія в пам'ять без запису на диск із перерахунком CRC32.
                        uint crc = 0;
                        long length = 0;
                        using var stream = entry.Open();
                        int read;
                        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            crc = Crc32.Append(crc, buffer.AsSpan(0, read));
                            length += read;
                            tracker.Add(read);
                        }

                        if (crc != entry.Crc32)
                            corrupted.Add(new CorruptedEntry(entry.FullName, $"CRC32 не збігається (очікувалось {entry.Crc32:x8}, отримано {crc:x8})"));
                        else if (length != entry.Length)
                            corrupted.Add(new CorruptedEntry(entry.FullName, "Розмір розпакованих даних не збігається із заголовком"));
                    }
                    catch (InvalidDataException ex)
                    {
                        corrupted.Add(new CorruptedEntry(entry.FullName, $"Помилка декомпресії: {ex.Message}"));
                    }
                }
                tracker.Complete();
                return new IntegrityReport(archivePath, files.Count, corrupted, null);
            }
        }, ct);

    public Task<string?> ReadCommentAsync(string archivePath, CancellationToken ct) =>
        Task.Run(() =>
        {
            using var zip = OpenRead(archivePath);
            return string.IsNullOrEmpty(zip.Comment) ? null : zip.Comment;
        }, ct);

    public Task WriteCommentAsync(string archivePath, string? comment, CancellationToken ct) =>
        ModifyAsync(archivePath, zip => zip.Comment = comment ?? "", ct);

    // ---------- допоміжне ----------

    private static ZipArchive OpenRead(string archivePath)
    {
        try
        {
            return ZipFile.Open(archivePath, ZipArchiveMode.Read, Encoding.UTF8);
        }
        catch (InvalidDataException ex)
        {
            throw new ArchiveException($"Файл «{Path.GetFileName(archivePath)}» пошкоджено або це не ZIP-архів.", ex);
        }
    }

    /// <summary>Будь-яка зміна вмісту виконується над копією архіву з атомарною заміною.</summary>
    private static Task ModifyAsync(string archivePath, Action<ZipArchive> change, CancellationToken ct) =>
        Task.Run(() => AtomicFile.WriteAsync(archivePath, temp =>
        {
            File.Copy(archivePath, temp, overwrite: true);
            using var zip = ZipFile.Open(temp, ZipArchiveMode.Update, Encoding.UTF8);
            change(zip);
            ct.ThrowIfCancellationRequested();
        }), ct);

    private static void WriteEntry(ZipArchive zip, SourceItem item, ICompressionStrategy strategy,
        ProgressTracker tracker, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        tracker.CurrentItem = item.EntryPath;
        var entry = zip.CreateEntry(item.EntryPath, strategy.LevelForEntry(item.EntryPath, item.Size));
        entry.LastWriteTime = ClampZipTime(File.GetLastWriteTime(item.FullPath));

        using var input = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, ProgressTracker.BufferSize, FileOptions.SequentialScan);
        using var output = entry.Open();
        tracker.Copy(input, output, ct);
    }

    private static bool IsDirectory(ZipArchiveEntry e) =>
        e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');

    /// <summary>Формат дати DOS у ZIP підтримує лише 1980–2107 роки.</summary>
    private static DateTimeOffset ClampZipTime(DateTime time)
    {
        var min = new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Local);
        var max = new DateTime(2107, 12, 31, 23, 59, 58, DateTimeKind.Local);
        return time < min ? min : time > max ? max : time;
    }
}

public sealed class ZipHandlerCreator : ArchiveHandlerCreator
{
    public override ArchiveFormat Format => ArchiveFormat.Zip;
    public override IReadOnlyList<string> Extensions { get; } = new[] { ".zip" };

    protected override IReadOnlyList<byte[]> Signatures { get; } = new[]
    {
        "PK\u0003\u0004"u8.ToArray(), // звичайний архів
        "PK\u0005\u0006"u8.ToArray()  // порожній архів
    };

    public override IArchiveHandler CreateHandler() => new ZipArchiveHandler();
}
