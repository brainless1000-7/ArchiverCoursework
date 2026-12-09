using Archiver.Domain.Archives;
using Archiver.Domain.FileTree;

namespace Archiver.Application.Facade;

public sealed record SelectionSummary(int FileCount, int DirectoryCount, long TotalBytes, IReadOnlyList<string> UnreadableFiles);

public sealed record CreateArchiveRequest(
    IReadOnlyList<string> SourcePaths,
    string TargetPath,
    ArchiveFormat Format,
    string CompressionStrategyId,
    long? VolumeSizeBytes = null,
    bool SkipUnreadable = false);

public sealed record CreateArchiveResult(
    string ArchivePath,
    IReadOnlyList<string> OutputFiles,
    int FileCount,
    long SourceBytes,
    long ArchiveBytes);

public sealed record ArchiveContents(
    string ArchivePath,
    ArchiveFormat Format,
    ArchiveCapabilities Capabilities,
    DirectoryNode Root,
    IReadOnlyList<ArchiveEntryInfo> Entries,
    long ArchiveBytes);

/// <summary>Опис формату для інтерфейсу: назва, можливості і пояснення обмежень.</summary>
public sealed record FormatInfo(ArchiveFormat Format, string DisplayName, ArchiveCapabilities Capabilities, string? Note);
