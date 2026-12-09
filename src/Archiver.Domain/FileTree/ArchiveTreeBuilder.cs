using Archiver.Domain.Archives;

namespace Archiver.Domain.FileTree;

/// <summary>Будує дерево вузлів з плаского списку записів архіву.</summary>
public static class ArchiveTreeBuilder
{
    public static DirectoryNode Build(IEnumerable<ArchiveEntryInfo> entries)
    {
        var root = DirectoryNode.CreateRoot();
        foreach (var entry in entries)
        {
            var parts = ArchiveEntryInfo.NormalizePath(entry.Path)
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            var dir = root;
            for (var i = 0; i < parts.Length - 1; i++)
                dir = dir.GetOrAddDirectory(parts[i]);

            var name = parts[^1];
            if (entry.IsDirectory)
            {
                var d = dir.GetOrAddDirectory(name);
                d.Modified ??= entry.Modified;
            }
            else if (dir.FindChild(name) is null)
            {
                dir.Add(new FileNode(name, dir)
                {
                    Size = entry.Size,
                    CompressedSize = entry.CompressedSize,
                    Modified = entry.Modified,
                    Crc32 = entry.Crc32,
                    EntryPath = entry.Path
                });
            }
        }
        return root;
    }
}
