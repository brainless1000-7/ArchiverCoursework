using System.Buffers;
using System.Security.Cryptography;
using Archiver.Application.Abstractions;

namespace Archiver.Infrastructure.Hashing;

/// <summary>CRC-32 (IEEE 802.3, поліном 0xEDB88320) — та сама сума, що зберігається в записах ZIP.</summary>
public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    /// <summary>Продовжує обчислення: передайте попереднє значення (для початку — 0).</summary>
    public static uint Append(uint crc, ReadOnlySpan<byte> data)
    {
        var c = ~crc;
        foreach (var b in data)
            c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return ~c;
    }

    public static uint Compute(ReadOnlySpan<byte> data) => Append(0, data);
}

internal static class StreamHashing
{
    public const int BufferSize = 1 << 20;

    public static async Task HashAsync(Stream stream, Action<ReadOnlySpan<byte>> append,
        IProgress<long>? progress, CancellationToken ct)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
            {
                append(buffer.AsSpan(0, read));
                total += read;
                progress?.Report(total);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

public sealed class Crc32Algorithm : IChecksumAlgorithm
{
    public string Name => "CRC32";

    public async Task<string> ComputeAsync(Stream stream, IProgress<long>? bytesProcessed, CancellationToken ct)
    {
        uint crc = 0;
        await StreamHashing.HashAsync(stream, span => crc = Crc32.Append(crc, span), bytesProcessed, ct)
            .ConfigureAwait(false);
        return crc.ToString("x8");
    }
}

/// <summary>Спільна реалізація для алгоритмів з <see cref="IncrementalHash"/>.</summary>
public abstract class IncrementalHashAlgorithm : IChecksumAlgorithm
{
    private readonly HashAlgorithmName _algorithm;

    protected IncrementalHashAlgorithm(HashAlgorithmName algorithm) => _algorithm = algorithm;

    public abstract string Name { get; }

    public async Task<string> ComputeAsync(Stream stream, IProgress<long>? bytesProcessed, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(_algorithm);
        await StreamHashing.HashAsync(stream, hash.AppendData, bytesProcessed, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

public sealed class Md5Algorithm() : IncrementalHashAlgorithm(HashAlgorithmName.MD5)
{
    public override string Name => "MD5";
}

public sealed class Sha256Algorithm() : IncrementalHashAlgorithm(HashAlgorithmName.SHA256)
{
    public override string Name => "SHA-256";
}
