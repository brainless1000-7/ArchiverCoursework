using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;
using Archiver.Domain.Network;
using Archiver.Infrastructure.Network;
using Archiver.Tests.Fakes;
using Archiver.Tests.Framework;

namespace Archiver.Tests.Tests;

/// <summary>Однорангова передача архівів між двома вузлами на одному ПК.</summary>
public sealed class PeerTests
{
    private static PeerNode CreateNode(TempDir dir, string name) => new(new PeerNodeOptions
    {
        NodeName = name,
        Port = 0, // вільний порт
        EnableDiscovery = false,
        IncomingDirectory = dir.Combine(name + "-incoming")
    });

    [Test("архів передається між вузлами, отримувач підтверджує SHA-256")]
    public async Task Transfer_VerifiedBySha256()
    {
        using var dir = new TempDir();
        var payload = new byte[2 * 1024 * 1024 + 7];
        new Random(7).NextBytes(payload);
        var file = dir.Combine("send.zip");
        await File.WriteAllBytesAsync(file, payload);

        await using var receiver = CreateNode(dir, "B");
        await using var sender = CreateNode(dir, "A");
        await receiver.StartAsync();
        await sender.StartAsync();

        var received = new TaskCompletionSource<ReceivedArchive>();
        receiver.ArchiveReceived += (_, a) => received.TrySetResult(a);

        var (facade, history, _) = TestFacade.Create(network: sender);
        var target = new PeerInfo { Name = "B", Address = "127.0.0.1", Port = receiver.Port };
        var result = await facade.SendToPeerAsync(file, target, null);

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(result.Success);
        Assert.True(got.ChecksumVerified);
        Assert.Equal(result.Sha256, got.Sha256);
        Assert.Equal("A", got.SenderName);
        Assert.Sequence(payload, await File.ReadAllBytesAsync(got.SavedPath));
        Assert.True(history.Records.Single().Success);
    }

    [Test("файл з невідповідним хешем відхиляється і видаляється")]
    public async Task Transfer_TamperedIsRejected()
    {
        using var dir = new TempDir();
        await using var receiver = CreateNode(dir, "B");
        await receiver.StartAsync();
        var received = new TaskCompletionSource<ReceivedArchive>();
        receiver.ArchiveReceived += (_, a) => received.TrySetResult(a);

        // «Відправник» надсилає дані, хеш яких не відповідає заголовку (імітація пошкодження в дорозі).
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.Port);
        await using var stream = client.GetStream();
        var data = "справжні дані"u8.ToArray();
        var header = JsonSerializer.SerializeToUtf8Bytes(new
        {
            FileName = "../../evil.zip", // заодно перевіряємо очищення імені
            Size = (long)data.Length,
            Sha256 = new string('0', 64),
            SenderName = "X",
            SenderId = Guid.NewGuid()
        });
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, header.Length);
        await stream.WriteAsync(prefix);
        await stream.WriteAsync(header);
        await stream.WriteAsync(data);
        var status = new byte[1];
        await stream.ReadExactlyAsync(status);

        var got = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal((byte)0, status[0], "Отримувач має відповісти «відхилено»");
        Assert.False(got.ChecksumVerified);
        Assert.Equal("evil.zip", Path.GetFileName(got.SavedPath));
        Assert.Equal(0, Directory.GetFiles(dir.Combine("B-incoming")).Length, "Відхилений файл не зберігається");
    }

    [Test("недоступний вузол — зрозуміла помилка без аварійного завершення")]
    public async Task Transfer_UnreachablePeer()
    {
        using var dir = new TempDir();
        var file = dir.File("a.zip", "x");
        await using var sender = CreateNode(dir, "A");
        var result = await sender.SendAsync(file, new PeerInfo { Address = "127.0.0.1", Port = 1 }, null, default);
        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }

    [Test("ім'я файлу від відправника очищується від шляхів і заборонених символів")]
    public void SanitizeFileName()
    {
        Assert.Equal("evil.zip", PeerNode.SanitizeFileName("..\\..\\Windows\\evil.zip"));
        Assert.Equal("received.bin", PeerNode.SanitizeFileName(".."));
        Assert.Equal("a_b.zip", PeerNode.SanitizeFileName("a\0b.zip"));
    }
}
