using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Archiver.Application.Abstractions;
using Archiver.Domain.Archives;
using Archiver.Domain.Network;
using Archiver.Infrastructure.Formats.Common;

namespace Archiver.Infrastructure.Network;

/// <summary>
/// Однорангова (P2P) взаємодія: кожен екземпляр застосунку одночасно є сервером
/// (приймає архіви на TCP-порт) і клієнтом (надсилає архіви іншим вузлам).
/// Центрального сервера немає; вузли локальної мережі знаходять один одного
/// широкомовними UDP-повідомленнями.
///
/// Протокол передавання:
///   1) відправник надсилає 4 байти довжини заголовка та заголовок JSON
///      {FileName, Size, Sha256, SenderName, SenderId};
///   2) відправник надсилає Size байтів файлу;
///   3) отримувач рахує SHA-256 під час прийому і відповідає одним байтом:
///      1 — хеш збігся, файл збережено; 0 — хеш не збігся, файл видалено.
/// </summary>
public sealed class PeerNode : IPeerNetwork
{
    private const byte StatusOk = 1, StatusRejected = 0;
    private const int MaxHeaderBytes = 16 * 1024;
    private const int BufferSize = 256 * 1024;
    private static readonly TimeSpan AnnounceInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PeerTimeout = TimeSpan.FromSeconds(20);

    private readonly PeerNodeOptions _options;
    private readonly ConcurrentDictionary<Guid, PeerInfo> _discovered = new();
    private TcpListener? _listener;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private readonly List<Task> _loops = new();

    public PeerNode(PeerNodeOptions options)
    {
        _options = options;
        NodeId = Guid.NewGuid();
    }

    public Guid NodeId { get; }
    public string NodeName => _options.NodeName;
    public int Port { get; private set; }
    public bool IsRunning => _listener is not null;

    public IReadOnlyList<PeerInfo> DiscoveredPeers =>
        _discovered.Values.Where(p => DateTime.Now - p.LastSeen < PeerTimeout).ToList();

    public event EventHandler<PeerInfo>? PeerDiscovered;
    public event EventHandler<ReceivedArchive>? ArchiveReceived;

    public Task StartAsync(CancellationToken ct = default)
    {
        if (IsRunning) return Task.CompletedTask;
        Directory.CreateDirectory(_options.IncomingDirectory);

        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _listener = new TcpListener(IPAddress.Any, _options.Port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loops.Add(AcceptLoopAsync(_cts.Token));

        if (_options.EnableDiscovery)
        {
            try
            {
                _udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, _options.DiscoveryPort));
                _loops.Add(DiscoveryListenLoopAsync(_cts.Token));
                _loops.Add(AnnounceLoopAsync(_cts.Token));
            }
            catch (SocketException)
            {
                // Порт пошуку зайнятий іншим екземпляром на цьому ж ПК: прийом архівів працює й без пошуку.
                _udp?.Dispose();
                _udp = null;
            }
        }
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;
        await _cts.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        _udp?.Dispose();
        try { await Task.WhenAll(_loops).ConfigureAwait(false); }
        catch (Exception) { /* цикли завершуються винятками скасування */ }
        _loops.Clear();
        _listener = null;
        _udp = null;
        _cts.Dispose();
        _cts = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    // ---------- Надсилання ----------

    public async Task<TransferResult> SendAsync(string filePath, PeerInfo target,
        IProgress<OperationProgress>? progress, CancellationToken ct)
    {
        var info = new FileInfo(filePath);
        if (!info.Exists) return new TransferResult(false, "", 0, "Файл не знайдено.");

        // Хеш рахуємо до передавання: отримувач порівняє його з хешем прийнятих байтів.
        string sha256;
        await using (var hashStream = File.OpenRead(filePath))
            sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(hashStream, ct).ConfigureAwait(false));

        try
        {
            using var client = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await client.ConnectAsync(target.Address, target.Port, timeout.Token).ConfigureAwait(false);
            await using var network = client.GetStream();

            var header = new TransferHeader(info.Name, info.Length, sha256, NodeName, NodeId);
            var headerBytes = JsonSerializer.SerializeToUtf8Bytes(header);
            var lengthPrefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(lengthPrefix, headerBytes.Length);
            await network.WriteAsync(lengthPrefix, ct).ConfigureAwait(false);
            await network.WriteAsync(headerBytes, ct).ConfigureAwait(false);

            var tracker = new ProgressTracker(progress, info.Length) { CurrentItem = info.Name };
            await using (var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, true))
            {
                var buffer = new byte[BufferSize];
                int read;
                while ((read = await file.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await network.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    tracker.Add(read);
                }
            }
            await network.FlushAsync(ct).ConfigureAwait(false);

            var status = new byte[1];
            var got = await network.ReadAsync(status, ct).ConfigureAwait(false);
            tracker.Complete();
            return got == 1 && status[0] == StatusOk
                ? new TransferResult(true, sha256, info.Length, null)
                : new TransferResult(false, sha256, info.Length, "Отримувач відхилив файл: контрольна сума не збіглася.");
        }
        catch (Exception ex) when (ex is SocketException or IOException)
        {
            return new TransferResult(false, sha256, 0, $"Помилка з'єднання з {target.Endpoint}: {ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new TransferResult(false, sha256, 0, $"Вузол {target.Endpoint} не відповідає.");
        }
    }

