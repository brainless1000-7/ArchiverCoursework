using System.Globalization;
using System.Text.RegularExpressions;
using Archiver.Application.Abstractions;
using Archiver.Application.Compression;
using Archiver.Application.Formats;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.Security;
using Archiver.Infrastructure.Formats.Common;
using Archiver.Infrastructure.Processes;

namespace Archiver.Infrastructure.Formats.Ace;

/// <summary>
/// Інтерфейс утиліти UnACE (команди l, v, t, x та ключ -y). Адаптований об'єкт для
/// <see cref="AceArchiveAdapter"/>. Створювати ACE-архіви може лише пропрієтарний WinACE,
/// розробку якого припинено, тому формат підтримується тільки для читання.
/// </summary>
public sealed class UnAceCommandLine
{
    private readonly IProcessRunner _runner;
    private readonly string? _executable;

    public UnAceCommandLine(string? configuredPath, IProcessRunner runner)
    {
        _runner = runner;
        _executable = ExecutableLocator.Find(configuredPath,
            OperatingSystem.IsWindows() ? new[] { "unace.exe", "UnAce.exe" } : new[] { "unace" },
            Array.Empty<string>());
    }

    internal UnAceCommandLine(IProcessRunner runner, string executable)
    {
        _runner = runner;
        _executable = executable;
    }

    public bool IsAvailable => _executable is not null;

    public Task<ProcessResult> ListVerboseAsync(string archive, CancellationToken ct) =>
        RunAsync(new[] { "v", "-y", Path.GetFullPath(archive) }, null, ct);

    public Task<ProcessResult> TestAsync(string archive, CancellationToken ct) =>
        RunAsync(new[] { "t", "-y", Path.GetFullPath(archive) }, null, ct);

    /// <summary>UnACE розпаковує в поточний каталог, тому каталог призначення задається як робочий.</summary>
    public Task<ProcessResult> ExtractAllAsync(string archive, string destination, CancellationToken ct) =>
        RunAsync(new[] { "x", "-y", Path.GetFullPath(archive) }, destination, ct);

    private Task<ProcessResult> RunAsync(IReadOnlyList<string> args, string? workingDirectory, CancellationToken ct)
    {
        if (_executable is null)
            throw new ExternalToolMissingException("unace",
                "Покладіть unace.exe поруч із застосунком або вкажіть шлях у appsettings.json (UnAceExecutablePath).");
        return _runner.RunAsync(_executable, args, workingDirectory, ct);
    }
}

/// <summary>Адаптер UnACE до контракту <see cref="IArchiveHandler"/> (лише читання).</summary>
public sealed partial class AceArchiveAdapter : IArchiveHandler
{
    private readonly UnAceCommandLine _unace;

    public AceArchiveAdapter(UnAceCommandLine unace) => _unace = unace;

    public ArchiveFormat Format => ArchiveFormat.Ace;

    public ArchiveCapabilities Capabilities => _unace.IsAvailable ? ArchiveCapabilities.ReadOnly : ArchiveCapabilities.None;

    public async Task<IReadOnlyList<ArchiveEntryInfo>> ListAsync(string archivePath, CancellationToken ct = default)
    {
        var result = await _unace.ListVerboseAsync(archivePath, ct).ConfigureAwait(false);
        if (result.ExitCode != 0 && !result.StandardOutput.Contains('|'))
            throw new ArchiveException($"UnACE не зміг прочитати «{Path.GetFileName(archivePath)}»: {result.CombinedOutput.Trim()}");
        return ParseListing(result.StandardOutput);
    }

