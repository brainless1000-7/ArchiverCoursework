namespace Archiver.Domain.History;

public enum OperationType
{
    Create,
    Open,
    Add,
    Remove,
    Extract,
    EditMetadata,
    Checksum,
    Test,
    Split,
    Merge,
    PeerSend,
    PeerReceive
}

/// <summary>Запис журналу операцій (FR-11).</summary>
public sealed class OperationRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public OperationType Type { get; set; }
    public string ArchivePath { get; set; } = "";
    public bool Success { get; set; }
    public string? Details { get; set; }
    public TimeSpan Duration { get; set; }
}
