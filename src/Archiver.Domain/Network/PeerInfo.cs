namespace Archiver.Domain.Network;

/// <summary>Інший запущений екземпляр застосунку в мережі.</summary>
public sealed class PeerInfo
{
    public Guid NodeId { get; set; }
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    public DateTime LastSeen { get; set; }

    /// <summary>true — вузол знайдено автоматично в локальній мережі; false — додано вручну.</summary>
    public bool Discovered { get; set; }

    public string Endpoint => $"{Address}:{Port}";
    public override string ToString() => string.IsNullOrEmpty(Name) ? Endpoint : $"{Name} ({Endpoint})";
}

/// <summary>Результат передавання архіву іншому вузлу.</summary>
public sealed record TransferResult(bool Success, string Sha256, long BytesSent, string? Error);

/// <summary>Дані про архів, отриманий від іншого вузла.</summary>
public sealed record ReceivedArchive(string SavedPath, string SenderName, string SenderAddress, string Sha256, bool ChecksumVerified);
