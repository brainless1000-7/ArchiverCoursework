using Archiver.Domain.Errors;

namespace Archiver.Domain.Security;

/// <summary>Правила безпечного формування шляхів під час розпакування.</summary>
public static class PathGuard
{
    private static readonly char[] Separators = { '/', '\\' };

    /// <summary>
    /// true, якщо шлях запису відносний і не містить сегментів «..», імен дисків
    /// чи альтернативних потоків NTFS («file.txt:stream»).
    /// </summary>
    public static bool IsSafeRelativePath(string entryPath)
    {
        if (string.IsNullOrWhiteSpace(entryPath)) return false;
        if (entryPath.Contains('\0')) return false;
        if (entryPath.StartsWith('/') || entryPath.StartsWith('\\')) return false;
        if (entryPath.Contains(':')) return false; // «C:\...» та потоки NTFS

        foreach (var segment in entryPath.Split(Separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..") return false;
        }
        return true;
    }

    /// <summary>
    /// Повертає повний шлях призначення для запису, гарантуючи, що він лежить
    /// всередині каталогу <paramref name="destinationRoot"/>. Інакше — виняток.
    /// </summary>
    public static string ResolveSafeDestination(string destinationRoot, string entryPath)
    {
        if (!IsSafeRelativePath(entryPath))
            throw new UnsafeArchiveException(entryPath);

        var root = Path.GetFullPath(destinationRoot);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;

        var relative = entryPath.Replace('/', Path.DirectorySeparatorChar)
                                .Replace('\\', Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, relative));

        // Порівняння з роздільником у кінці кореня відсікає «сусідні» каталоги
        // на кшталт C:\out-evil при корені C:\out.
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!full.StartsWith(root, comparison))
            throw new UnsafeArchiveException(entryPath);

        return full;
    }
}