    // ---------- Приймання ----------

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }

            // Кожне з'єднання обробляється окремо; збій одного прийому не зупиняє вузол (NFR-02).
            _ = Task.Run(() => ReceiveAsync(client, ct), ct);
        }
    }

    internal async Task ReceiveAsync(TcpClient client, CancellationToken ct)
    {
        string? tempPath = null;
        using (client)
        {
            try
            {
                await using var network = client.GetStream();
                var remote = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";

                var lengthPrefix = new byte[4];
                await network.ReadExactlyAsync(lengthPrefix, ct).ConfigureAwait(false);
                var headerLength = BinaryPrimitives.ReadInt32BigEndian(lengthPrefix);
                if (headerLength is <= 0 or > MaxHeaderBytes) return;

                var headerBytes = new byte[headerLength];
                await network.ReadExactlyAsync(headerBytes, ct).ConfigureAwait(false);
                var header = JsonSerializer.Deserialize<TransferHeader>(headerBytes);
                if (header is null || header.Size < 0 || header.Size > _options.MaxIncomingBytes) return;

                // Ім'я файлу береться лише як ім'я: шлях від відправника ігнорується.
                var safeName = SanitizeFileName(header.FileName);
                tempPath = Path.Combine(_options.IncomingDirectory, $".{safeName}.{Guid.NewGuid():N}.part");

                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var file = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, true))
                {
                    var buffer = new byte[BufferSize];
                    var remaining = header.Size;
                    while (remaining > 0)
                    {
                        var read = await network.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), ct)
                            .ConfigureAwait(false);
                        if (read == 0) throw new EndOfStreamException("З'єднання розірвано до завершення передавання.");
                        sha.AppendData(buffer, 0, read);
                        await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        remaining -= read;
                    }
                }

                var actual = Convert.ToHexStringLower(sha.GetHashAndReset());
                var verified = string.Equals(actual, header.Sha256, StringComparison.OrdinalIgnoreCase);
                await network.WriteAsync(new[] { verified ? StatusOk : StatusRejected }, ct).ConfigureAwait(false);

                string savedPath;
                if (verified)
                {
                    savedPath = UniquePath(Path.Combine(_options.IncomingDirectory, safeName));
                    File.Move(tempPath, savedPath);
                    tempPath = null;
                }
                else
                {
                    savedPath = Path.Combine(_options.IncomingDirectory, safeName);
                }

                ArchiveReceived?.Invoke(this, new ReceivedArchive(savedPath, header.SenderName, remote, actual, verified));
            }
            catch (Exception ex) when (ex is IOException or SocketException or JsonException or EndOfStreamException or OperationCanceledException)
            {
                // Обрив з'єднання: незавершений файл видаляється у finally.
            }
            finally
            {
                if (tempPath is not null) AtomicFile.TryDelete(tempPath);
            }
        }
    }

    internal static string SanitizeFileName(string name)
    {
        var fileName = Path.GetFileName(name.Replace('\\', '/').Split('/').Last());
        foreach (var c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');
        return string.IsNullOrWhiteSpace(fileName) || fileName is "." or ".." ? "received.bin" : fileName;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    // ---------- Пошук вузлів ----------

    private async Task AnnounceLoopAsync(CancellationToken ct)
    {
        var message = Encoding.UTF8.GetBytes($"ARCHIVER|1|{NodeId}|{Port}|{NodeName}");
        var broadcast = new IPEndPoint(IPAddress.Broadcast, _options.DiscoveryPort);
        while (!ct.IsCancellationRequested)
        {
            try { await _udp!.SendAsync(message, broadcast, ct).ConfigureAwait(false); }
            catch (Exception) when (!ct.IsCancellationRequested) { /* мережа може бути тимчасово недоступна */ }
            catch (Exception) { return; }

            try { await Task.Delay(AnnounceInterval, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task DiscoveryListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult packet;
            try { packet = await _udp!.ReceiveAsync(ct).ConfigureAwait(false); }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }

            var parts = Encoding.UTF8.GetString(packet.Buffer).Split('|', 5);
            if (parts.Length != 5 || parts[0] != "ARCHIVER" || !Guid.TryParse(parts[2], out var id) || id == NodeId) continue;
            if (!int.TryParse(parts[3], out var port)) continue;

            var isNew = !_discovered.ContainsKey(id);
            var peer = _discovered.AddOrUpdate(id,
                _ => new PeerInfo { NodeId = id },
                (_, existing) => existing);
            peer.Name = parts[4];
            peer.Address = packet.RemoteEndPoint.Address.ToString();
            peer.Port = port;
            peer.LastSeen = DateTime.Now;
            peer.Discovered = true;
            if (isNew) PeerDiscovered?.Invoke(this, peer);
        }
    }

    internal sealed record TransferHeader(string FileName, long Size, string Sha256, string SenderName, Guid SenderId);
}

public sealed class PeerNodeOptions
{
    public string NodeName { get; init; } = Environment.MachineName;
    public int Port { get; init; } = 47800;
    public int DiscoveryPort { get; init; } = 47801;
    public bool EnableDiscovery { get; init; } = true;
    public string IncomingDirectory { get; init; } = Path.Combine(Path.GetTempPath(), "ArchiverIncoming");
    public long MaxIncomingBytes { get; init; } = 4L * 1024 * 1024 * 1024;
}
