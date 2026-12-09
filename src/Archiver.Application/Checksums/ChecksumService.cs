using Archiver.Application.Abstractions;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;

namespace Archiver.Application.Checksums;

public sealed record ChecksumVerification(string Algorithm, string Expected, string Actual)
{
    public bool Matches => string.Equals(Normalize(Expected), Normalize(Actual), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string hash) => hash.Trim().Replace(" ", "").Replace("-", "");
}

/// <summary>
/// Обчислення і перевірка контрольних сум файлів (FR-07). Алгоритм обирає користувач,
/// сервіс лише делегує обчислення відповідній реалізації <see cref="IChecksumAlgorithm"/>.
/// </summary>
public sealed class ChecksumService
{
    private const int BufferSize = 1 << 20;
    private readonly Dictionary<string, IChecksumAlgorithm> _algorithms;

    public ChecksumService(IEnumerable<IChecksumAlgorithm> algorithms)
    {
        _algorithms = algorithms.ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<string> AlgorithmNames => _algorithms.Keys.ToList();

    public IChecksumAlgorithm GetAlgorithm(string name) =>
        _algorithms.TryGetValue(name, out var algorithm)
            ? algorithm
            : throw new ArchiveException($"Невідомий алгоритм контрольної суми «{name}».");

    public async Task<string> ComputeFileAsync(string path, string algorithmName,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var algorithm = GetAlgorithm(algorithmName);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);

        var total = Math.Max(1, stream.Length);
        var bytesProgress = progress is null
            ? null
            : new InlineProgress<long>(done => progress.Report(new OperationProgress(done * 100.0 / total, Path.GetFileName(path))));

        return await algorithm.ComputeAsync(stream, bytesProgress, ct).ConfigureAwait(false);
    }

    public async Task<ChecksumVerification> VerifyFileAsync(string path, string algorithmName, string expected,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var actual = await ComputeFileAsync(path, algorithmName, progress, ct).ConfigureAwait(false);
        return new ChecksumVerification(algorithmName, expected.Trim(), actual);
    }

    /// <summary>Визначає ймовірний алгоритм за довжиною хешу.</summary>
    public static string? GuessAlgorithm(string hash) => hash.Trim().Length switch
    {
        8 => "CRC32",
        32 => "MD5",
        64 => "SHA-256",
        _ => null
    };

    /// <summary>
    /// Читає еталонне значення із супровідного файлу у форматі утиліт sha256sum/md5sum
    /// («хеш *ім'я» або «хеш  ім'я») чи з файлу, де записано лише хеш.
    /// </summary>
    public static string? ReadExpectedFromFile(string checksumFilePath, string targetFileName)
    {
        foreach (var rawLine in File.ReadLines(checksumFilePath))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';')) continue;

            var spaceIndex = line.IndexOfAny(new[] { ' ', '\t' });
            if (spaceIndex < 0) return line; // файл містить лише хеш

            var hash = line[..spaceIndex];
            var name = line[spaceIndex..].Trim().TrimStart('*');
            if (string.Equals(Path.GetFileName(name), targetFileName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }
        return null;
    }

    /// <summary>Progress&lt;T&gt; без перемикання контексту: проміжні значення лише перераховуються.</summary>
    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
