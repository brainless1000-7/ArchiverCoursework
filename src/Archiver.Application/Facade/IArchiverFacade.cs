using Archiver.Application.Checksums;
using Archiver.Application.Compression;
using Archiver.Domain.Archives;
using Archiver.Domain.FileTree;
using Archiver.Domain.History;
using Archiver.Domain.Network;

namespace Archiver.Application.Facade;

/// <summary>
/// Єдина точка входу до ядра застосунку для рівня представлення.
/// Кожен метод відповідає одному варіанту використання з розділу 1.
/// </summary>
public interface IArchiverFacade
{
    IReadOnlyList<FormatInfo> GetFormats();
    IReadOnlyList<ICompressionStrategy> CompressionStrategies { get; }
    IReadOnlyList<string> ChecksumAlgorithms { get; }

    Task<SelectionSummary> AnalyzeSelectionAsync(IReadOnlyList<string> paths, CancellationToken ct = default);
    Task<CreateArchiveResult> CreateArchiveAsync(CreateArchiveRequest request, IProgress<OperationProgress>? progress, CancellationToken ct = default);
    Task<ArchiveContents> OpenArchiveAsync(string archivePath, CancellationToken ct = default);
    Task AddFilesAsync(string archivePath, IReadOnlyList<string> sourcePaths, string compressionStrategyId, IProgress<OperationProgress>? progress, CancellationToken ct = default);
    Task RemoveEntriesAsync(string archivePath, IReadOnlyList<ArchiveNode> nodes, IProgress<OperationProgress>? progress, CancellationToken ct = default);
    Task ExtractAsync(string archivePath, string destinationDirectory, IReadOnlyList<ArchiveNode>? nodes, IProgress<OperationProgress>? progress, CancellationToken ct = default);

    Task<ArchiveMetadata> GetMetadataAsync(string archivePath, CancellationToken ct = default);
    Task SaveMetadataAsync(ArchiveMetadata metadata, CancellationToken ct = default);

    Task<string> ComputeChecksumAsync(string path, string algorithm, IProgress<OperationProgress>? progress, CancellationToken ct = default);
    Task<ChecksumVerification> VerifyChecksumAsync(string path, string algorithm, string expected, IProgress<OperationProgress>? progress, CancellationToken ct = default);
    Task<IntegrityReport> TestArchiveAsync(string archivePath, IProgress<OperationProgress>? progress, CancellationToken ct = default);

    Task<IReadOnlyList<string>> SplitArchiveAsync(string archivePath, long volumeSizeBytes, IProgress<OperationProgress>? progress, CancellationToken ct = default);
    Task<string> MergeVolumesAsync(string firstPartPath, IProgress<OperationProgress>? progress, CancellationToken ct = default);

    IReadOnlyList<PeerInfo> GetPeers();
    void SavePeer(PeerInfo peer);
    Task<TransferResult> SendToPeerAsync(string archivePath, PeerInfo peer, IProgress<OperationProgress>? progress, CancellationToken ct = default);
    event EventHandler<ReceivedArchive>? ArchiveReceived;
    event EventHandler<PeerInfo>? PeerDiscovered;

    IReadOnlyList<OperationRecord> GetHistory(int count = 200);
}
