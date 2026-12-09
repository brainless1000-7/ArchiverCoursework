using Archiver.Domain.Archives;
using Archiver.Domain.FileTree;
using Archiver.Domain.History;
using Archiver.Domain.Network;

namespace Archiver.Application.Abstractions;

/// <summary>Алгоритм обчислення контрольної суми (CRC32, MD5, SHA-256 …).</summary>
public interface IChecksumAlgorithm
{
    string Name { get; }

    /// <summary>Повертає хеш у вигляді рядка з шістнадцяткових цифр у нижньому регістрі.</summary>
    Task<string> ComputeAsync(Stream stream, IProgress<long>? bytesProcessed, CancellationToken ct);
}

/// <summary>Будує дерево вихідних файлів з виділених користувачем шляхів.</summary>
public interface ISourceScanner
{
    /// <returns>Корінь, дочірні елементи якого — виділені файли та каталоги.</returns>
    DirectoryNode Scan(IReadOnlyList<string> paths, CancellationToken ct);
}

public interface IOperationHistoryRepository
{
    void Add(OperationRecord record);
    IReadOnlyList<OperationRecord> GetRecent(int count);
    IReadOnlyList<OperationRecord> GetForArchive(string archivePath);
}

public interface IMetadataRepository
{
    ArchiveMetadata? Find(string archivePath);
    void Save(ArchiveMetadata metadata);
}

public interface IPeerRepository
{
    IReadOnlyList<PeerInfo> GetAll();
    void Upsert(PeerInfo peer);
    void Remove(Guid nodeId);
}

/// <summary>Мережевий вузол P2P: одночасно приймає архіви і надсилає їх іншим вузлам.</summary>
public interface IPeerNetwork : IAsyncDisposable
{
    Guid NodeId { get; }
    string NodeName { get; }
    int Port { get; }
    bool IsRunning { get; }

    IReadOnlyList<PeerInfo> DiscoveredPeers { get; }

    event EventHandler<PeerInfo>? PeerDiscovered;
    event EventHandler<ReceivedArchive>? ArchiveReceived;

    Task StartAsync(CancellationToken ct = default);
    Task StopAsync();

    Task<TransferResult> SendAsync(string filePath, PeerInfo target,
        IProgress<OperationProgress>? progress, CancellationToken ct);
}
