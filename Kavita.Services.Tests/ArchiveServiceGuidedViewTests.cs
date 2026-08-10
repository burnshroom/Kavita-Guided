using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Kavita.API.Services;
using Kavita.Models.Metadata.GuidedView;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Kavita.Services.Tests;

public sealed class ArchiveServiceGuidedViewTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), $"kavita-guided-view-{Guid.NewGuid():N}");
    private readonly ArchiveService _archiveService;

    public ArchiveServiceGuidedViewTests()
    {
        Directory.CreateDirectory(_testDirectory);
        var directoryService = new DirectoryService(Substitute.For<ILogger<DirectoryService>>(), new System.IO.Abstractions.FileSystem());
        _archiveService = new ArchiveService(Substitute.For<ILogger<ArchiveService>>(), directoryService,
            new ImageService(Substitute.For<ILogger<ImageService>>(), directoryService),
            Substitute.For<IMediaErrorService>());
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_ValidManifest_ReturnsCanonicalPageIndexes()
    {
        var archivePath = CreateArchive(".cbz", """
            {
              "version": "1.0",
              "pages": [
                {
                  "image": "10.jpg",
                  "panels": [{"x": 0.1, "y": 0.2, "width": 0.3, "height": 0.4}]
                }
              ]
            }
            """, "10.jpg", "2.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Valid, result.Status);
        Assert.NotNull(result.CanonicalJson);
        var canonical = JsonSerializer.Deserialize<GuidedViewCanonicalMetadata>(result.CanonicalJson);
        var page = Assert.Single(Assert.IsType<GuidedViewCanonicalMetadata>(canonical).Pages);
        Assert.Equal(1, page.PageIndex);
        Assert.Single(page.Panels);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_NumericVersion_IsUnsupported()
    {
        var archivePath = CreateArchive(".cbz", """
            {"version": 1, "pages": []}
            """);

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
        Assert.Null(result.CanonicalJson);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_MissingManifest_IsMissing()
    {
        var archivePath = CreateArchiveWithoutManifest(".cbz", "01.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Missing, result.Status);
        Assert.Null(result.CanonicalJson);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_MalformedJson_IsInvalid()
    {
        var archivePath = CreateArchive(".cbz", "{not-json", "01.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
        Assert.Null(result.CanonicalJson);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_UnsupportedStringVersion_IsUnsupported()
    {
        var archivePath = CreateArchive(".cbz", """
            {"version": "2.0", "pages": []}
            """);

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.UnsupportedVersion, result.Status);
        Assert.Null(result.CanonicalJson);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_UnsafeManifestPath_IsInvalid()
    {
        var archivePath = CreateArchive(".cbz", """
            {
              "version": "1.0",
              "pages": [{"image": "../01.jpg", "panels": []}]
            }
            """, "01.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_DoubleDotWithinFilename_IsValid()
    {
        var archivePath = CreateArchive(".cbz", """
            {
              "version": "1.0",
              "pages": [{
                "image": "page..jpg",
                "panels": [{"x": 0, "y": 0, "width": 1, "height": 1}]
              }]
            }
            """, "page..jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Valid, result.Status);
        Assert.NotNull(result.CanonicalJson);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_AmbiguousArchivePaths_IsInvalid()
    {
        var archivePath = CreateArchive(".cbz", """
            {"version": "1.0", "pages": []}
            """, "Page.jpg", "page.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_TooManyPanels_IsTooLarge()
    {
        var panels = string.Join(',', Enumerable.Repeat("{\"x\":0,\"y\":0,\"width\":0.5,\"height\":0.5}", 201));
        var manifest = $"{{\"version\":\"1.0\",\"pages\":[{{\"image\":\"01.jpg\",\"panels\":[{panels}]}}]}}";
        var archivePath = CreateArchive(".cbz", manifest, "01.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.TooLarge, result.Status);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_InvalidBounds_ArePruned()
    {
        var archivePath = CreateArchive(".cbz", """
            {
              "version": "1.0",
              "pages": [{
                "image": "01.jpg",
                "panels": [
                  {"x": 0, "y": 0, "width": 0, "height": 0.5},
                  {"x": 0.8, "y": 0, "width": 0.3, "height": 0.5},
                  {"x": 0.1, "y": 0.1, "width": 0.5, "height": 0.5}
                ]
              }]
            }
            """, "01.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Valid, result.Status);
        var canonical = JsonSerializer.Deserialize<GuidedViewCanonicalMetadata>(result.CanonicalJson!);
        var page = Assert.Single(Assert.IsType<GuidedViewCanonicalMetadata>(canonical).Pages);
        Assert.Single(page.Panels);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_SlightlyOutOfBoundsPanel_IsPruned()
    {
        var archivePath = CreateArchive(".cbz", """
            {
              "version": "1.0",
              "pages": [{
                "image": "01.jpg",
                "panels": [{"x": 0.5, "y": 0, "width": 0.50001, "height": 1}]
              }]
            }
            """, "01.jpg");

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Valid, result.Status);
        var canonical = JsonSerializer.Deserialize<GuidedViewCanonicalMetadata>(result.CanonicalJson!);
        Assert.Empty(Assert.IsType<GuidedViewCanonicalMetadata>(canonical).Pages);
    }

    [Fact]
    public async Task ExtractGuidedViewManifest_NonZipFormat_IsMissing()
    {
        var archivePath = CreateArchive(".cbr", """
            {"version": "1.0", "pages": []}
            """);

        var result = await _archiveService.ExtractGuidedViewManifestAsync(archivePath);

        Assert.Equal(GuidedViewParseStatus.Missing, result.Status);
    }

    [Fact]
    public async Task GetReadingOrderImageEntriesAsync_ValidArchive_PreservesNestedPathsAndNaturalOrdering()
    {
        var archivePath = CreateArchiveWithoutManifest(".cbz", "dir/2.jpg", "dir/10.jpg", "1.jpg");

        var result = await _archiveService.GetReadingOrderImageEntriesAsync(archivePath);

        Assert.Null(result.Error);
        Assert.Equal(3, result.Entries.Count);
        Assert.Equal("1.jpg", result.Entries[0]);
        Assert.Equal("dir/2.jpg", result.Entries[1]);
        Assert.Equal("dir/10.jpg", result.Entries[2]);
    }

    [Fact]
    public async Task GetReadingOrderImageEntriesAsync_DuplicateNormalizedPaths_ReturnsTypedFailure()
    {
        var archivePath = CreateArchiveWithoutManifest(".cbz", "01.jpg", "01.JPG");

        var result = await _archiveService.GetReadingOrderImageEntriesAsync(archivePath);

        Assert.NotNull(result.Error);
        Assert.Empty(result.Entries);
        Assert.Contains("duplicate", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetReadingOrderImageEntriesAsync_CancellationRequested_ThrowsOperationCanceledException()
    {
        var archivePath = CreateArchiveWithoutManifest(".cbz", "01.jpg");
        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            _archiveService.GetReadingOrderImageEntriesAsync(archivePath, cts.Token));
    }

    private string CreateArchive(string extension, string manifest, params string[] imageEntries)
    {
        var archivePath = Path.Combine(_testDirectory, $"{Guid.NewGuid():N}{extension}");
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        foreach (var imageEntry in imageEntries)
        {
            archive.CreateEntry(imageEntry);
        }

        var manifestEntry = archive.CreateEntry("GuidedView.json", CompressionLevel.NoCompression);
        using var stream = manifestEntry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(manifest);
        return archivePath;
    }

    private string CreateArchiveWithoutManifest(string extension, params string[] imageEntries)
    {
        var archivePath = Path.Combine(_testDirectory, $"{Guid.NewGuid():N}{extension}");
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        foreach (var imageEntry in imageEntries)
        {
            archive.CreateEntry(imageEntry);
        }

        return archivePath;
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory)) Directory.Delete(_testDirectory, true);
    }
}
