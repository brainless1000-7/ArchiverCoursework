using Archiver.Application.Abstractions;
using Archiver.Domain.FileTree;

namespace Archiver.Infrastructure.FileSystem;

/// <summary>
/// Будує дерево вихідних файлів: кожен виділений файл чи каталог стає дочірнім
/// елементом кореня, вміст каталогів обходиться рекурсивно. Для кожного файлу
/// перевіряється, чи його можна відкрити на читання (заблоковані файли, немає прав).
/// </summary>
public sealed class FileSystemSourceScanner : ISourceScanner
{
    public DirectoryNode Scan(IReadOnlyList<string> paths, CancellationToken ct)
    {
        var root = DirectoryNode.CreateRoot();
        foreach (var raw in paths)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(raw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            if (Directory.Exists(path))
            {
                var dir = root.FindChild(Path.GetFileName(path)) as DirectoryNode
                          ?? root.Add(new DirectoryNode(Path.GetFileName(path), root) { SourcePath = path });
                AddDirectoryContent(dir, path, ct);
            }
            else if (File.Exists(path) && root.FindChild(Path.GetFileName(path)) is null)
            {
                root.Add(CreateFileNode(new FileInfo(path), root));
            }
        }
        return root;
    }

    private static void AddDirectoryContent(DirectoryNode node, string directory, CancellationToken ct)
    {
        IEnumerable<FileSystemInfo> children;
        try
        {
            children = new DirectoryInfo(directory).EnumerateFileSystemInfos();
        }
        catch (UnauthorizedAccessException)
        {
            return; // недоступний каталог лишається порожнім вузлом
        }

        foreach (var info in children)
        {
            ct.ThrowIfCancellationRequested();
            // Посилання (junction/symlink) не розкриваємо, щоб уникнути циклів і виходу за межі вибраної папки.
            if (info.LinkTarget is not null) continue;

            switch (info)
            {
                case DirectoryInfo d:
                    var child = node.Add(new DirectoryNode(d.Name, node) { SourcePath = d.FullName, Modified = d.LastWriteTime });
                    AddDirectoryContent(child, d.FullName, ct);
                    break;
                case FileInfo f:
                    node.Add(CreateFileNode(f, node));
                    break;
            }
        }
    }

    private static FileNode CreateFileNode(FileInfo file, DirectoryNode parent) => new(file.Name, parent)
    {
        SourcePath = file.FullName,
        Size = file.Length,
        Modified = file.LastWriteTime,
        IsReadable = CanRead(file.FullName)
    };

    private static bool CanRead(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
