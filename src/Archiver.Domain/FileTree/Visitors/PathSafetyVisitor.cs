using Archiver.Domain.Security;

namespace Archiver.Domain.FileTree.Visitors;

/// <summary>
/// Перевіряє, що жоден запис архіву не має абсолютного шляху чи переходів «..»
/// (захист від Zip Slip, NFR-06). Запускається перед розпакуванням: якщо знайдено
/// небезпечні шляхи, операція скасовується ще до запису будь-якого файлу на диск.
/// </summary>
public sealed class PathSafetyVisitor : ArchiveNodeVisitor
{
    private readonly List<string> _unsafe = new();

    public IReadOnlyList<string> UnsafePaths => _unsafe;
    public bool IsSafe => _unsafe.Count == 0;

    public override void VisitFile(FileNode file)
    {
        // Перевіряємо і «сирий» шлях з архіву: при побудові дерева початковий «/»
        // абсолютного шляху губиться, а він теж є ознакою атаки.
        if (file.EntryPath is not null && !PathGuard.IsSafeRelativePath(file.EntryPath))
        {
            _unsafe.Add(file.EntryPath);
            return;
        }
        Check(file);
    }

    public override void VisitDirectory(DirectoryNode directory)
    {
        if (!directory.IsRoot) Check(directory);
        base.VisitDirectory(directory);
    }

    private void Check(ArchiveNode node)
    {
        if (!PathGuard.IsSafeRelativePath(node.Name) || !PathGuard.IsSafeRelativePath(node.Path))
            _unsafe.Add(node.Path);
    }
}
