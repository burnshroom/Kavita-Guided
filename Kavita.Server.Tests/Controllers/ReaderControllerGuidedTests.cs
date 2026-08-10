using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Kavita.API.Database;
using Kavita.API.Repositories;
using Kavita.API.Services;
using Kavita.API.Services.Plus;
using Kavita.API.Services.Reading;
using Kavita.API.Services.SignalR;
using Kavita.Common;
using Kavita.Models.DTOs.Reader;
using Kavita.Models.Entities;
using Kavita.Server.Attributes;
using Kavita.Server.Controllers;
using Kavita.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace Kavita.Server.Tests.Controllers;

public class ReaderControllerGuidedTests
{
    private readonly ICacheService _cacheServiceMock = Substitute.For<ICacheService>();
    private readonly IUnitOfWork _unitOfWorkMock = Substitute.For<IUnitOfWork>();
    private readonly IChapterRepository _chapterRepositoryMock = Substitute.For<IChapterRepository>();
    private readonly ILogger<ReaderController> _loggerMock = Substitute.For<ILogger<ReaderController>>();
    private readonly IReaderService _readerServiceMock = Substitute.For<IReaderService>();
    private readonly IBookmarkService _bookmarkServiceMock = Substitute.For<IBookmarkService>();
    private readonly IEventHub _eventHubMock = Substitute.For<IEventHub>();
    private readonly IScrobblingService _scrobblingServiceMock = Substitute.For<IScrobblingService>();
    private readonly ILocalizationService _localizationServiceMock = Substitute.For<ILocalizationService>();
    private readonly IBookService _bookServiceMock = Substitute.For<IBookService>();
    private readonly Kavita.Services.GuidedView.IGuidedViewValidator _guidedViewValidator;
    private readonly Kavita.API.Services.IArchiveService _archiveServiceMock = Substitute.For<Kavita.API.Services.IArchiveService>();

    private readonly Kavita.API.Services.IGuidedViewAuthoringService _guidedViewAuthoringServiceMock = Substitute.For<Kavita.API.Services.IGuidedViewAuthoringService>();

    private readonly ReaderController _controller;

    public ReaderControllerGuidedTests()
    {
        _unitOfWorkMock.ChapterRepository.Returns(_chapterRepositoryMock);

        var validatorLoggerMock = Substitute.For<ILogger<Kavita.Services.GuidedView.GuidedViewValidator>>();
        _guidedViewValidator = new Kavita.Services.GuidedView.GuidedViewValidator(validatorLoggerMock);

        _controller = new ReaderController(
            _cacheServiceMock,
            _unitOfWorkMock,
            _loggerMock,
            _readerServiceMock,
            _bookmarkServiceMock,
            _eventHubMock,
            _scrobblingServiceMock,
            _localizationServiceMock,
            _bookServiceMock,
            _guidedViewValidator,
            _archiveServiceMock,
            _guidedViewAuthoringServiceMock
        );
    }

