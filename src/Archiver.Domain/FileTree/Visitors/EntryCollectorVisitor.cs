namespace Archiver.Domain.FileTree.Visitors;

/// <summary>
/// Розгортає виділені вузли (зокрема каталоги) у плаский список файлів.
/// Потрібен, коли користувач виділяє папку для видалення чи розпакування,
/// а обробник формату працює з окремими записами, та коли з дерева вихідних
/// файлів формується список для пакування.
/// </summary>
public sealed class EntryCollectorVisitor : ArchiveNodeVisitor
{
    private readonly List<FileNode> _files = new();
    private readonly List<DirectoryNode> _directories = new();

    public IReadOnlyList<FileNode> Files => _files;
    public IReadOnlyList<DirectoryNode> Directories => _directories;

    /// <summary>Шляхи всіх зібраних елементів: файлів і (за потреби) каталогів.</summary>
    public IReadOnlyList<string> GetPaths(bool includeDirectories)
    {
        var result = _files.Select(f => f.Path).ToList();
        if (includeDirectories) result.AddRange(_directories.Select(d => d.Path));
        return result;
    }

    public override void VisitFile(FileNode file) => _files.Add(file);

    public override void VisitDirectory(DirectoryNode directory)
    {
        if (!directory.IsRoot) _directories.Add(directory);
        base.VisitDirectory(directory);
    }
}
