namespace Archiver.Domain.FileTree;

/// <summary>
/// Вузол ієрархії файлів. Та сама ієрархія описує і вміст відкритого архіву,
/// і файли, які користувач обрав для пакування. Операції над деревом
/// (статистика, перевірка шляхів, збір записів) винесено у відвідувачі,
/// тому класи вузлів не змінюються при додаванні нових операцій.
/// </summary>
public abstract class ArchiveNode
{
    protected ArchiveNode(string name, DirectoryNode? parent)
    {
        Name = name;
        Parent = parent;
    }

    public string Name { get; }
    public DirectoryNode? Parent { get; internal set; }

    /// <summary>Шлях від кореня дерева з розділювачем «/». Для кореня — порожній рядок.</summary>
    public string Path => Parent is null || Parent.IsRoot
        ? (IsRootNode ? "" : Name)
        : $"{Parent.Path}/{Name}";

    private bool IsRootNode => this is DirectoryNode { IsRoot: true };

    public abstract void Accept(ArchiveNodeVisitor visitor);
}

public sealed class FileNode : ArchiveNode
{
    public FileNode(string name, DirectoryNode? parent) : base(name, parent) { }

    public long Size { get; init; }
    public long? CompressedSize { get; init; }
    public DateTimeOffset? Modified { get; init; }
    public uint? Crc32 { get; init; }

    /// <summary>Повний шлях на диску (лише для дерева вихідних файлів).</summary>
    public string? SourcePath { get; init; }

    /// <summary>Шлях запису саме так, як він записаний в архіві (для перевірки безпеки).</summary>
    public string? EntryPath { get; init; }

    /// <summary>false, якщо файл неможливо відкрити для читання (заблокований або немає прав).</summary>
    public bool IsReadable { get; init; } = true;

    public override void Accept(ArchiveNodeVisitor visitor) => visitor.VisitFile(this);
}

public sealed class DirectoryNode : ArchiveNode
{
    private readonly List<ArchiveNode> _children = new();
    private readonly Dictionary<string, ArchiveNode> _byName = new(StringComparer.OrdinalIgnoreCase);

    public DirectoryNode(string name, DirectoryNode? parent, bool isRoot = false) : base(name, parent)
    {
        IsRoot = isRoot;
    }

    public static DirectoryNode CreateRoot() => new("", null, isRoot: true);

    public bool IsRoot { get; }
    public IReadOnlyList<ArchiveNode> Children => _children;

    /// <summary>Повний шлях на диску (лише для дерева вихідних файлів).</summary>
    public string? SourcePath { get; init; }

    public DateTimeOffset? Modified { get; set; }

    public T Add<T>(T node) where T : ArchiveNode
    {
        if (_byName.ContainsKey(node.Name))
            throw new InvalidOperationException($"Елемент «{node.Name}» уже існує в «{Path}».");
        node.Parent = this;
        _children.Add(node);
        _byName[node.Name] = node;
        return node;
    }

    public DirectoryNode GetOrAddDirectory(string name)
    {
        if (_byName.TryGetValue(name, out var existing))
        {
            return existing as DirectoryNode
                ?? throw new InvalidOperationException($"«{name}» у «{Path}» є файлом, а не каталогом.");
        }
        return Add(new DirectoryNode(name, this));
    }

    public ArchiveNode? FindChild(string name) => _byName.GetValueOrDefault(name);

    /// <summary>Пошук вузла за відносним шляхом («a/b/c.txt»).</summary>
    public ArchiveNode? Find(string relativePath)
    {
        ArchiveNode current = this;
        foreach (var part in relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current is not DirectoryNode dir) return null;
            var next = dir.FindChild(part);
            if (next is null) return null;
            current = next;
        }
        return current;
    }

    public override void Accept(ArchiveNodeVisitor visitor) => visitor.VisitDirectory(this);
}
