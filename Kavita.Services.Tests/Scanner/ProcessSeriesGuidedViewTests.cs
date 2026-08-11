using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Kavita.API.Database;
using Kavita.API.Services;
using Kavita.API.Services.Helpers;
using Kavita.API.Services.Plus;
using Kavita.API.Services.ReadingLists;
using Kavita.API.Services.SignalR;
using Kavita.Models.Entities;
using Kavita.Models.Entities.Enums;
using Kavita.Models.Metadata;
using Kavita.Models.Metadata.GuidedView;
using Kavita.Models.Parser;
using Kavita.Services.Scanner;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace Kavita.Services.Tests.Scanner;

public sealed class ProcessSeriesGuidedViewTests
{
    private readonly IArchiveService _archiveService;
    private readonly IFileService _fileService;
    private readonly IGuidedViewSidecarService _sidecarService;
    private readonly ProcessSeries _processSeries;

    public ProcessSeriesGuidedViewTests()
    {
        _archiveService = Substitute.For<IArchiveService>();
        _fileService = Substitute.For<IFileService>();
        _sidecarService = Substitute.For<IGuidedViewSidecarService>();
        _sidecarService.ReadSidecarAsync(Arg.Any<MangaFile>(), Arg.Any<CancellationToken>())
            .Returns(new GuidedViewParseResult(GuidedViewParseStatus.Missing));
        _processSeries = new ProcessSeries(
            Substitute.For<IUnitOfWork>(),
            Substitute.For<ILogger<ProcessSeries>>(),
            Substitute.For<IEventHub>(),
            Substitute.For<IDirectoryService>(),
            Substitute.For<ICacheHelper>(),
            Substitute.For<IReadingItemService>(),
            _fileService,
            Substitute.For<IReadingListService>(),
            Substitute.For<IExternalMetadataService>(),
            _archiveService,
            _sidecarService
        );
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_ValidManifest_SetsGuidedViewMetadata()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = [] };

        // Use the test assembly file to pass the FileInfo and DirectoryInfo constructor checks in AddOrUpdateFileForChapterAsync
        var dummyFilePath = Assembly.GetExecutingAssembly().Location;

        var info = new ParserInfo
        {
            Series = "Test Series",
            Format = MangaFormat.Archive,
            Filename = Path.GetFileName(dummyFilePath),
            FullFilePath = dummyFilePath
        };

