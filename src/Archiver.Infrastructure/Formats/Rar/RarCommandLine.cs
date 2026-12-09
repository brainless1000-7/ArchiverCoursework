using System.Globalization;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Infrastructure.Processes;

namespace Archiver.Infrastructure.Formats.Rar;

/// <summary>
/// Інтерфейс консольної утиліти RAR (rar.exe з комплекту WinRAR) у тому вигляді,
/// у якому його надає сама утиліта: команди a, d, x, t, vt, c, cw і коди завершення.
/// Цей клас є адаптованим об'єктом (Adaptee) для <see cref="RarArchiveAdapter"/>.
/// Створювати й змінювати RAR-архіви можна лише ліцензованою утилітою RAR,
/// бо алгоритм пакування RAR закритий.
/// </summary>
public sealed class RarCommandLine
{
    /// <summary>Коди завершення RAR (rar.txt, розділ «Exit values»).</summary>
    public const int Success = 0, Warning = 1, FatalError = 2, CrcError = 3, NoFiles = 10, UserBreak = 255;

    private readonly IProcessRunner _runner;
    private readonly string? _executable;

    public RarCommandLine(string? configuredPath, IProcessRunner runner)
    {
        _runner = runner;
        _executable = ExecutableLocator.Find(configuredPath,
            OperatingSystem.IsWindows() ? new[] { "Rar.exe", "rar.exe" } : new[] { "rar" },
            new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinRAR"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "WinRAR")
            });
    }

    /// <summary>Конструктор для тестів: шлях до утиліти задано явно, наявність файлу не перевіряється.</summary>
    internal RarCommandLine(IProcessRunner runner, string executable)
    {
        _runner = runner;
        _executable = executable;
    }

    public bool IsAvailable => _executable is not null;

    // -idq: тихий режим; -y: «так» на всі запитання; -c-: не виводити коментар архіву.
    private static readonly string[] Common = { "-idq", "-y", "-c-" };

    public Task<ProcessResult> AddAsync(string archive, string workingDirectory, IEnumerable<string> relativePaths,
        IEnumerable<string> extraSwitches, CancellationToken ct) =>
        RunAsync(Args("a", Common.Concat(extraSwitches), archive, relativePaths.Select(ToNative)), workingDirectory, ct);

    public Task<ProcessResult> DeleteAsync(string archive, IEnumerable<string> entryPaths, CancellationToken ct) =>
        RunAsync(Args("d", Common, archive, entryPaths.Select(ToNative)), null, ct);

    public Task<ProcessResult> ListTechnicalAsync(string archive, CancellationToken ct) =>
        RunAsync(Args("vt", new[] { "-c-" }, archive, Array.Empty<string>()), null, ct);

    public Task<ProcessResult> ExtractAsync(string archive, string destination, IEnumerable<string>? entryPaths,
        CancellationToken ct)
    {
        var dest = destination.EndsWith(Path.DirectorySeparatorChar) ? destination : destination + Path.DirectorySeparatorChar;
        var files = entryPaths?.Select(ToNative) ?? Array.Empty<string>();
        // -o+: перезаписувати наявні файли без запиту.
        return RunAsync(Args("x", Common.Append("-o+"), archive, files.Append(dest)), null, ct);
    }

    public Task<ProcessResult> TestAsync(string archive, CancellationToken ct) =>
        RunAsync(Args("t", new[] { "-idc", "-idp", "-y", "-c-" }, archive, Array.Empty<string>()), null, ct);

    /// <summary>Записує коментар з файлу в кодуванні UTF-16 (-scuc).</summary>
    public Task<ProcessResult> SetCommentAsync(string archive, string commentFile, CancellationToken ct) =>
        RunAsync(Args("c", new[] { "-idq", "-y", "-scuc", "-z" + commentFile }, archive, Array.Empty<string>()), null, ct);

    public Task<ProcessResult> WriteCommentToFileAsync(string archive, string outputFile, CancellationToken ct) =>
        RunAsync(Args("cw", new[] { "-idq", "-y", "-scuc" }, archive, new[] { outputFile }), null, ct);

    private async Task<ProcessResult> RunAsync(IReadOnlyList<string> args, string? workingDirectory, CancellationToken ct)
    {
        if (_executable is null)
            throw new ExternalToolMissingException("rar",
                "Встановіть WinRAR або вкажіть шлях до Rar.exe у файлі appsettings.json (RarExecutablePath).");
        return await _runner.RunAsync(_executable, args, workingDirectory, ct).ConfigureAwait(false);
    }

    /// <summary>"--" після ключів, щоб імена файлів на «-» не сприймалися як ключі.</summary>
    private static List<string> Args(string command, IEnumerable<string> switches, string archive, IEnumerable<string> rest)
    {
        var list = new List<string> { command };
        list.AddRange(switches);
        list.Add("--");
        list.Add(archive);
        list.AddRange(rest);
        return list;
    }

    private static string ToNative(string entryPath) => entryPath.Replace('/', Path.DirectorySeparatorChar);
}

/// <summary>Розбір технічного лістингу «rar vt» (блоки рядків «Ключ: значення»).</summary>
public static class RarListingParser
{
    public static IReadOnlyList<ArchiveEntryInfo> Parse(string output)
    {
        var result = new List<ArchiveEntryInfo>();
        Dictionary<string, string>? block = null;

        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;

            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (key == "Name")
            {
                Flush(block, result);
                block = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
            if (block is not null && !block.ContainsKey(key)) block[key] = value;
        }
        Flush(block, result);
        return result;
    }

    private static void Flush(Dictionary<string, string>? block, List<ArchiveEntryInfo> result)
    {
        if (block is null || !block.TryGetValue("Name", out var name)) return;
        var type = block.GetValueOrDefault("Type", "File");
        if (!type.StartsWith("File", StringComparison.OrdinalIgnoreCase) &&
            !type.StartsWith("Directory", StringComparison.OrdinalIgnoreCase))
            return; // службові записи (коментар, потоки NTFS)

        var isDir = type.StartsWith("Directory", StringComparison.OrdinalIgnoreCase);
        result.Add(new ArchiveEntryInfo(
            ArchiveEntryInfo.NormalizePath(name),
            isDir,
            ParseLong(block.GetValueOrDefault("Size")),
            block.TryGetValue("Packed size", out var packed) ? ParseLong(packed) : null,
            ParseTime(block.GetValueOrDefault("mtime")),
            block.TryGetValue("CRC32", out var crc) && uint.TryParse(crc, NumberStyles.HexNumber, null, out var c) ? c : null));
    }

    private static long ParseLong(string? value) =>
        long.TryParse(value?.Replace(" ", "").Replace(" ", ""), out var n) ? n : 0;

    private static DateTimeOffset? ParseTime(string? value)
    {
        // Формат: «2026-12-05 12:08:53,201336470» — беремо перші 19 символів.
        if (value is null || value.Length < 19) return null;
        return DateTime.TryParseExact(value[..19], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal, out var dt) ? dt : null;
    }
}
