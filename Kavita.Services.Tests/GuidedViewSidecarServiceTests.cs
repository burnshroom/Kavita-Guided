using System.Collections.Generic;
using System.IO.Abstractions.TestingHelpers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kavita.API.Services;
using Kavita.Models.DTOs.Archive;
using Kavita.Models.Entities;
using Kavita.Models.Metadata.GuidedView;
using Kavita.Services.GuidedView;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Kavita.Services.Tests.GuidedView;

public class GuidedViewSidecarServiceTests
{
    private readonly MockFileSystem _fileSystem = new();
    private readonly IArchiveService _archiveService = Substitute.For<IArchiveService>();
    private readonly GuidedViewSidecarService _service;

    public GuidedViewSidecarServiceTests()
    {
        _fileSystem.AddDirectory("library");
        _service = new GuidedViewSidecarService(
            _fileSystem,
            _archiveService,
            NullLogger<GuidedViewSidecarService>.Instance);
    }

    [Fact]
    public void GetSidecarPath_AppendsPortableSuffixWithoutChangingArchiveName()
    {
        Assert.Equal("library/book.cbz.guidedview.json", _service.GetSidecarPath("library/book.cbz"));
    }

    [Fact]
    public async Task WriteThenRead_ProducesCanonicalMetadata()
    {
        var file = CreateFile();
        _archiveService.GetReadingOrderImageEntriesAsync(file.FilePath, Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = ["01.jpg"] });
        var bytes = CreateManifestBytes(file, includeIdentity: true);

        var warning = await _service.WriteSidecarAsync(file, bytes);
        var result = await _service.ReadSidecarAsync(file);

