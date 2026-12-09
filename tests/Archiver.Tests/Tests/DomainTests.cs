using Archiver.Application.Checksums;
using Archiver.Application.Compression;
using Archiver.Domain.Archives;
using Archiver.Domain.Errors;
using Archiver.Domain.FileTree;
using Archiver.Domain.FileTree.Visitors;
using Archiver.Domain.Security;
using Archiver.Infrastructure;
using Archiver.Infrastructure.Hashing;
using Archiver.Tests.Framework;
using System.IO.Compression;
using System.Text;

namespace Archiver.Tests.Tests;

public sealed class DomainTests
{
    private static IReadOnlyList<ArchiveEntryInfo> SampleEntries() => new[]
    {
        new ArchiveEntryInfo("docs/a.txt", false, 100, 40, null, 1),
        new ArchiveEntryInfo("docs/sub/b.txt", false, 200, 90, null, 2),
        new ArchiveEntryInfo("docs/sub", true, 0, null, null, null),
        new ArchiveEntryInfo("readme.md", false, 50, 50, null, 3),
        new ArchiveEntryInfo("empty", true, 0, null, null, null)
    };

    [Test("дерево будується з плаского списку, проміжні папки створюються")]
    public void TreeBuilder_CreatesHierarchy()
    {
        var root = ArchiveTreeBuilder.Build(SampleEntries());
        Assert.Equal(3, root.Children.Count);
        var b = root.Find("docs/sub/b.txt") as FileNode;
        Assert.NotNull(b);
        Assert.Equal("docs/sub/b.txt", b!.Path);
        Assert.Equal(200L, b.Size);
    }

    [Test("StatisticsVisitor рахує файли, папки та обсяг")]
    public void StatisticsVisitor_Counts()
    {
        var stats = new StatisticsVisitor();
        ArchiveTreeBuilder.Build(SampleEntries()).Accept(stats);
        Assert.Equal(3, stats.FileCount);
        Assert.Equal(3, stats.DirectoryCount); // docs, docs/sub, empty
        Assert.Equal(350L, stats.TotalBytes);
        Assert.Equal(180L, stats.TotalCompressedBytes);
    }

    [Test("EntryCollectorVisitor розгортає виділену папку у файли")]
    public void CollectorVisitor_ExpandsDirectory()
    {
        var root = ArchiveTreeBuilder.Build(SampleEntries());
        var collector = new EntryCollectorVisitor();
        collector.VisitAll(new[] { root.Find("docs")! });
        Assert.Sequence(new[] { "docs/a.txt", "docs/sub/b.txt" }, collector.Files.Select(f => f.Path));
        Assert.Equal(2, collector.Directories.Count);
    }

    [Test("PathSafetyVisitor знаходить «..» та абсолютні шляхи")]
    public void PathSafetyVisitor_DetectsTraversal()
    {
        var root = ArchiveTreeBuilder.Build(new[]
        {
            new ArchiveEntryInfo("ok/file.txt", false, 1, null, null, null),
            new ArchiveEntryInfo("../evil.txt", false, 1, null, null, null),
            new ArchiveEntryInfo("/etc/passwd", false, 1, null, null, null),
            new ArchiveEntryInfo("C:/Windows/x.dll", false, 1, null, null, null)
        });
        var safety = new PathSafetyVisitor();
        root.Accept(safety);
        Assert.False(safety.IsSafe);
        foreach (var bad in new[] { "../evil.txt", "/etc/passwd", "C:/Windows/x.dll" })
            Assert.True(safety.UnsafePaths.Contains(bad), $"Не виявлено «{bad}»");
        Assert.False(safety.UnsafePaths.Any(p => p.StartsWith("ok")), "Безпечний шлях не має потрапити у звіт");
    }

    [Test("PathGuard не випускає за межі каталогу, зокрема в «сусідній» каталог")]
    public void PathGuard_RejectsEscapes()
    {
        var root = Path.Combine(Path.GetTempPath(), "out");
        Assert.True(PathGuard.ResolveSafeDestination(root, "a/b.txt").StartsWith(root));
        foreach (var bad in new[] { "../x", "a/../../x", "/abs", "..\\x", "a:b" })
        {
            var thrown = false;
            try { PathGuard.ResolveSafeDestination(root, bad); }
            catch (UnsafeArchiveException) { thrown = true; }
            Assert.True(thrown, $"Шлях «{bad}» мав бути відхилений");
        }
    }

    [Test("CRC32, MD5, SHA-256 збігаються з еталонними значеннями")]
    public async Task Checksums_KnownVectors()
    {
        var service = CoreComposition.CreateChecksumService();
        using var dir = new TempDir();
        var file = dir.File("v.txt", "123456789");
        Assert.Equal("cbf43926", await service.ComputeFileAsync(file, "CRC32", null, default));
        Assert.Equal("25f9e794323b453885f5181f1b624d0b", await service.ComputeFileAsync(file, "MD5", null, default));
        Assert.Equal("15e2b0d3c33891ebb0f1ef609ec419420c20e320ce94c65fbc8c3312448eb225",
            await service.ComputeFileAsync(file, "SHA-256", null, default));
        Assert.Equal(0xCBF43926u, Crc32.Compute(Encoding.ASCII.GetBytes("123456789")));
    }

    [Test("еталон читається з файлу формату sha256sum, алгоритм вгадується за довжиною")]
    public void Checksums_ReadSidecar()
    {
        using var dir = new TempDir();
        var sidecar = dir.File("SHA256SUMS", "# comment\nabcdef *other.zip\n" + new string('a', 64) + "  data.zip\n");
        Assert.Equal(new string('a', 64), ChecksumService.ReadExpectedFromFile(sidecar, "data.zip"));
        Assert.Equal("SHA-256", ChecksumService.GuessAlgorithm(new string('a', 64)));
        Assert.Equal("CRC32", ChecksumService.GuessAlgorithm("cbf43926"));
        Assert.True(new ChecksumVerification("MD5", "ABC-DEF", "abcdef").Matches);
    }

    [Test("адаптивна стратегія не стискає повторно JPEG і ZIP")]
    public void AdaptiveStrategy_SkipsCompressed()
    {
        var s = new AdaptiveStrategy();
        Assert.Equal(CompressionLevel.NoCompression, s.LevelForEntry("photo.JPG", 1_000_000));
        Assert.Equal(CompressionLevel.NoCompression, s.LevelForEntry("backup.zip", 1_000_000));
        Assert.Equal(CompressionLevel.NoCompression, s.LevelForEntry("tiny.txt", 10));
        Assert.Equal(CompressionLevel.Optimal, s.LevelForEntry("report.txt", 1_000_000));
        Assert.Sequence(new[] { "-m5" }, new MaximumStrategy().RarSwitches);
    }
}