    [Fact]
    public async Task GetGuidedView_MissingMetadata_ReturnsEmpty200()
    {
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "01.cbz", Pages = 10, GuidedViewMetadata = null }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>()).Returns(files);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(1, dto.ChapterId);
        Assert.Empty(dto.Pages);
    }

    [Fact]
    public async Task GetGuidedView_MalformedJson_ReturnsEmptyControlledResponse()
    {
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "01.cbz", Pages = 10, GuidedViewMetadata = "{ invalid json" }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>()).Returns(files);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(1, dto.ChapterId);
        Assert.Empty(dto.Pages);
    }

    [Theory]
    [InlineData("{\"version\":2,\"pages\":[]}")]
    [InlineData("{\"version\":1,\"pages\":[null]}")]
    [InlineData("{\"version\":1,\"pages\":[{\"pageIndex\":10,\"panels\":[]}]}")]
    [InlineData("{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[null]}]}")]
    public async Task GetGuidedView_InvalidCanonicalMetadata_ReturnsEmptyControlledResponse(string metadata)
    {
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns([new MangaFile { FilePath = "01.cbz", Pages = 10, GuidedViewMetadata = metadata }]);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Empty(dto.Pages);
    }

    [Fact]
    public async Task GetGuidedView_NaturalFileOrdering_ConflictWithIds()
    {
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "02.cbz", Pages = 5, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}" },
            new() { Id = 2, FilePath = "01.cbz", Pages = 5, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}" }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>()).Returns(files);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(2, dto.Pages.Count);
        Assert.Equal(0, dto.Pages[0].PageIndex);
        Assert.Equal(0.1, dto.Pages[0].Panels[0].X);
        Assert.Equal(5, dto.Pages[1].PageIndex);
        Assert.Equal(0, dto.Pages[1].Panels[0].X);
    }

    [Fact]
    public async Task GetGuidedView_TwoFileChapter_GlobalPageOffsets()
    {
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "a.cbz", Pages = 3, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":1,\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}" },
            new() { Id = 2, FilePath = "b.cbz", Pages = 2, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}" }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>()).Returns(files);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(2, dto.Pages.Count);
        Assert.Equal(1, dto.Pages[0].PageIndex);
        Assert.Equal(3, dto.Pages[1].PageIndex);
    }

    [Fact]
    public async Task GetGuidedView_DuplicateGlobalPage_FirstCanonicalEntryWins()
    {
        const string metadata = """
            {"version":1,"pages":[
              {"pageIndex":0,"panels":[{"x":0.1,"y":0,"width":0.5,"height":1}]},
              {"pageIndex":0,"panels":[{"x":0.2,"y":0,"width":0.5,"height":1}]}
            ]}
            """;
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns([new MangaFile { FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = metadata }]);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var page = Assert.Single(Assert.IsType<GuidedViewChapterDto>(okResult.Value).Pages);
        Assert.Equal(0.1, Assert.Single(page.Panels).X);
    }

    [Fact]
    public async Task GetGuidedView_PropagatesCancellationToken()
    {
        using var cancellationSource = new CancellationTokenSource();
        _chapterRepositoryMock.GetFilesForChapterAsync(1, cancellationSource.Token).Returns([]);

        await _controller.GetGuidedView(1, cancellationSource.Token);

        await _chapterRepositoryMock.Received(1).GetFilesForChapterAsync(1, cancellationSource.Token);
    }

    [Fact]
    public async Task GetGuidedView_Over20000Panels_ReturnsEmptyChapter()
    {
        var panelsList = string.Join(",", Enumerable.Repeat("{\"x\":0,\"y\":0,\"width\":1,\"height\":1}", 20001));
        var metadata = $"{{\"version\":1,\"pages\":[{{\"pageIndex\":0,\"panels\":[{panelsList}]}}]}}";

        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = metadata }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>()).Returns(files);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(1, dto.ChapterId);
        Assert.Empty(dto.Pages);
    }

    [Fact]
    public async Task GetGuidedView_Exactly20000Panels_ReturnsChapter()
    {
        var panelsList = string.Join(",", Enumerable.Repeat("{\"x\":0,\"y\":0,\"width\":1,\"height\":1}", 20000));
        var metadata = $"{{\"version\":1,\"pages\":[{{\"pageIndex\":0,\"panels\":[{panelsList}]}}]}}";
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns([new MangaFile { FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = metadata }]);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(20000, Assert.Single(dto.Pages).Panels.Count);
    }

    [Fact]
    public void GetGuidedView_HasChapterAccessAttribute()
    {
        var method = typeof(ReaderController).GetMethod(nameof(ReaderController.GetGuidedView));
        Assert.NotNull(method);
        var attribute = method.GetCustomAttributes(typeof(ChapterAccessAttribute), false);
        Assert.Single(attribute);
    }

    [Fact]
    public void GetGuidedView_HasNoResponseCacheAttribute()
    {
        var method = typeof(ReaderController).GetMethod(nameof(ReaderController.GetGuidedView));
        Assert.NotNull(method);
        var attribute = method.GetCustomAttributes(typeof(ResponseCacheAttribute), false);
        Assert.Empty(attribute);
    }

    // --- NEW READER TESTS FOR OVERRIDES ---

    [Fact]
    public async Task GetGuidedView_NonNullOverrideWinsOverValidEmbedded()
    {
        var embedded = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}";
        var overrideJson = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.9,\"y\":0.9,\"width\":0.1,\"height\":0.1}]}]}";

        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns([new MangaFile { FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = embedded, GuidedViewOverride = overrideJson }]);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(0.9, Assert.Single(Assert.Single(dto.Pages).Panels).X);
    }

    [Fact]
    public async Task GetGuidedView_NullOverrideFallsBackToEmbedded()
    {
        var embedded = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}";

        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns([new MangaFile { FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = embedded, GuidedViewOverride = null }]);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(0.1, Assert.Single(Assert.Single(dto.Pages).Panels).X);
    }

    [Fact]
    public async Task GetGuidedView_NonNullEmptyCanonicalOverrideSuppressesEmbedded()
    {
        var embedded = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}";
        var overrideJson = "{\"version\":1,\"pages\":[]}";

        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns([new MangaFile { FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = embedded, GuidedViewOverride = overrideJson }]);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Empty(dto.Pages);
    }

    [Fact]
    public async Task GetGuidedView_MalformedOverrideFailsClosedInsteadOfFallingBack()
    {
        var embedded = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}";
        var overrideJson = "invalid";

        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns([new MangaFile { FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = embedded, GuidedViewOverride = overrideJson }]);

        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Empty(dto.Pages); // Fails closed => empty, does not return the embedded
    }

    // --- DELETE ENDPOINT TESTS ---

    [Fact]
    public async Task DeleteGuidedViewOverride_MissingChapter_Returns404()
    {
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>())
            .Returns((Chapter?)null);

        var result = await _controller.DeleteGuidedViewOverride(1, CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task DeleteGuidedViewOverride_ExistingChapterNoFiles_Returns204()
    {
        var chapter = new Chapter
        {
            Id = 1,
            Range = "1",
            Files = new List<MangaFile>()
        };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>())
            .Returns(chapter);

        var result = await _controller.DeleteGuidedViewOverride(1, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        await _unitOfWorkMock.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteGuidedViewOverride_PreservesMetadataAndClearsOverride()
    {
        var chapter = new Chapter
        {
            Id = 1,
            Range = "1",
            Files = new List<MangaFile>
            {
                new MangaFile { Id = 1, FilePath = "1.cbz", Pages = 1, GuidedViewMetadata = "meta", GuidedViewOverride = "override" },
                new MangaFile { Id = 2, FilePath = "2.cbz", Pages = 1, GuidedViewMetadata = "meta2", GuidedViewOverride = null }
            }
        };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>())
            .Returns(chapter);

        var result = await _controller.DeleteGuidedViewOverride(1, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        var files = chapter.Files.ToList();
        Assert.Null(files[0].GuidedViewOverride);
        Assert.Equal("meta", files[0].GuidedViewMetadata);
        Assert.Null(files[1].GuidedViewOverride);
        await _unitOfWorkMock.Received(1).CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteGuidedViewOverride_Idempotent_NoChanges_DoesNotCommit()
    {
        var chapter = new Chapter
        {
            Id = 1,
            Range = "1",
            Files = new List<MangaFile>
            {
                new MangaFile { Id = 1, FilePath = "1.cbz", Pages = 1, GuidedViewMetadata = "meta", GuidedViewOverride = null }
            }
        };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>())
            .Returns(chapter);

        var result = await _controller.DeleteGuidedViewOverride(1, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        await _unitOfWorkMock.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task DeleteGuidedViewOverride_PropagatesCancellationToken()
    {
        using var cancellationSource = new CancellationTokenSource();
        _chapterRepositoryMock.GetChapterAsync(1, Kavita.API.Repositories.ChapterIncludes.Files, cancellationSource.Token).Returns((Chapter?)null);

        await _controller.DeleteGuidedViewOverride(1, cancellationSource.Token);

        await _chapterRepositoryMock.Received(1).GetChapterAsync(1, Kavita.API.Repositories.ChapterIncludes.Files, cancellationSource.Token);
    }

    // --- EDITABLE ENDPOINT TESTS ---

    [Fact]
    public async Task GetGuidedViewEditable_MissingChapter_Returns404()
    {
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>())
            .Returns((Chapter?)null);

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        Assert.IsType<NotFoundResult>(result.Result);
    }

    [Fact]
    public async Task GetGuidedViewEditable_ExistingEmptyChapter_ReturnsEmptyDto()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile>() };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(ok.Value);
        Assert.Empty(dto.Files);
    }

    [Fact]
    public async Task GetGuidedViewEditable_EmbeddedSource()
    {
        var embedded = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}";
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewMetadata = embedded } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(GuidedViewSource.Embedded, dto.Files[0].Pages[0].Source);
        Assert.Single(dto.Files[0].Pages[0].Panels);
    }

    [Fact]
    public async Task GetGuidedViewEditable_NoneSource()
    {
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewMetadata = null, GuidedViewOverride = null } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(GuidedViewSource.None, dto.Files[0].Pages[0].Source);
        Assert.Empty(dto.Files[0].Pages[0].Panels);
    }

    [Fact]
    public async Task GetGuidedViewEditable_OverrideSourceApplyingToEveryPage()
    {
        var overrideJson = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}";
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 2, GuidedViewMetadata = null, GuidedViewOverride = overrideJson } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg", "02.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(GuidedViewSource.Override, dto.Files[0].Pages[0].Source);
        Assert.Equal(GuidedViewSource.Override, dto.Files[0].Pages[1].Source);
        Assert.Single(dto.Files[0].Pages[0].Panels);
        Assert.Empty(dto.Files[0].Pages[1].Panels);
    }

    [Fact]
    public async Task GetGuidedViewEditable_MalformedEffectiveMetadata_Returns409()
    {
        var overrideJson = "invalid";
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = overrideJson } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("Invalid or malformed", conflict.Value!.ToString());
    }

    [Fact]
    public async Task GetGuidedViewEditable_ArchiveTypedFailure_Returns409()
    {
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Error = "Corrupt" });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("error resolving image entries", conflict.Value!.ToString());
    }

    [Fact]
    public async Task GetGuidedViewEditable_ImageCountSmallerThanStoredPages_Returns409()
    {
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 2 } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("does not match stored page count", conflict.Value!.ToString());
    }

    [Fact]
    public async Task GetGuidedViewEditable_ImageCountLargerThanStoredPages_Returns409()
    {
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg", "02.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var conflict = Assert.IsType<ConflictObjectResult>(result.Result);
        Assert.Contains("does not match stored page count", conflict.Value!.ToString());
    }

    [Fact]
    public async Task GetGuidedViewEditable_DuplicateCanonicalPageIndices_UsesFirstEntryWins()
    {
        const string metadata = """
            {"version":1,"pages":[
              {"pageIndex":0,"panels":[{"x":0.1,"y":0,"width":0.5,"height":1}]},
              {"pageIndex":0,"panels":[{"x":0.2,"y":0,"width":0.5,"height":1}]}
            ]}
            """;
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewMetadata = metadata } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(0.1, Assert.Single(dto.Files[0].Pages[0].Panels).X);
    }

    [Fact]
    public async Task GetGuidedViewEditable_DisplayFileName_ContainsOnlyFilename()
    {
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "/path/to/my/test.cbz", Pages = 1 } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("/path/to/my/test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal("test.cbz", dto.Files[0].DisplayFileName);
    }

    [Fact]
    public async Task GetGuidedViewEditable_ResponseValues_ContainNoFullFilePath()
    {
        var files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "/secret/path/test.cbz", Pages = 1 } };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("/secret/path/test.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["01.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var serialized = System.Text.Json.JsonSerializer.Serialize(dto);
        Assert.DoesNotContain("/secret/path", serialized);
    }

    [Fact]
    public async Task GetGuidedViewEditable_CorrectMultiFileGlobalLocalImageMapping()
    {
        var files = new List<MangaFile>
        {
            new MangaFile { Id = 1, FilePath = "1.cbz", Pages = 2 },
            new MangaFile { Id = 2, FilePath = "2.cbz", Pages = 1 }
        };
        var chapter = new Chapter { Id = 1, Range = "1", Files = files };
        _chapterRepositoryMock.GetChapterAsync(1, Arg.Any<Kavita.API.Repositories.ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("1.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["1a.jpg", "1b.jpg"] });
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("2.cbz", Arg.Any<CancellationToken>()).Returns(new Kavita.Models.DTOs.Archive.ArchiveImageEntriesResult { Entries = ["2a.jpg"] });

        var result = await _controller.GetGuidedViewEditable(1, CancellationToken.None);
        var dto = Assert.IsType<GuidedViewEditableChapterDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(2, dto.Files.Count);

        var file1 = dto.Files[0];
        Assert.Equal(0, file1.GlobalPageStart);
        Assert.Equal(0, file1.Pages[0].GlobalPageIndex);
        Assert.Equal(0, file1.Pages[0].LocalPageIndex);
        Assert.Equal("1a.jpg", file1.Pages[0].ArchiveImageName);
        Assert.Equal(1, file1.Pages[1].GlobalPageIndex);
        Assert.Equal(1, file1.Pages[1].LocalPageIndex);
        Assert.Equal("1b.jpg", file1.Pages[1].ArchiveImageName);

        var file2 = dto.Files[1];
        Assert.Equal(2, file2.GlobalPageStart);
        Assert.Equal(2, file2.Pages[0].GlobalPageIndex);
        Assert.Equal(0, file2.Pages[0].LocalPageIndex);
        Assert.Equal("2a.jpg", file2.Pages[0].ArchiveImageName);
    }
}
