using Archiver.Domain.Archives;

namespace Archiver.Infrastructure.Formats.Common;

/// <summary>
/// Рахує оброблені байти й надсилає відсоток не частіше ніж раз на 100 мс,
/// щоб не завантажувати потік інтерфейсу тисячами повідомлень.
/// </summary>
internal sealed class ProgressTracker
{
    private static readonly long ReportIntervalTicks = TimeSpan.FromMilliseconds(100).Ticks;

    private readonly IProgress<OperationProgress>? _progress;
    private readonly long _total;
    private long _done;
    private long _lastReport;

    public ProgressTracker(IProgress<OperationProgress>? progress, long totalBytes)
    {
        _progress = progress;
        _total = Math.Max(1, totalBytes);
    }

    public string? CurrentItem { get; set; }

    public void Add(long bytes)
    {
        _done += bytes;
        var now = DateTime.UtcNow.Ticks;
        if (now - _lastReport < ReportIntervalTicks) return;
        _lastReport = now;
        _progress?.Report(new OperationProgress(Math.Min(100, _done * 100.0 / _total), CurrentItem));
    }

    public void Complete() => _progress?.Report(new OperationProgress(100, null));

    public const int BufferSize = 128 * 1024;

    /// <summary>Копіювання потоку з урахуванням прогресу та скасування.</summary>
    public void Copy(Stream source, Stream destination, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            destination.Write(buffer, 0, read);
            Add(read);
        }
    }
}

/// <summary>Обгортка потоку читання, що звітує про прочитані байти (для TarWriter).</summary>
internal sealed class ProgressReadStream : Stream
{
    private readonly Stream _inner;
    private readonly ProgressTracker _tracker;
    private readonly CancellationToken _ct;

    public ProgressReadStream(Stream inner, ProgressTracker tracker, CancellationToken ct)
    {
        _inner = inner;
        _tracker = tracker;
        _ct = ct;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        _ct.ThrowIfCancellationRequested();
        var read = _inner.Read(buffer, offset, count);
        _tracker.Add(read);
        return read;
    }

    public override int Read(Span<byte> buffer)
    {
        _ct.ThrowIfCancellationRequested();
        var read = _inner.Read(buffer);
        _tracker.Add(read);
        return read;
    }

    public override bool CanRead => true;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}
