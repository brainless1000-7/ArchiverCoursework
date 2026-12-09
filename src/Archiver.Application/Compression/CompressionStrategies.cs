using System.IO.Compression;

namespace Archiver.Application.Compression;

/// <summary>
/// Стратегія стиснення: визначає, як стискати окремий запис (ZIP стискає кожен файл
/// окремо), увесь потік (TAR.GZ) та які ключі передати утиліті RAR.
/// Обробники форматів не містять умов на кшталт «якщо рівень = максимальний»,
/// а лише питають у стратегії.
/// </summary>
public interface ICompressionStrategy
{
    string Id { get; }
    string DisplayName { get; }
    string Description { get; }

    CompressionLevel LevelForEntry(string entryPath, long size);
    CompressionLevel StreamLevel { get; }
    IReadOnlyList<string> RarSwitches { get; }
}

public sealed class StoreStrategy : ICompressionStrategy
{
    public string Id => "store";
    public string DisplayName => "Без стиснення";
    public string Description => "Файли лише пакуються в контейнер. Найшвидший режим.";
    public CompressionLevel LevelForEntry(string entryPath, long size) => CompressionLevel.NoCompression;
    public CompressionLevel StreamLevel => CompressionLevel.NoCompression;
    public IReadOnlyList<string> RarSwitches { get; } = new[] { "-m0" };
}

public sealed class FastStrategy : ICompressionStrategy
{
    public string Id => "fast";
    public string DisplayName => "Швидке";
    public string Description => "Мінімальний час пакування ціною більшого розміру архіву.";
    public CompressionLevel LevelForEntry(string entryPath, long size) => CompressionLevel.Fastest;
    public CompressionLevel StreamLevel => CompressionLevel.Fastest;
    public IReadOnlyList<string> RarSwitches { get; } = new[] { "-m1" };
}

public sealed class MaximumStrategy : ICompressionStrategy
{
    public string Id => "max";
    public string DisplayName => "Максимальне";
    public string Description => "Найменший розмір архіву, найдовше пакування.";
    public CompressionLevel LevelForEntry(string entryPath, long size) => CompressionLevel.SmallestSize;
    public CompressionLevel StreamLevel => CompressionLevel.SmallestSize;
    public IReadOnlyList<string> RarSwitches { get; } = new[] { "-m5" };
}

/// <summary>
/// Адаптивна стратегія: уже стиснені файли (зображення, відео, архіви, документи Office)
/// зберігаються без повторного стиснення, решта стискається звичайним рівнем.
/// Повторне стиснення JPEG чи MP4 майже не зменшує розмір, але забирає час процесора.
/// </summary>
public sealed class AdaptiveStrategy : ICompressionStrategy
{
    private static readonly HashSet<string> AlreadyCompressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".avif",
        ".mp3", ".aac", ".ogg", ".opus", ".flac", ".m4a",
        ".mp4", ".mkv", ".avi", ".mov", ".webm",
        ".zip", ".rar", ".7z", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".ace", ".cab",
        ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".epub", ".jar", ".apk", ".pdf"
    };

    /// <summary>Файли, менші за цей поріг, стискати немає сенсу: службові дані з'їдять виграш.</summary>
    private const long TinyFileThreshold = 64;

    public string Id => "adaptive";
    public string DisplayName => "Адаптивне (рекомендовано)";
    public string Description => "Не стискає повторно JPEG, MP4, ZIP тощо; решту стискає звичайним рівнем.";

    public CompressionLevel LevelForEntry(string entryPath, long size) =>
        size < TinyFileThreshold || AlreadyCompressed.Contains(Path.GetExtension(entryPath))
            ? CompressionLevel.NoCompression
            : CompressionLevel.Optimal;

    public CompressionLevel StreamLevel => CompressionLevel.Optimal;

    // "-ms" без списку — зберігати без стиснення типові вже стиснені файли (вбудований список RAR).
    public IReadOnlyList<string> RarSwitches { get; } = new[] { "-m3", "-ms" };

    public static bool IsAlreadyCompressed(string path) => AlreadyCompressed.Contains(Path.GetExtension(path));
}

/// <summary>Перелік доступних стратегій для вікна створення архіву.</summary>
public sealed class CompressionStrategyCatalog
{
    private readonly Dictionary<string, ICompressionStrategy> _byId;

    public CompressionStrategyCatalog(IEnumerable<ICompressionStrategy> strategies)
    {
        All = strategies.ToList();
        _byId = All.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
    }

    public static CompressionStrategyCatalog CreateDefault() => new(new ICompressionStrategy[]
    {
        new AdaptiveStrategy(), new StoreStrategy(), new FastStrategy(), new MaximumStrategy()
    });

    public IReadOnlyList<ICompressionStrategy> All { get; }

    public ICompressionStrategy Default => All[0];

    public ICompressionStrategy Get(string? id) =>
        id is not null && _byId.TryGetValue(id, out var s) ? s : Default;
}
