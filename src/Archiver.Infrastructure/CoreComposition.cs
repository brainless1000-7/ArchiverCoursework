using Archiver.Application.Abstractions;
using Archiver.Application.Checksums;
using Archiver.Application.Compression;
using Archiver.Application.Facade;
using Archiver.Application.Formats;
using Archiver.Application.Settings;
using Archiver.Application.Volumes;
using Archiver.Infrastructure.FileSystem;
using Archiver.Infrastructure.Formats.Ace;
using Archiver.Infrastructure.Formats.Rar;
using Archiver.Infrastructure.Formats.TarGz;
using Archiver.Infrastructure.Formats.Zip;
using Archiver.Infrastructure.Hashing;
using Archiver.Infrastructure.Network;
using Archiver.Infrastructure.Processes;

namespace Archiver.Infrastructure;

/// <summary>
/// Складання ядра з конкретних реалізацій. Тут — єдине місце, де перелічено
/// підтримувані формати та алгоритми: новий формат реєструється одним рядком.
/// </summary>
public static class CoreComposition
{
    public static ArchiveHandlerProvider CreateHandlerProvider(AppSettings settings, IProcessRunner? runner = null)
    {
        runner ??= new ProcessRunner();
        return new ArchiveHandlerProvider(new ArchiveHandlerCreator[]
        {
            new ZipHandlerCreator(),
            new TarGzHandlerCreator(),
            new RarHandlerCreator(settings.RarExecutablePath, runner),
            new AceHandlerCreator(settings.UnAceExecutablePath, runner)
        });
    }

    public static ChecksumService CreateChecksumService() =>
        new(new IChecksumAlgorithm[] { new Crc32Algorithm(), new Md5Algorithm(), new Sha256Algorithm() });

    public static PeerNode CreatePeerNode(AppSettings settings) => new(new PeerNodeOptions
    {
        NodeName = settings.NodeName,
        Port = settings.PeerPort,
        DiscoveryPort = settings.DiscoveryPort,
        IncomingDirectory = AppSettings.Expand(settings.IncomingDirectory),
        MaxIncomingBytes = settings.MaxIncomingFileSizeMb * 1024 * 1024
    });

    public static ArchiverFacade CreateFacade(
        AppSettings settings,
        IOperationHistoryRepository history,
        IMetadataRepository metadata,
        IPeerRepository peers,
        IPeerNetwork? network,
        IProcessRunner? runner = null)
    {
        var checksums = CreateChecksumService();
        return new ArchiverFacade(
            CreateHandlerProvider(settings, runner),
            CompressionStrategyCatalog.CreateDefault(),
            checksums,
            new VolumeService(checksums),
            new FileSystemSourceScanner(),
            history,
            metadata,
            peers,
            network);
    }
}
