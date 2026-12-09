using Archiver.Application.Compression;
using Archiver.Domain.Archives;

namespace Archiver.Application.Abstractions;

/// <summary>
/// Єдиний контракт роботи з архівом конкретного формату. Фасад і інтерфейс
/// користувача працюють лише з цим інтерфейсом і не знають, чи формат
/// обробляється вбудованими засобами .NET, чи зовнішньою утилітою.
/// </summary>
public interface IArchiveHandler
{
    ArchiveFormat Format { get; }

    /// <summary>Фактичні можливості (можуть залежати від наявності зовнішньої утиліти).</summary>
    ArchiveCapabilities Capabilities { get; }

    Task<IReadOnlyList<ArchiveEntryInfo>> ListAsync(string archivePath, CancellationToken ct = default);

    Task CreateAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct);

    Task AddAsync(string archivePath, IReadOnlyList<SourceItem> items, ICompressionStrategy strategy,
        IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <param name="entryPaths">Шляхи файлів і каталогів усередині архіву.</param>
    Task RemoveAsync(string archivePath, IReadOnlyCollection<string> entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct);

    /// <param name="entryPaths">null — розпакувати все; інакше лише перелічені файли.</param>
    Task ExtractAsync(string archivePath, string destinationDirectory, IReadOnlyCollection<string>? entryPaths,
        IProgress<OperationProgress>? progress, CancellationToken ct);

    Task<IntegrityReport> TestAsync(string archivePath, IProgress<OperationProgress>? progress, CancellationToken ct);

    Task<string?> ReadCommentAsync(string archivePath, CancellationToken ct);

    Task WriteCommentAsync(string archivePath, string? comment, CancellationToken ct);
}
