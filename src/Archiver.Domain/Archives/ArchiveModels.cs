namespace Archiver.Domain.Archives;

/// <summary>Опис одного запису архіву так, як його повертає обробник формату.</summary>
/// <param name="Path">Шлях усередині архіву з розділювачем «/», без завершального «/».</param>
public sealed record ArchiveEntryInfo(
    string Path,
    bool IsDirectory,
    long Size,
    long? CompressedSize,
    DateTimeOffset? Modified,
    uint? Crc32)
{
    public static string NormalizePath(string raw)
    {
        var p = raw.Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        return p.TrimEnd('/');
    }
}

/// <summary>Файл, який потрібно помістити в архів.</summary>
/// <param name="FullPath">Повний шлях до файлу на диску.</param>
/// <param name="EntryPath">Шлях усередині архіву (відносний, з «/»).</param>
public sealed record SourceItem(string FullPath, string EntryPath, long Size)
{
    /// <summary>Каталог, відносно якого побудовано <see cref="EntryPath"/>.</summary>
    public string RootDirectory
    {
        get
        {
            var depth = EntryPath.Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
            var dir = FullPath;
            for (var i = 0; i < depth; i++) dir = System.IO.Path.GetDirectoryName(dir)!;
            return dir;
        }
    }
}

/// <summary>Стан виконання тривалої операції для індикатора прогресу.</summary>
public readonly record struct OperationProgress(double Percent, string? CurrentItem);

/// <summary>Метадані архіву: коментар зберігається в самому архіві, якщо формат це дозволяє,
/// решта полів — у локальній базі даних застосунку.</summary>
public sealed class ArchiveMetadata
{
    public string ArchivePath { get; set; } = "";
    public string? Comment { get; set; }
    public string? Author { get; set; }
    public List<string> Tags { get; set; } = new();
    public DateTime? UpdatedAt { get; set; }

    /// <summary>true, якщо коментар записано в заголовок архіву, а не лише в БД.</summary>
    public bool CommentStoredInArchive { get; set; }
}

public sealed record CorruptedEntry(string Path, string Reason);

/// <summary>Результат тестування цілісності архіву.</summary>
public sealed record IntegrityReport(
    string ArchivePath,
    int CheckedEntries,
    IReadOnlyList<CorruptedEntry> CorruptedEntries,
    string? FatalError)
{
    public bool IsHealthy => FatalError is null && CorruptedEntries.Count == 0;

    public static IntegrityReport Fatal(string archivePath, string error) =>
        new(archivePath, 0, Array.Empty<CorruptedEntry>(), error);
}
