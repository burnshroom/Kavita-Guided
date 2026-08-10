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

    private readonly ReaderController _controller;

    public ReaderControllerGuidedTests()
    {
        _unitOfWorkMock.ChapterRepository.Returns(_chapterRepositoryMock);

        _controller = new ReaderController(
            _cacheServiceMock,
            _unitOfWorkMock,
            _loggerMock,
            _readerServiceMock,
            _bookmarkServiceMock,
            _eventHubMock,
            _scrobblingServiceMock,
            _localizationServiceMock,
            _bookServiceMock
        );
    }

    [Fact]
    public async Task GetGuidedView_MissingMetadata_ReturnsEmpty200()
    {
        // Arrange
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "01.cbz", Pages = 10, GuidedViewMetadata = null }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns(files);

        // Act
        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(1, dto.ChapterId);
        Assert.Empty(dto.Pages);
    }

    [Fact]
    public async Task GetGuidedView_MalformedJson_ReturnsEmptyControlledResponse()
    {
        // Arrange
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "01.cbz", Pages = 10, GuidedViewMetadata = "{ invalid json" }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns(files);

        // Act
        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        // Assert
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
        // Arrange
        // File 2 was added to DB first (Id=1), but should sort after File 1 (Id=2)
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "02.cbz", Pages = 5, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}" },
            new() { Id = 2, FilePath = "01.cbz", Pages = 5, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0.1,\"y\":0.1,\"width\":0.5,\"height\":0.5}]}]}" }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns(files);

        // Act
        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(2, dto.Pages.Count);

        // 01.cbz is first, its pageIndex 0 becomes global index 0. Panel X is 0.1
        Assert.Equal(0, dto.Pages[0].PageIndex);
        Assert.Equal(0.1, dto.Pages[0].Panels[0].X);

        // 02.cbz is second, its pageIndex 0 becomes global index 5. Panel X is 0
        Assert.Equal(5, dto.Pages[1].PageIndex);
        Assert.Equal(0, dto.Pages[1].Panels[0].X);
    }

    [Fact]
    public async Task GetGuidedView_TwoFileChapter_GlobalPageOffsets()
    {
        // Arrange
        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "a.cbz", Pages = 3, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":1,\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}" },
            new() { Id = 2, FilePath = "b.cbz", Pages = 2, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}" }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns(files);

        // Act
        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        // Assert
        var okResult = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<GuidedViewChapterDto>(okResult.Value);
        Assert.Equal(2, dto.Pages.Count);

        // a.cbz offset = 0, page 1 => global 1
        Assert.Equal(1, dto.Pages[0].PageIndex);

        // b.cbz offset = 3, page 0 => global 3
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
        // Arrange
        var panelsList = string.Join(",", Enumerable.Repeat("{\"x\":0,\"y\":0,\"width\":1,\"height\":1}", 20001));
        var metadata = $"{{\"version\":1,\"pages\":[{{\"pageIndex\":0,\"panels\":[{panelsList}]}}]}}";

        var files = new List<MangaFile>
        {
            new() { Id = 1, FilePath = "a.cbz", Pages = 1, GuidedViewMetadata = metadata }
        };
        _chapterRepositoryMock.GetFilesForChapterAsync(1, Arg.Any<CancellationToken>())
            .Returns(files);

        // Act
        var result = await _controller.GetGuidedView(1, CancellationToken.None);

        // Assert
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
        // Act
        var method = typeof(ReaderController).GetMethod(nameof(ReaderController.GetGuidedView));

        // Assert
        Assert.NotNull(method);
        var attribute = method.GetCustomAttributes(typeof(ChapterAccessAttribute), false);
        Assert.Single(attribute);
    }

    [Fact]
    public void GetGuidedView_HasNoResponseCacheAttribute()
    {
        // Act
        var method = typeof(ReaderController).GetMethod(nameof(ReaderController.GetGuidedView));

        // Assert
        Assert.NotNull(method);
        var attribute = method.GetCustomAttributes(typeof(ResponseCacheAttribute), false);
        Assert.Empty(attribute);
    }
}
