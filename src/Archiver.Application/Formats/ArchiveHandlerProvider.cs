using Archiver.Application.Abstractions;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;

namespace Archiver.Application.Formats;

/// <summary>
/// Реєстр творців обробників. Визначає формат файлу спершу за сигнатурою
/// (вона надійніша за розширення), а потім за розширенням.
/// Обробники не мають стану, тому створюються один раз для кожного формату.
/// </summary>
public sealed class ArchiveHandlerProvider
{
    private const int HeaderLength = 32;

    private readonly IReadOnlyList<ArchiveHandlerCreator> _creators;
    private readonly Dictionary<ArchiveFormat, Lazy<IArchiveHandler>> _handlers;

    public ArchiveHandlerProvider(IEnumerable<ArchiveHandlerCreator> creators)
    {
        _creators = creators.ToList();
        _handlers = _creators.ToDictionary(
            c => c.Format,
            c => new Lazy<IArchiveHandler>(c.CreateHandler, LazyThreadSafetyMode.ExecutionAndPublication));
    }

    public IReadOnlyList<ArchiveFormat> SupportedFormats => _creators.Select(c => c.Format).ToList();

    public IArchiveHandler GetHandler(ArchiveFormat format) =>
        _handlers.TryGetValue(format, out var lazy)
            ? lazy.Value
            : throw new ArchiveException($"Формат {format.DisplayName()} не зареєстровано.");

    public ArchiveFormat? DetectFormat(string path)
    {
        if (File.Exists(path))
        {
            Span<byte> header = stackalloc byte[HeaderLength];
            int read;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                read = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);

            foreach (var creator in _creators)
                if (creator.MatchesSignature(header[..read]))
                    return creator.Format;
        }

        return _creators.FirstOrDefault(c => c.MatchesExtension(path))?.Format;
    }

    public IArchiveHandler GetHandlerForFile(string path) =>
        DetectFormat(path) is { } format
            ? GetHandler(format)
            : throw new UnknownArchiveFormatException(path);
}
