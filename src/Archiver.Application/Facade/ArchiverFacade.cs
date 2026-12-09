using System.Diagnostics;
using Archiver.Application.Abstractions;
using Archiver.Application.Checksums;
using Archiver.Application.Compression;
using Archiver.Application.Formats;
using Archiver.Application.Volumes;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.FileTree;
using Archiver.Domain.FileTree.Visitors;
using Archiver.Domain.History;
using Archiver.Domain.Network;

namespace Archiver.Application.Facade;

/// <summary>
/// Фасад ядра. Координує підсистеми (обробники форматів, контрольні суми, томи,
/// P2P-вузол, сховище) і веде журнал операцій. Сам не містить логіки форматів:
/// вона інкапсульована в обробниках, які фасад отримує через <see cref="ArchiveHandlerProvider"/>.
/// Усі методи асинхронні й не захоплюють контекст синхронізації, тому важкі
/// операції виконуються поза потоком інтерфейсу (NFR-01).
/// </summary>
public sealed class ArchiverFacade : IArchiverFacade
{
    private readonly ArchiveHandlerProvider _handlers;
    private readonly CompressionStrategyCatalog _strategies;
    private readonly ChecksumService _checksums;
    private readonly VolumeService _volumes;
    private readonly ISourceScanner _scanner;
    private readonly IOperationHistoryRepository _history;
    private readonly IMetadataRepository _metadata;
    private readonly IPeerRepository _peers;
    private readonly IPeerNetwork? _network;

    public ArchiverFacade(
        ArchiveHandlerProvider handlers,
        CompressionStrategyCatalog strategies,
        ChecksumService checksums,
        VolumeService volumes,
        ISourceScanner scanner,
        IOperationHistoryRepository history,
        IMetadataRepository metadata,
        IPeerRepository peers,
        IPeerNetwork? network)
    {
        _handlers = handlers;
        _strategies = strategies;
        _checksums = checksums;
        _volumes = volumes;
        _scanner = scanner;
        _history = history;
        _metadata = metadata;
        _peers = peers;
        _network = network;

        if (_network is not null)
        {
            _network.ArchiveReceived += OnArchiveReceived;
            _network.PeerDiscovered += (_, peer) => PeerDiscovered?.Invoke(this, peer);
        }
    }

    public event EventHandler<ReceivedArchive>? ArchiveReceived;
    public event EventHandler<PeerInfo>? PeerDiscovered;

    public IReadOnlyList<ICompressionStrategy> CompressionStrategies => _strategies.All;
    public IReadOnlyList<string> ChecksumAlgorithms => _checksums.AlgorithmNames;

    public IReadOnlyList<FormatInfo> GetFormats() => _handlers.SupportedFormats
        .Select(f =>
        {
            var caps = _handlers.GetHandler(f).Capabilities;
            string? note = caps switch
            {
                ArchiveCapabilities.None => "Потрібна зовнішня утиліта (див. налаштування).",
                _ when !caps.HasFlag(ArchiveCapabilities.Create) => "Лише перегляд, перевірка та розпакування.",
                _ when !caps.HasFlag(ArchiveCapabilities.Comment) => "Коментар зберігається в базі застосунку.",
                _ => null
            };
            return new FormatInfo(f, f.DisplayName(), caps, note);
        })
        .ToList();

    // ---------- Створення та аналіз ----------

    public async Task<SelectionSummary> AnalyzeSelectionAsync(IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        var root = await Task.Run(() => _scanner.Scan(paths, ct), ct).ConfigureAwait(false);
        var stats = new StatisticsVisitor();
        root.Accept(stats);
        return new SelectionSummary(stats.FileCount, stats.DirectoryCount, stats.TotalBytes, stats.UnreadableFiles);
    }

    public Task<CreateArchiveResult> CreateArchiveAsync(CreateArchiveRequest request,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Create, request.TargetPath, async () =>
        {
            var handler = Require(_handlers.GetHandler(request.Format), ArchiveCapabilities.Create);
            var items = await PrepareSourcesAsync(request.SourcePaths, request.SkipUnreadable, ct).ConfigureAwait(false);
            if (items.Count == 0) throw new ArchiveException("Не обрано жодного файлу для пакування.");

            var strategy = _strategies.Get(request.CompressionStrategyId);
            var split = request.VolumeSizeBytes is > 0;
            var createProgress = split ? Scale(progress, 0, 70) : progress;

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(request.TargetPath))!);
            await handler.CreateAsync(request.TargetPath, items, strategy, createProgress, ct).ConfigureAwait(false);

