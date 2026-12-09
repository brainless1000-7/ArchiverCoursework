using System.Text;
using Archiver.Application.Abstractions;
using Archiver.Application.Compression;
using Archiver.Application.Formats;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Infrastructure.Formats.Common;
using Archiver.Infrastructure.Processes;

namespace Archiver.Infrastructure.Formats.Rar;

/// <summary>
/// Адаптер: реалізує спільний контракт <see cref="IArchiveHandler"/> через команди
/// утиліти RAR. Перетворює виклики (додати список файлів, прочитати коментар, протестувати)
/// у командні рядки, а текстовий вивід і коди завершення утиліти — у моделі застосунку.
/// </summary>
public sealed class RarArchiveAdapter : IArchiveHandler
{
    private readonly RarCommandLine _rar;

    public RarArchiveAdapter(RarCommandLine rar) => _rar = rar;

    public ArchiveFormat Format => ArchiveFormat.Rar;

    public ArchiveCapabilities Capabilities => _rar.IsAvailable ? ArchiveCapabilities.Full : ArchiveCapabilities.None;

    public async Task<IReadOnlyList<ArchiveEntryInfo>> ListAsync(string archivePath, CancellationToken ct = default)
    {
        var result = await _rar.ListTechnicalAsync(archivePath, ct).ConfigureAwait(false);
        EnsureSuccess(result, archivePath);
        return RarListingParser.Parse(result.StandardOutput);
    }

    public Task CreateAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        // RAR сам дописує файли в архів, тож для атомарності пакуємо в тимчасову копію.
        AtomicFile.WriteAsync(archivePath, temp => AddItemsAsync(temp, items, strategy, progress, ct));

    public Task AddAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        AtomicFile.WriteAsync(archivePath, async temp =>
        {
            File.Copy(archivePath, temp, overwrite: true);
            await AddItemsAsync(temp, items, strategy, progress, ct).ConfigureAwait(false);
        });

    public Task RemoveAsync(string archivePath, IReadOnlyCollection<string> entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct) =>
        AtomicFile.WriteAsync(archivePath, async temp =>
        {
            File.Copy(archivePath, temp, overwrite: true);
            var result = await _rar.DeleteAsync(temp, entryPaths, ct).ConfigureAwait(false);
            EnsureSuccess(result, archivePath);
            progress?.Report(new OperationProgress(100, null));
        });

    public async Task ExtractAsync(string archivePath, string destinationDirectory, IReadOnlyCollection<string>? entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var result = await _rar.ExtractAsync(archivePath, destinationDirectory, entryPaths, ct).ConfigureAwait(false);
        EnsureSuccess(result, archivePath);
        progress?.Report(new OperationProgress(100, null));
    }

    public async Task<IntegrityReport> TestAsync(string archivePath, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var entries = await ListSafeAsync(archivePath, ct).ConfigureAwait(false);
        var result = await _rar.TestAsync(archivePath, ct).ConfigureAwait(false);
        progress?.Report(new OperationProgress(100, null));

        var fileCount = entries?.Count(e => !e.IsDirectory) ?? 0;
        switch (result.ExitCode)
        {
            case RarCommandLine.Success:
            case RarCommandLine.Warning:
                return new IntegrityReport(archivePath, fileCount, Array.Empty<CorruptedEntry>(), null);

            case RarCommandLine.CrcError:
                var corrupted = ParseCorrupted(result.CombinedOutput);
                if (corrupted.Count == 0)
                    corrupted.Add(new CorruptedEntry("(архів)", "RAR повідомив про помилку контрольної суми"));
                return new IntegrityReport(archivePath, fileCount, corrupted, null);

            default:
                return IntegrityReport.Fatal(archivePath, Describe(result));
        }
    }

