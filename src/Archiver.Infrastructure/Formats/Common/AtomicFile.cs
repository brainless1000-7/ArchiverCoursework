namespace Archiver.Infrastructure.Formats.Common;

/// <summary>
/// Зміна файлу через тимчасову копію (NFR-02): результат пишеться у тимчасовий файл
/// у тому ж каталозі, і лише після успішного завершення замінює оригінал однією
/// операцією перейменування. Якщо операція впала чи її скасовано, оригінал не змінюється.
/// </summary>
internal static class AtomicFile
{
    public static string TempPathFor(string targetPath)
    {
        var full = Path.GetFullPath(targetPath);
        return Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Guid.NewGuid():N}.tmp");
    }

    public static async Task WriteAsync(string targetPath, Func<string, Task> writeToTemp)
    {
        var temp = TempPathFor(targetPath);
        try
        {
            await writeToTemp(temp).ConfigureAwait(false);
            File.Move(temp, targetPath, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    public static Task WriteAsync(string targetPath, Action<string> writeToTemp) =>
        WriteAsync(targetPath, temp =>
        {
            writeToTemp(temp);
            return Task.CompletedTask;
        });

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            else if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