            var archiveBytes = new FileInfo(request.TargetPath).Length;
            IReadOnlyList<string> outputs = new[] { request.TargetPath };

            if (split && archiveBytes > request.VolumeSizeBytes)
            {
                try
                {
                    var parts = await _volumes.SplitAsync(request.TargetPath, request.VolumeSizeBytes!.Value,
                        Scale(progress, 70, 100), ct).ConfigureAwait(false);
                    outputs = parts.Append(VolumeService.ManifestPathFor(request.TargetPath)).ToList();
                }
                finally
                {
                    // Цілий архів був лише проміжним файлом: результатом є томи.
                    File.Delete(request.TargetPath);
                }
            }

            return new CreateArchiveResult(request.TargetPath, outputs, items.Count, items.Sum(i => i.Size), archiveBytes);
        },
        r => $"{r.FileCount} файл(ів), {request.Format.DisplayName()}, стратегія «{_strategies.Get(request.CompressionStrategyId).DisplayName}», томів: {r.OutputFiles.Count(f => VolumeService.IsVolumePart(f))}");

    // ---------- Перегляд і зміна вмісту ----------

    public async Task<ArchiveContents> OpenArchiveAsync(string archivePath, CancellationToken ct = default)
    {
        var handler = Require(_handlers.GetHandlerForFile(archivePath), ArchiveCapabilities.List);
        var entries = await handler.ListAsync(archivePath, ct).ConfigureAwait(false);
        var root = ArchiveTreeBuilder.Build(entries);
        return new ArchiveContents(archivePath, handler.Format, handler.Capabilities, root, entries,
            new FileInfo(archivePath).Length);
    }

    public Task AddFilesAsync(string archivePath, IReadOnlyList<string> sourcePaths, string compressionStrategyId,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Add, archivePath, async () =>
        {
            var handler = Require(_handlers.GetHandlerForFile(archivePath), ArchiveCapabilities.Modify);
            var items = await PrepareSourcesAsync(sourcePaths, skipUnreadable: false, ct).ConfigureAwait(false);
            if (items.Count == 0) throw new ArchiveException("Не обрано жодного файлу для додавання.");
            await handler.AddAsync(archivePath, items, _strategies.Get(compressionStrategyId), progress, ct).ConfigureAwait(false);
            return items.Count;
        }, count => $"Додано файлів: {count}");

    public Task RemoveEntriesAsync(string archivePath, IReadOnlyList<ArchiveNode> nodes,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Remove, archivePath, async () =>
        {
            var handler = Require(_handlers.GetHandlerForFile(archivePath), ArchiveCapabilities.Modify);
            var collector = new EntryCollectorVisitor();
            collector.VisitAll(nodes);
            var paths = collector.GetPaths(includeDirectories: true);
            if (paths.Count == 0) return 0;
            await handler.RemoveAsync(archivePath, paths, progress, ct).ConfigureAwait(false);
            return collector.Files.Count;
        }, count => $"Видалено файлів: {count}");

    public Task ExtractAsync(string archivePath, string destinationDirectory, IReadOnlyList<ArchiveNode>? nodes,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Extract, archivePath, async () =>
        {
            var handler = Require(_handlers.GetHandlerForFile(archivePath), ArchiveCapabilities.Extract);

            // Перевірка всіх шляхів до запису першого байта на диск (NFR-06).
            var entries = await handler.ListAsync(archivePath, ct).ConfigureAwait(false);
            var safety = new PathSafetyVisitor();
            ArchiveTreeBuilder.Build(entries).Accept(safety);
            if (!safety.IsSafe) throw new UnsafeArchiveException(safety.UnsafePaths[0]);

            IReadOnlyCollection<string>? selected = null;
            if (nodes is { Count: > 0 })
            {
                var collector = new EntryCollectorVisitor();
                collector.VisitAll(nodes);
                selected = collector.Files.Select(f => f.EntryPath ?? f.Path).ToHashSet(StringComparer.Ordinal);
            }

            Directory.CreateDirectory(destinationDirectory);
            await handler.ExtractAsync(archivePath, destinationDirectory, selected, progress, ct).ConfigureAwait(false);
            return destinationDirectory;
        }, dest => $"До «{dest}»");

    // ---------- Метадані ----------

    public async Task<ArchiveMetadata> GetMetadataAsync(string archivePath, CancellationToken ct = default)
    {
        var handler = _handlers.GetHandlerForFile(archivePath);
        var metadata = _metadata.Find(Key(archivePath)) ?? new ArchiveMetadata();
        metadata.ArchivePath = Key(archivePath);

        if (handler.Capabilities.HasFlag(ArchiveCapabilities.Comment))
        {
            metadata.Comment = await handler.ReadCommentAsync(archivePath, ct).ConfigureAwait(false);
            metadata.CommentStoredInArchive = true;
        }
        return metadata;
    }

    public Task SaveMetadataAsync(ArchiveMetadata metadata, CancellationToken ct = default) =>
        LoggedAsync(OperationType.EditMetadata, metadata.ArchivePath, async () =>
        {
            var handler = _handlers.GetHandlerForFile(metadata.ArchivePath);
            metadata.ArchivePath = Key(metadata.ArchivePath);
            metadata.UpdatedAt = DateTime.Now;
            metadata.CommentStoredInArchive = handler.Capabilities.HasFlag(ArchiveCapabilities.Comment);

            if (metadata.CommentStoredInArchive)
                await handler.WriteCommentAsync(metadata.ArchivePath, metadata.Comment, ct).ConfigureAwait(false);

            _metadata.Save(metadata);
            return metadata.CommentStoredInArchive;
        }, inArchive => inArchive ? "Коментар записано в архів" : "Метадані збережено в базі застосунку");

    // ---------- Контрольні суми та тестування ----------

    public Task<string> ComputeChecksumAsync(string path, string algorithm,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Checksum, path,
            () => _checksums.ComputeFileAsync(path, algorithm, progress, ct),
            hash => $"{algorithm}: {hash}");

    public Task<ChecksumVerification> VerifyChecksumAsync(string path, string algorithm, string expected,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Checksum, path,
            () => _checksums.VerifyFileAsync(path, algorithm, expected, progress, ct),
            v => v.Matches ? $"{algorithm}: збігається" : $"{algorithm}: НЕ збігається");

    public Task<IntegrityReport> TestArchiveAsync(string archivePath,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Test, archivePath, async () =>
        {
            ArchiveFormat? format;
            try { format = _handlers.DetectFormat(archivePath); }
            catch (IOException ex) { return IntegrityReport.Fatal(archivePath, ex.Message); }
            if (format is null) return IntegrityReport.Fatal(archivePath, "Файл не є архівом підтримуваного формату.");

            var handler = Require(_handlers.GetHandler(format.Value), ArchiveCapabilities.Test);
            return await handler.TestAsync(archivePath, progress, ct).ConfigureAwait(false);
        },
        r => r.IsHealthy
            ? $"Перевірено записів: {r.CheckedEntries}, пошкоджень немає"
            : r.FatalError ?? $"Пошкоджених записів: {r.CorruptedEntries.Count}");

    // ---------- Томи ----------

    public Task<IReadOnlyList<string>> SplitArchiveAsync(string archivePath, long volumeSizeBytes,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Split, archivePath,
            () => _volumes.SplitAsync(archivePath, volumeSizeBytes, progress, ct),
            parts => $"Томів: {parts.Count} по {volumeSizeBytes / (1024 * 1024)} МБ");

    public Task<string> MergeVolumesAsync(string firstPartPath,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.Merge, firstPartPath,
            () => _volumes.MergeAsync(firstPartPath, null, progress, ct),
            output => $"Зібрано у «{Path.GetFileName(output)}»");

    // ---------- P2P ----------

    public IReadOnlyList<PeerInfo> GetPeers()
    {
        var saved = _peers.GetAll();
        var discovered = _network?.DiscoveredPeers ?? Array.Empty<PeerInfo>();
        return saved.Concat(discovered)
            .GroupBy(p => p.Endpoint)
            .Select(g => g.OrderByDescending(p => p.LastSeen).First())
            .ToList();
    }

    public void SavePeer(PeerInfo peer)
    {
        if (peer.NodeId == Guid.Empty) peer.NodeId = Guid.NewGuid();
        _peers.Upsert(peer);
    }

    public Task<TransferResult> SendToPeerAsync(string archivePath, PeerInfo peer,
        IProgress<OperationProgress>? progress, CancellationToken ct = default) =>
        LoggedAsync(OperationType.PeerSend, archivePath, async () =>
        {
            if (_network is null) throw new ArchiveException("Мережевий модуль вимкнено.");
            var result = await _network.SendAsync(archivePath, peer, progress, ct).ConfigureAwait(false);
            if (!result.Success) throw new ArchiveException(result.Error ?? "Передавання не вдалося.");
            return result;
        }, r => $"Вузлу {peer}: {r.BytesSent} байт, SHA-256 підтверджено");

    private void OnArchiveReceived(object? sender, ReceivedArchive archive)
    {
        Log(OperationType.PeerReceive, archive.SavedPath, archive.ChecksumVerified,
            archive.ChecksumVerified
                ? $"Від {archive.SenderName} ({archive.SenderAddress}), SHA-256 підтверджено"
                : $"Від {archive.SenderName}: контрольна сума НЕ збіглася, файл відхилено",
            TimeSpan.Zero);
        ArchiveReceived?.Invoke(this, archive);
    }

    // ---------- Журнал ----------

    public IReadOnlyList<OperationRecord> GetHistory(int count = 200)
    {
        try { return _history.GetRecent(count); }
        catch (Exception) { return Array.Empty<OperationRecord>(); }
    }

    // ---------- Допоміжне ----------

    private async Task<List<SourceItem>> PrepareSourcesAsync(IReadOnlyList<string> paths, bool skipUnreadable, CancellationToken ct)
    {
        var missing = paths.FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p));
        if (missing is not null) throw new ArchiveException($"Файл або папку «{missing}» не знайдено.");

        var root = await Task.Run(() => _scanner.Scan(paths, ct), ct).ConfigureAwait(false);

        var stats = new StatisticsVisitor();
        root.Accept(stats);
        if (stats.UnreadableFiles.Count > 0 && !skipUnreadable)
        {
            var sample = string.Join(Environment.NewLine, stats.UnreadableFiles.Take(5));
            throw new ArchiveException(
                $"Не вдалося прочитати {stats.UnreadableFiles.Count} файл(ів):{Environment.NewLine}{sample}");
        }

        var collector = new EntryCollectorVisitor();
        root.Accept(collector);
        return collector.Files
            .Where(f => f.IsReadable && f.SourcePath is not null)
            .Select(f => new SourceItem(f.SourcePath!, f.Path, f.Size))
            .ToList();
    }

    private static IArchiveHandler Require(IArchiveHandler handler, ArchiveCapabilities capability) =>
        handler.Capabilities.HasFlag(capability)
            ? handler
            : throw new CapabilityNotSupportedException(handler.Format, capability);

    private static string Key(string path) => Path.GetFullPath(path);

    private static IProgress<OperationProgress>? Scale(IProgress<OperationProgress>? inner, double from, double to) =>
        inner is null ? null : new ScaledProgress(inner, from, to);

    private async Task<T> LoggedAsync<T>(OperationType type, string path, Func<Task<T>> action, Func<T, string?> details)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var result = await action().ConfigureAwait(false);
            Log(type, path, true, details(result), sw.Elapsed);
            return result;
        }
        catch (OperationCanceledException)
        {
            Log(type, path, false, "Скасовано користувачем", sw.Elapsed);
            throw;
        }
        catch (Exception ex)
        {
            Log(type, path, false, ex.Message, sw.Elapsed);
            throw;
        }
    }

    private void Log(OperationType type, string path, bool success, string? details, TimeSpan duration)
    {
        try
        {
            _history.Add(new OperationRecord
            {
                Type = type,
                ArchivePath = path,
                Success = success,
                Details = details,
                Duration = duration
            });
        }
        catch (Exception)
        {
            // Збій журналу не повинен переривати основну операцію (NFR-02).
        }
    }

    private sealed class ScaledProgress(IProgress<OperationProgress> inner, double from, double to) : IProgress<OperationProgress>
    {
        public void Report(OperationProgress value) =>
            inner.Report(value with { Percent = from + (to - from) * Math.Clamp(value.Percent, 0, 100) / 100.0 });
    }
}
