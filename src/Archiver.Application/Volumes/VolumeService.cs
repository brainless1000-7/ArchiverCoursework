using System.Text;
using System.Text.RegularExpressions;
using Archiver.Application.Checksums;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;

namespace Archiver.Application.Volumes;

/// <summary>
/// Розбиття файлу архіву на томи фіксованого розміру (name.001, name.002 …) і зворотне
/// збирання (FR-05). Підходить для будь-якого формату, бо працює з байтами файлу.
/// Поруч із томами записується маніфест name.sha256 з хешами кожного тому та
/// вихідного файлу, тому під час збирання пошкоджений чи підмінений том буде виявлено.
/// </summary>
public sealed partial class VolumeService
{
    public const string ManifestAlgorithm = "SHA-256";
    private const int BufferSize = 1 << 20;

    private readonly ChecksumService _checksums;

    public VolumeService(ChecksumService checksums) => _checksums = checksums;

    [GeneratedRegex(@"\.(\d{3,})$")]
    private static partial Regex PartSuffix();

    public static bool IsVolumePart(string path) => PartSuffix().IsMatch(path);

    public static string ManifestPathFor(string originalPath) => originalPath + ".sha256";

    public async Task<IReadOnlyList<string>> SplitAsync(string filePath, long volumeSize,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        if (volumeSize < 1024)
            throw new ArchiveException("Розмір тому має бути не меншим за 1 КБ.");

        var info = new FileInfo(filePath);
        if (!info.Exists) throw new ArchiveException($"Файл «{filePath}» не знайдено.");

        var partCount = (int)Math.Max(1, (info.Length + volumeSize - 1) / volumeSize);
        var digits = Math.Max(3, partCount.ToString().Length);
        var parts = new List<string>(partCount);

        try
        {
            await using var input = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = new byte[BufferSize];
            long written = 0;

            for (var index = 1; index <= partCount; index++)
            {
                var partPath = $"{filePath}.{index.ToString().PadLeft(digits, '0')}";
                parts.Add(partPath);
                await using var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None,
                    BufferSize, FileOptions.Asynchronous);

                long remaining = Math.Min(volumeSize, info.Length - written);
                while (remaining > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct)
                        .ConfigureAwait(false);
                    if (read == 0) throw new EndOfStreamException();
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    remaining -= read;
                    written += read;
                    progress?.Report(new OperationProgress(written * 90.0 / Math.Max(1, info.Length), Path.GetFileName(partPath)));
                }
            }

            await WriteManifestAsync(filePath, parts, progress, ct).ConfigureAwait(false);
            progress?.Report(new OperationProgress(100, null));
            return parts;
        }
        catch
        {
            // Відкат: незавершений набір томів не має лишатися на диску (альтернативний потік 7а).
            foreach (var part in parts) TryDelete(part);
            TryDelete(ManifestPathFor(filePath));
            throw;
        }
    }

    public async Task<string> MergeAsync(string firstPartPath, string? outputPath,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var match = PartSuffix().Match(firstPartPath);
        if (!match.Success)
            throw new ArchiveException("Оберіть перший том (файл із розширенням .001).");

        var basePath = firstPartPath[..match.Index];
        var digits = match.Groups[1].Value.Length;
        var parts = new List<string>();
        for (var i = 1; ; i++)
        {
            var candidate = $"{basePath}.{i.ToString().PadLeft(digits, '0')}";
            if (!File.Exists(candidate)) break;
            parts.Add(candidate);
        }
        if (parts.Count == 0) throw new ArchiveException("Томи не знайдено.");

        var manifest = ReadManifest(ManifestPathFor(basePath));
        if (manifest.Count > 0)
        {
            for (var i = 0; i < parts.Count; i++)
            {
                var name = Path.GetFileName(parts[i]);
                if (!manifest.TryGetValue(name, out var expected)) continue;
                var actual = await _checksums.ComputeFileAsync(parts[i], ManifestAlgorithm, null, ct).ConfigureAwait(false);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                    throw new ArchiveException($"Том «{name}» пошкоджено: контрольна сума не збігається з маніфестом.");
                progress?.Report(new OperationProgress((i + 1) * 40.0 / parts.Count, name));
            }
        }

        var target = outputPath ?? basePath;
        var temp = target + ".merging";
        try
        {
            long total = parts.Sum(p => new FileInfo(p).Length), done = 0;
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                             BufferSize, FileOptions.Asynchronous))
            {
                var buffer = new byte[BufferSize];
                foreach (var part in parts)
                {
                    await using var input = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read,
                        BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    int read;
                    while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        done += read;
                        progress?.Report(new OperationProgress(40 + done * 60.0 / Math.Max(1, total), Path.GetFileName(part)));
                    }
                }
            }

            if (manifest.TryGetValue(Path.GetFileName(basePath), out var expectedWhole))
            {
                var actualWhole = await _checksums.ComputeFileAsync(temp, ManifestAlgorithm, null, ct).ConfigureAwait(false);
                if (!string.Equals(expectedWhole, actualWhole, StringComparison.OrdinalIgnoreCase))
                    throw new ArchiveException("Зібраний файл не збігається з вихідним: контрольна сума відрізняється.");
            }

            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private async Task WriteManifestAsync(string originalPath, IReadOnlyList<string> parts,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var whole = await _checksums.ComputeFileAsync(originalPath, ManifestAlgorithm, null, ct).ConfigureAwait(false);
        sb.Append(whole).Append(" *").AppendLine(Path.GetFileName(originalPath));
        for (var i = 0; i < parts.Count; i++)
        {
            var hash = await _checksums.ComputeFileAsync(parts[i], ManifestAlgorithm, null, ct).ConfigureAwait(false);
            sb.Append(hash).Append(" *").AppendLine(Path.GetFileName(parts[i]));
            progress?.Report(new OperationProgress(90 + (i + 1) * 10.0 / parts.Count, Path.GetFileName(parts[i])));
        }
        await File.WriteAllTextAsync(ManifestPathFor(originalPath), sb.ToString(), Encoding.UTF8, ct).ConfigureAwait(false);
    }

    private static Dictionary<string, string> ReadManifest(string manifestPath)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(manifestPath)) return result;
        foreach (var line in File.ReadLines(manifestPath))
        {
            var separator = line.IndexOf(" *", StringComparison.Ordinal);
            if (separator <= 0) continue;
            result[line[(separator + 2)..].Trim()] = line[..separator].Trim();
        }
        return result;
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