    public Task CreateAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct) => NotSupported(ArchiveCapabilities.Create);

    public Task AddAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct) => NotSupported(ArchiveCapabilities.Modify);

    public Task RemoveAsync(string archivePath, IReadOnlyCollection<string> entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct) => NotSupported(ArchiveCapabilities.Modify);

    public async Task ExtractAsync(string archivePath, string destinationDirectory, IReadOnlyCollection<string>? entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        // UnACE не вміє розпаковувати вибрані файли, тому розпаковуємо в ізольований тимчасовий
        // каталог і переносимо потрібні файли, повторно перевіряючи кожен шлях.
        var sandbox = Path.Combine(destinationDirectory, $".ace-{Guid.NewGuid():N}");
        Directory.CreateDirectory(sandbox);
        try
        {
            var result = await _unace.ExtractAllAsync(archivePath, sandbox, ct).ConfigureAwait(false);
            if (result.ExitCode != 0)
                throw new ArchiveException($"UnACE завершився з помилкою: {result.CombinedOutput.Trim()}");

            var files = Directory.EnumerateFiles(sandbox, "*", SearchOption.AllDirectories).ToList();
            for (var i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(sandbox, files[i]).Replace('\\', '/');
                if (entryPaths is not null && !entryPaths.Contains(relative)) continue;

                var target = PathGuard.ResolveSafeDestination(destinationDirectory, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(files[i], target, overwrite: true);
                progress?.Report(new OperationProgress((i + 1) * 100.0 / files.Count, relative));
            }
        }
        finally
        {
            AtomicFile.TryDelete(sandbox);
        }
    }

    public async Task<IntegrityReport> TestAsync(string archivePath, IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var result = await _unace.TestAsync(archivePath, ct).ConfigureAwait(false);
        progress?.Report(new OperationProgress(100, null));

        var output = result.CombinedOutput;
        if (output.Contains("Invalid archive file", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("Error while opening archive", StringComparison.OrdinalIgnoreCase))
            return IntegrityReport.Fatal(archivePath, "Заголовок ACE-архіву пошкоджено або файл не є ACE-архівом.");

        var corrupted = new List<CorruptedEntry>();
        var checkedCount = 0;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.EndsWith("CRC OK", StringComparison.OrdinalIgnoreCase)) checkedCount++;
            var marker = line.IndexOf("CRC-check error", StringComparison.OrdinalIgnoreCase);
            if (marker > 0)
            {
                checkedCount++;
                var name = line[..marker].Trim();
                foreach (var prefix in new[] { "Testing", "Extracting" })
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) name = name[prefix.Length..].Trim();
                corrupted.Add(new CorruptedEntry(name, "Помилка контрольної суми (CRC)"));
            }
        }
        if (corrupted.Count == 0 && result.ExitCode != 0)
            corrupted.Add(new CorruptedEntry("(архів)", $"UnACE повідомив про помилку: {output.Trim()}"));

        return new IntegrityReport(archivePath, checkedCount, corrupted, null);
    }

    public Task<string?> ReadCommentAsync(string archivePath, CancellationToken ct) => Task.FromResult<string?>(null);

    public Task WriteCommentAsync(string archivePath, string? comment, CancellationToken ct) =>
        NotSupported(ArchiveCapabilities.Comment);

    // Рядок лістингу UnACE: «dd.mm.yy|hh:mm|  <стиснуто>|<розмір>|<ratio>%|<ім'я>»
    // (формат рядка взято з утиліти: %02u.%02u.%02u|%02u:%02u|%c%c%9lu|%9lu|%4u%%|%c%s).
    [GeneratedRegex(@"^(\d{2})\.(\d{2})\.(\d{2})\|(\d{2}):(\d{2})\|..\s*(\d+)\|\s*(\d+)\|\s*\d+%\|.(.+)$")]
    private static partial Regex ListingLine();

    internal static IReadOnlyList<ArchiveEntryInfo> ParseListing(string output)
    {
        var result = new List<ArchiveEntryInfo>();
        foreach (var raw in output.Split('\n'))
        {
            var match = ListingLine().Match(raw.TrimEnd('\r'));
            if (!match.Success) continue;

            var g = match.Groups;
            DateTimeOffset? modified = null;
            if (DateTime.TryParseExact($"{g[1].Value}.{g[2].Value}.{g[3].Value} {g[4].Value}:{g[5].Value}",
                    "dd.MM.yy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                modified = dt;

            var name = g[8].Value.Trim();
            result.Add(new ArchiveEntryInfo(ArchiveEntryInfo.NormalizePath(name), name.EndsWith('/') || name.EndsWith('\\'),
                long.Parse(g[7].Value), long.Parse(g[6].Value), modified, null));
        }
        return result;
    }

    private Task NotSupported(ArchiveCapabilities capability) =>
        Task.FromException(new CapabilityNotSupportedException(Format, capability));
}

public sealed class AceHandlerCreator : ArchiveHandlerCreator
{
    private readonly string? _unacePath;
    private readonly IProcessRunner _runner;

    public AceHandlerCreator(string? unacePath, IProcessRunner runner)
    {
        _unacePath = unacePath;
        _runner = runner;
    }

    public override ArchiveFormat Format => ArchiveFormat.Ace;
    public override IReadOnlyList<string> Extensions { get; } = new[] { ".ace" };
    protected override IReadOnlyList<byte[]> Signatures { get; } = new[] { "**ACE**"u8.ToArray() };
    protected override int SignatureOffset => 7;

    public override IArchiveHandler CreateHandler() => new AceArchiveAdapter(new UnAceCommandLine(_unacePath, _runner));
}