        var mockCanonicalJson = "{\"version\":1,\"pages\":[]}";
        _archiveService.ExtractGuidedViewManifestAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new GuidedViewParseResult(GuidedViewParseStatus.Valid, mockCanonicalJson));

        var method = typeof(ProcessSeries).GetMethod("AddOrUpdateFileForChapterAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);

        var task = (Task?)method.Invoke(_processSeries, [chapter, info, false, CancellationToken.None]);
        Assert.NotNull(task);
        await task;

        var file = Assert.Single(chapter.Files);
        Assert.Equal(mockCanonicalJson, file.GuidedViewMetadata);
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_MissingManifest_SetsNullMetadata()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = [] };

        var dummyFilePath = Assembly.GetExecutingAssembly().Location;

        var info = new ParserInfo
        {
            Series = "Test Series",
            Format = MangaFormat.Archive,
            Filename = Path.GetFileName(dummyFilePath),
            FullFilePath = dummyFilePath
        };

        _archiveService.ExtractGuidedViewManifestAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new GuidedViewParseResult(GuidedViewParseStatus.Missing, null));

        var method = typeof(ProcessSeries).GetMethod("AddOrUpdateFileForChapterAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);

        var task = (Task?)method.Invoke(_processSeries, [chapter, info, false, CancellationToken.None]);
        Assert.NotNull(task);
        await task;

        var file = Assert.Single(chapter.Files);
        Assert.Null(file.GuidedViewMetadata);
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_RetainsGuidedViewOverride()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = [] };

        var dummyFilePath = Assembly.GetExecutingAssembly().Location;
        var info = new ParserInfo
        {
            Series = "Test Series",
            Format = MangaFormat.Archive,
            Filename = Path.GetFileName(dummyFilePath),
            FullFilePath = dummyFilePath
        };

        var existingFile = new MangaFile
        {
            FilePath = info.FullFilePath,
            Format = MangaFormat.Archive,
            Pages = 1,
            GuidedViewMetadata = "old",
            GuidedViewOverride = "override"
        };
        chapter.Files.Add(existingFile);

        _fileService.HasFileBeenModifiedSince(Arg.Any<string>(), Arg.Any<DateTime>()).Returns(true);

        var mockCanonicalJson = "{\"version\":1,\"pages\":[]}";
        _archiveService.ExtractGuidedViewManifestAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new GuidedViewParseResult(GuidedViewParseStatus.Valid, mockCanonicalJson));

        var method = typeof(ProcessSeries).GetMethod("AddOrUpdateFileForChapterAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);

        var task = (Task?)method.Invoke(_processSeries, [chapter, info, true, CancellationToken.None]);
        Assert.NotNull(task);
        await task;

        var file = Assert.Single(chapter.Files);
        Assert.Equal(mockCanonicalJson, file.GuidedViewMetadata);
        Assert.Equal("override", file.GuidedViewOverride);
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_UnchangedFile_RetainsMetadataWithoutReparsing()
    {
        var info = CreateParserInfo(MangaFormat.Archive);
        var chapter = new Chapter
        {
            Id = 1,
            Range = "1",
            Files =
            [
                new MangaFile
                {
                    FilePath = info.FullFilePath,
                    Format = MangaFormat.Archive,
                    Pages = 1,
                    GuidedViewMetadata = "existing"
                }
            ]
        };
        _fileService.HasFileBeenModifiedSince(Arg.Any<string>(), Arg.Any<DateTime>()).Returns(false);

        await InvokeAddOrUpdateFileForChapterAsync(chapter, info, false);

        Assert.Equal("existing", Assert.Single(chapter.Files).GuidedViewMetadata);
        await _archiveService.DidNotReceive()
            .ExtractGuidedViewManifestAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_UnchangedFile_RestoresValidSidecarOverride()
    {
        var info = CreateParserInfo(MangaFormat.Archive);
        var file = new MangaFile
        {
            FilePath = info.FullFilePath,
            Format = MangaFormat.Archive,
            Pages = 1,
            GuidedViewMetadata = "embedded"
        };
        var chapter = new Chapter { Id = 1, Range = "1", Files = [file] };
        _fileService.HasFileBeenModifiedSince(Arg.Any<string>(), Arg.Any<DateTime>()).Returns(false);
        _sidecarService.ReadSidecarAsync(file, Arg.Any<CancellationToken>())
            .Returns(new GuidedViewParseResult(GuidedViewParseStatus.Valid, "portable-override"));

        await InvokeAddOrUpdateFileForChapterAsync(chapter, info, false);

        Assert.Equal("portable-override", file.GuidedViewOverride);
        Assert.Equal("embedded", file.GuidedViewMetadata);
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_ExistingOverride_TakesPrecedenceOverSidecar()
    {
        var info = CreateParserInfo(MangaFormat.Archive);
        var file = new MangaFile
        {
            FilePath = info.FullFilePath,
            Format = MangaFormat.Archive,
            Pages = 1,
            GuidedViewOverride = "database-override"
        };
        var chapter = new Chapter { Id = 1, Range = "1", Files = [file] };
        _fileService.HasFileBeenModifiedSince(Arg.Any<string>(), Arg.Any<DateTime>()).Returns(false);
        _sidecarService.ReadSidecarAsync(file, Arg.Any<CancellationToken>())
            .Returns(new GuidedViewParseResult(GuidedViewParseStatus.Valid, "stale-sidecar"));

        await InvokeAddOrUpdateFileForChapterAsync(chapter, info, false);

        Assert.Equal("database-override", file.GuidedViewOverride);
        await _sidecarService.DidNotReceive().ReadSidecarAsync(file, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_ForcedInvalidRescan_ClearsStaleMetadata()
    {
        var info = CreateParserInfo(MangaFormat.Archive);
        var chapter = new Chapter
        {
            Id = 1,
            Range = "1",
            Files =
            [
                new MangaFile
                {
                    FilePath = info.FullFilePath,
                    Format = MangaFormat.Archive,
                    Pages = 1,
                    GuidedViewMetadata = "stale"
                }
            ]
        };
        _archiveService.ExtractGuidedViewManifestAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null, "invalid"));

        await InvokeAddOrUpdateFileForChapterAsync(chapter, info, true);

        Assert.Null(Assert.Single(chapter.Files).GuidedViewMetadata);
    }

    [Fact]
    public async Task AddOrUpdateFileForChapterAsync_NonArchive_DoesNotParseGuidedViewManifest()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = [] };
        var info = CreateParserInfo(MangaFormat.Pdf);

        await InvokeAddOrUpdateFileForChapterAsync(chapter, info, false);

        Assert.Null(Assert.Single(chapter.Files).GuidedViewMetadata);
        await _archiveService.DidNotReceive()
            .ExtractGuidedViewManifestAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    private static ParserInfo CreateParserInfo(MangaFormat format)
    {
        var dummyFilePath = Assembly.GetExecutingAssembly().Location;
        return new ParserInfo
        {
            Series = "Test Series",
            Format = format,
            Filename = Path.GetFileName(dummyFilePath),
            FullFilePath = dummyFilePath
        };
    }

    private async Task InvokeAddOrUpdateFileForChapterAsync(Chapter chapter, ParserInfo info, bool forceUpdate)
    {
        var method = typeof(ProcessSeries).GetMethod("AddOrUpdateFileForChapterAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(method);

        var task = (Task?) method.Invoke(_processSeries, [chapter, info, forceUpdate, CancellationToken.None]);
        Assert.NotNull(task);
        await task;
    }
}