    public async Task<string?> ReadCommentAsync(string archivePath, CancellationToken ct)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"archiver-cmt-{Guid.NewGuid():N}.txt");
        try
        {
            var result = await _rar.WriteCommentToFileAsync(archivePath, temp, ct).ConfigureAwait(false);
            if (result.ExitCode != RarCommandLine.Success || !File.Exists(temp)) return null;
            var text = (await File.ReadAllTextAsync(temp, Encoding.Unicode, ct).ConfigureAwait(false)).TrimStart('﻿');
            return string.IsNullOrEmpty(text) ? null : text;
        }
        finally
        {
            AtomicFile.TryDelete(temp);
        }
    }

    public Task WriteCommentAsync(string archivePath, string? comment, CancellationToken ct) =>
        AtomicFile.WriteAsync(archivePath, async temp =>
        {
            File.Copy(archivePath, temp, overwrite: true);
            var commentFile = Path.Combine(Path.GetTempPath(), $"archiver-cmt-{Guid.NewGuid():N}.txt");
            try
            {
                // UTF-16 LE з BOM відповідає ключу -scuc і зберігає кирилицю без втрат.
                await File.WriteAllTextAsync(commentFile, comment ?? "", new UnicodeEncoding(false, true), ct).ConfigureAwait(false);
                var result = await _rar.SetCommentAsync(temp, commentFile, ct).ConfigureAwait(false);
                EnsureSuccess(result, archivePath);
            }
            finally
            {
                AtomicFile.TryDelete(commentFile);
            }
        });

    // ---------- допоміжне ----------

    private async Task AddItemsAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        // Утиліта зберігає шляхи відносно робочого каталогу, тому групуємо файли за коренем вибору.
        var groups = items.GroupBy(i => i.RootDirectory).ToList();
        var done = 0;
        foreach (var group in groups)
        {
            foreach (var chunk in group.Select(i => i.EntryPath).Chunk(200)) // обмеження довжини командного рядка
            {
                ct.ThrowIfCancellationRequested();
                var result = await _rar.AddAsync(archivePath, group.Key, chunk, strategy.RarSwitches, ct).ConfigureAwait(false);
                EnsureSuccess(result, archivePath);
                done += chunk.Length;
                progress?.Report(new OperationProgress(done * 100.0 / items.Count, chunk[^1]));
            }
        }
    }

    private async Task<IReadOnlyList<ArchiveEntryInfo>?> ListSafeAsync(string archivePath, CancellationToken ct)
    {
        try { return await ListAsync(archivePath, ct).ConfigureAwait(false); }
        catch (ArchiveException) { return null; }
    }

    /// <summary>Рядки виду «sub/b.txt   - checksum error» або «... CRC failed in ...».</summary>
    internal static List<CorruptedEntry> ParseCorrupted(string output)
    {
        var list = new List<CorruptedEntry>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            var marker = line.IndexOf(" - checksum error", StringComparison.OrdinalIgnoreCase);
            if (marker > 0)
            {
                list.Add(new CorruptedEntry(ArchiveEntryInfo.NormalizePath(line[..marker].Trim()), "Помилка контрольної суми (CRC)"));
                continue;
            }
            var crcFailed = line.IndexOf("CRC failed in ", StringComparison.OrdinalIgnoreCase);
            if (crcFailed >= 0)
            {
                var name = line[(crcFailed + "CRC failed in ".Length)..].Split(". ")[0].Trim();
                list.Add(new CorruptedEntry(ArchiveEntryInfo.NormalizePath(name), "Помилка контрольної суми (CRC)"));
            }
        }
        return list;
    }

    private static void EnsureSuccess(ProcessResult result, string archivePath)
    {
        if (result.ExitCode is RarCommandLine.Success or RarCommandLine.Warning) return;
        throw new ArchiveException($"RAR не зміг обробити «{Path.GetFileName(archivePath)}»: {Describe(result)}");
    }

    private static string Describe(ProcessResult result)
    {
        var meaning = result.ExitCode switch
        {
            RarCommandLine.FatalError => "критична помилка або архів пошкоджено",
            RarCommandLine.CrcError => "помилка контрольної суми",
            RarCommandLine.NoFiles => "не знайдено файлів, що відповідають запиту",
            RarCommandLine.UserBreak => "операцію перервано",
            _ => $"код завершення {result.ExitCode}"
        };
        var details = result.CombinedOutput.Trim();
        return string.IsNullOrEmpty(details) ? meaning : $"{meaning}. {details}";
    }
}

public sealed class RarHandlerCreator : ArchiveHandlerCreator
{
    private readonly string? _rarPath;
    private readonly IProcessRunner _runner;

    public RarHandlerCreator(string? rarPath, IProcessRunner runner)
    {
        _rarPath = rarPath;
        _runner = runner;
    }

    public override ArchiveFormat Format => ArchiveFormat.Rar;
    public override IReadOnlyList<string> Extensions { get; } = new[] { ".rar" };

    protected override IReadOnlyList<byte[]> Signatures { get; } = new[]
    {
        "Rar!\u001A\u0007"u8.ToArray() // спільний початок сигнатур RAR 1.5–4.x і RAR 5
    };

    public override IArchiveHandler CreateHandler() => new RarArchiveAdapter(new RarCommandLine(_rarPath, _runner));
}