        Assert.Null(warning);
        Assert.True(_fileSystem.File.Exists("library/book.cbz.guidedview.json"));
        Assert.Equal(GuidedViewParseStatus.Valid, result.Status);
        Assert.Contains("\"pageIndex\":0", result.CanonicalJson);
    }

    [Fact]
    public async Task Read_MissingSidecar_ReturnsMissing()
    {
        var result = await _service.ReadSidecarAsync(CreateFile());

        Assert.Equal(GuidedViewParseStatus.Missing, result.Status);
    }

    [Fact]
    public async Task Read_LegacyManifestWithoutIdentity_RemainsCompatible()
    {
        var file = CreateFile();
        _archiveService.GetReadingOrderImageEntriesAsync(file.FilePath, Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = ["01.jpg"] });
        _fileSystem.AddFile(
            _service.GetSidecarPath(file.FilePath),
            new MockFileData(CreateManifestBytes(file, includeIdentity: false)));

        var result = await _service.ReadSidecarAsync(file);

        Assert.Equal(GuidedViewParseStatus.Valid, result.Status);
    }

    [Fact]
    public async Task Read_IdentityPageCountMismatch_FailsClosed()
    {
        var file = CreateFile();
        var manifest = CreateManifest(file) with
        {
            Identity = new GuidedViewManifestIdentityDto("book.cbz", 123, "ABC", 2)
        };
        _fileSystem.AddFile(
            _service.GetSidecarPath(file.FilePath),
            new MockFileData(JsonSerializer.SerializeToUtf8Bytes(manifest)));

        var result = await _service.ReadSidecarAsync(file);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
        Assert.Contains("page count", result.Error);
        await _archiveService.DidNotReceive()
            .GetReadingOrderImageEntriesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Read_IdentityHashMismatch_FailsClosed()
    {
        var file = CreateFile();
        var manifest = CreateManifest(file) with
        {
            Identity = new GuidedViewManifestIdentityDto("book.cbz", 123, "OTHER", 1)
        };
        _fileSystem.AddFile(
            _service.GetSidecarPath(file.FilePath),
            new MockFileData(JsonSerializer.SerializeToUtf8Bytes(manifest)));

        var result = await _service.ReadSidecarAsync(file);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
        Assert.Contains("fingerprint", result.Error);
    }

    [Fact]
    public async Task Delete_RemovesExistingSidecar()
    {
        var file = CreateFile();
        var path = _service.GetSidecarPath(file.FilePath);
        _fileSystem.AddFile(path, new MockFileData("{}"));

        var warning = await _service.DeleteSidecarAsync(file);

        Assert.Null(warning);
        Assert.False(_fileSystem.File.Exists(path));
    }

    [Fact]
    public async Task Read_EmptySidecar_ReturnsInvalid()
    {
        var file = CreateFile();
        _fileSystem.AddFile(_service.GetSidecarPath(file.FilePath), new MockFileData(""));

        var result = await _service.ReadSidecarAsync(file);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
        Assert.Contains("empty", result.Error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Read_OversizedSidecar_ReturnsTooLarge()
    {
        var file = CreateFile();
        var bytes = new byte[Kavita.Models.Constants.GuidedViewConstants.MaxGuidedViewMetadataLength + 1];
        _fileSystem.AddFile(_service.GetSidecarPath(file.FilePath), new MockFileData(bytes));

        var result = await _service.ReadSidecarAsync(file);

        Assert.Equal(GuidedViewParseStatus.TooLarge, result.Status);
        Assert.Contains("size limit", result.Error, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Read_MalformedJson_ReturnsInvalid()
    {
        var file = CreateFile();
        _fileSystem.AddFile(_service.GetSidecarPath(file.FilePath), new MockFileData("{ bad json ]"));

        var result = await _service.ReadSidecarAsync(file);

        Assert.Equal(GuidedViewParseStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task Write_SuccessfulReplacement_OverwritesExistingSidecar()
    {
        var file = CreateFile();
        var path = _service.GetSidecarPath(file.FilePath);
        _fileSystem.AddFile(path, new MockFileData("old data"));
        var bytes = CreateManifestBytes(file, true);

        var warning = await _service.WriteSidecarAsync(file, bytes);

        Assert.Null(warning);
        Assert.Equal(bytes, _fileSystem.GetFile(path).Contents);
    }

    [Fact]
    public async Task Write_SuccessfulWrite_LeavesNoTmpSibling()
    {
        var file = CreateFile();
        var path = _service.GetSidecarPath(file.FilePath);
        var bytes = CreateManifestBytes(file, true);

        await _service.WriteSidecarAsync(file, bytes);

        var dir = _fileSystem.DirectoryInfo.New("library");
        var tmpFiles = dir.GetFiles("*.tmp");
        Assert.Empty(tmpFiles);
    }

    [Fact]
    public async Task Write_FailedReplacement_LeavesNoTmpSibling()
    {
        var file = CreateFile();
        var path = _service.GetSidecarPath(file.FilePath);
        var mockFile = new MockFileData("existing sidecar");
        mockFile.Attributes = System.IO.FileAttributes.ReadOnly;
        _fileSystem.AddFile(path, mockFile);

        var bytes = CreateManifestBytes(file, true);
        var warning = await _service.WriteSidecarAsync(file, bytes);

        Assert.NotNull(warning);
        Assert.Contains("Could not write portable sidecar", warning);
        Assert.Equal("existing sidecar", _fileSystem.GetFile(path).TextContents);

        var dir = _fileSystem.DirectoryInfo.New("library");
        var tmpFiles = dir.GetFiles("*.tmp");
        Assert.Empty(tmpFiles);
    }

    [Fact]
    public async Task Write_Cancellation_PropagatesAndLeavesNoTemporaryFile()
    {
        var file = CreateFile();
        var bytes = CreateManifestBytes(file, true);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<System.OperationCanceledException>(() => _service.WriteSidecarAsync(file, bytes, cts.Token));

        var dir = _fileSystem.DirectoryInfo.New("library");
        var tmpFiles = dir.GetFiles("*.tmp");
        Assert.Empty(tmpFiles);
    }

    [Fact]
    public async Task Delete_Cancellation_Propagates()
    {
        var file = CreateFile();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<System.OperationCanceledException>(() => _service.DeleteSidecarAsync(file, cts.Token));
    }

    private static MangaFile CreateFile() => new()
    {
        Id = 1,
        FilePath = "library/book.cbz",
        FileName = "book",
        Pages = 1,
        Bytes = 123,
        KoreaderHash = "ABC"
    };

    private static byte[] CreateManifestBytes(MangaFile file, bool includeIdentity)
    {
        var manifest = CreateManifest(file);
        if (!includeIdentity) manifest = manifest with { Identity = null };
        return JsonSerializer.SerializeToUtf8Bytes(manifest);
    }

    private static GuidedViewManifestDto CreateManifest(MangaFile file) => new(
        "1.0",
        [new GuidedViewPageDto("01.jpg", [new GuidedViewPanelDto(0, 0, 1, 1)])])
    {
        Identity = new GuidedViewManifestIdentityDto("book.cbz", file.Bytes, file.KoreaderHash, file.Pages)
    };
}
