namespace Archiver.Domain.FileTree.Visitors;

/// <summary>
/// Підраховує кількість файлів і каталогів, загальний обсяг та збирає файли,
/// недоступні для читання. Використовується для попереднього аналізу перед
/// архівацією (FR-09) і для підсумкового рядка у вікні вмісту архіву.
/// </summary>
public sealed class StatisticsVisitor : ArchiveNodeVisitor
{
    private readonly List<string> _unreadable = new();

    public int FileCount { get; private set; }
    public int DirectoryCount { get; private set; }
    public long TotalBytes { get; private set; }
    public long TotalCompressedBytes { get; private set; }
    public IReadOnlyList<string> UnreadableFiles => _unreadable;

    public override void VisitFile(FileNode file)
    {
        FileCount++;
        TotalBytes += file.Size;
        TotalCompressedBytes += file.CompressedSize ?? 0;
        if (!file.IsReadable) _unreadable.Add(file.SourcePath ?? file.Path);
    }

    public override void VisitDirectory(DirectoryNode directory)
    {
        if (!directory.IsRoot) DirectoryCount++;
        base.VisitDirectory(directory);
    }
}
