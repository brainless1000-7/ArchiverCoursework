using Archiver.Application.Abstractions;
using Archiver.Domain.Archives;
using Archiver.Domain.History;
using Archiver.Domain.Network;

namespace Archiver.Storage.LiteDb;

internal static class Keys
{
    /// <summary>Шляхи Windows нечутливі до регістру, тому ключ зводиться до нижнього регістру.</summary>
    public static string ForPath(string path) => Path.GetFullPath(path).ToLowerInvariant();
}

public sealed class LiteDbHistoryRepository : IOperationHistoryRepository
{
    private readonly ArchiverDatabase _db;

    public LiteDbHistoryRepository(ArchiverDatabase db) => _db = db;

    public void Add(OperationRecord record) => _db.History.Insert(new HistoryDocument
    {
        Id = record.Id,
        Timestamp = record.Timestamp,
        Type = record.Type.ToString(),
        ArchivePath = record.ArchivePath,
        ArchiveKey = string.IsNullOrEmpty(record.ArchivePath) ? "" : Keys.ForPath(record.ArchivePath),
        Success = record.Success,
        Details = record.Details,
        DurationMs = (long)record.Duration.TotalMilliseconds
    });

    public IReadOnlyList<OperationRecord> GetRecent(int count) =>
        _db.History.Query()
            .OrderByDescending(x => x.Timestamp)
            .Limit(count)
            .ToList()
            .Select(ToRecord)
            .ToList();

    public IReadOnlyList<OperationRecord> GetForArchive(string archivePath)
    {
        var key = Keys.ForPath(archivePath);
        return _db.History.Find(x => x.ArchiveKey == key)
            .OrderByDescending(x => x.Timestamp)
            .Select(ToRecord)
            .ToList();
    }

    private static OperationRecord ToRecord(HistoryDocument d) => new()
    {
        Id = d.Id,
        Timestamp = d.Timestamp,
        Type = Enum.TryParse<OperationType>(d.Type, out var type) ? type : OperationType.Open,
        ArchivePath = d.ArchivePath,
        Success = d.Success,
        Details = d.Details,
        Duration = TimeSpan.FromMilliseconds(d.DurationMs)
    };
}

public sealed class LiteDbMetadataRepository : IMetadataRepository
{
    private readonly ArchiverDatabase _db;

    public LiteDbMetadataRepository(ArchiverDatabase db) => _db = db;

    public ArchiveMetadata? Find(string archivePath)
    {
        var doc = _db.Metadata.FindById(Keys.ForPath(archivePath));
        return doc is null
            ? null
            : new ArchiveMetadata
            {
                ArchivePath = doc.ArchivePath,
                Comment = doc.Comment,
                Author = doc.Author,
                Tags = doc.Tags,
                UpdatedAt = doc.UpdatedAt,
                CommentStoredInArchive = doc.CommentStoredInArchive
            };
    }

    public void Save(ArchiveMetadata metadata) => _db.Metadata.Upsert(new MetadataDocument
    {
        Key = Keys.ForPath(metadata.ArchivePath),
        ArchivePath = metadata.ArchivePath,
        // Якщо коментар записано в сам архів, у базі його копія не потрібна.
        Comment = metadata.CommentStoredInArchive ? null : metadata.Comment,
        Author = metadata.Author,
        Tags = metadata.Tags,
        UpdatedAt = metadata.UpdatedAt,
        CommentStoredInArchive = metadata.CommentStoredInArchive
    });
}

public sealed class LiteDbPeerRepository : IPeerRepository
{
    private readonly ArchiverDatabase _db;

    public LiteDbPeerRepository(ArchiverDatabase db) => _db = db;

    public IReadOnlyList<PeerInfo> GetAll() =>
        _db.Peers.FindAll()
            .Select(d => new PeerInfo
            {
                NodeId = d.NodeId,
                Name = d.Name,
                Address = d.Address,
                Port = d.Port,
                LastSeen = d.LastSeen,
                Discovered = false
            })
            .ToList();

    public void Upsert(PeerInfo peer) => _db.Peers.Upsert(new PeerDocument
    {
        NodeId = peer.NodeId,
        Name = peer.Name,
        Address = peer.Address,
        Port = peer.Port,
        LastSeen = peer.LastSeen
    });

    public void Remove(Guid nodeId) => _db.Peers.Delete(nodeId);
}
