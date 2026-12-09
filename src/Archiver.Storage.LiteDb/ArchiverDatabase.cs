using LiteDB;

namespace Archiver.Storage.LiteDb;

/// <summary>
/// Файл бази даних archiver_data.db. Застосунок тримає один екземпляр
/// <see cref="LiteDatabase"/> на весь час роботи: LiteDB потокобезпечна в межах процесу,
/// тож записи з потоків архівації та з P2P-вузла серіалізуються самою СУБД.
/// </summary>
public sealed class ArchiverDatabase : IDisposable
{
    internal const string HistoryCollection = "history";
    internal const string MetadataCollection = "metadata";
    internal const string PeersCollection = "peers";

    public ArchiverDatabase(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var connection = new ConnectionString
        {
            Filename = path,
            Connection = ConnectionType.Direct // один процес — один відкритий файл
        };
        Database = new LiteDatabase(connection, CreateMapper());
        EnsureIndexes();
    }

    internal LiteDatabase Database { get; }

    internal ILiteCollection<HistoryDocument> History => Database.GetCollection<HistoryDocument>(HistoryCollection);
    internal ILiteCollection<MetadataDocument> Metadata => Database.GetCollection<MetadataDocument>(MetadataCollection);
    internal ILiteCollection<PeerDocument> Peers => Database.GetCollection<PeerDocument>(PeersCollection);

    private static BsonMapper CreateMapper()
    {
        var mapper = new BsonMapper();
        mapper.Entity<HistoryDocument>().Id(x => x.Id, autoId: false);
        mapper.Entity<MetadataDocument>().Id(x => x.Key, autoId: false);
        mapper.Entity<PeerDocument>().Id(x => x.NodeId, autoId: false);
        return mapper;
    }

    private void EnsureIndexes()
    {
        History.EnsureIndex(x => x.Timestamp);
        History.EnsureIndex(x => x.ArchiveKey);
    }

    public void Dispose() => Database.Dispose();
}

/// <summary>Документ журналу операцій.</summary>
public sealed class HistoryDocument
{
    public Guid Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string Type { get; set; } = "";
    public string ArchivePath { get; set; } = "";
    public string ArchiveKey { get; set; } = "";
    public bool Success { get; set; }
    public string? Details { get; set; }
    public long DurationMs { get; set; }
}

/// <summary>Документ метаданих архіву. Ключ — повний шлях у нижньому регістрі.</summary>
public sealed class MetadataDocument
{
    public string Key { get; set; } = "";
    public string ArchivePath { get; set; } = "";
    public string? Comment { get; set; }
    public string? Author { get; set; }
    public List<string> Tags { get; set; } = new();
    public DateTime? UpdatedAt { get; set; }
    public bool CommentStoredInArchive { get; set; }
}

public sealed class PeerDocument
{
    public Guid NodeId { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public DateTime LastSeen { get; set; }
}
