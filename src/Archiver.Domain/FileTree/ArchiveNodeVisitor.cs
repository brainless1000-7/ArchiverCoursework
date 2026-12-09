namespace Archiver.Domain.FileTree;

/// <summary>
/// Базовий відвідувач дерева файлів. За замовчуванням обходить каталоги
/// рекурсивно; конкретні відвідувачі перевизначають лише ті методи, які їм потрібні.
/// Щоб додати нову операцію над деревом, достатньо створити нового нащадка цього класу.
/// </summary>
public abstract class ArchiveNodeVisitor
{
    public virtual void VisitFile(FileNode file) { }

    public virtual void VisitDirectory(DirectoryNode directory)
    {
        foreach (var child in directory.Children)
            child.Accept(this);
    }

    /// <summary>Обхід набору вузлів (наприклад, виділених у списку).</summary>
    public void VisitAll(IEnumerable<ArchiveNode> nodes)
    {
        foreach (var node in nodes) node.Accept(this);
    }
}
