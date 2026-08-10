using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Kavita.API.Services;
using Kavita.Models.DTOs.Reader;
using Kavita.Server.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Xunit;

namespace Kavita.Server.Tests.Controllers;

public class ReaderControllerGuidedViewAuthoringTests
{
    private readonly IGuidedViewAuthoringService _authoringServiceMock = Substitute.For<IGuidedViewAuthoringService>();
    private readonly ReaderController _controller;

    public ReaderControllerGuidedViewAuthoringTests()
    {
        _controller = new ReaderController(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, _authoringServiceMock);
    }

    [Fact]
    public async Task SaveGuidedViewOverride_ReturnsNoContent_OnSuccess()
    {
        _authoringServiceMock.SaveChapterOverridesAsync(Arg.Any<GuidedViewSaveDto>(), Arg.Any<CancellationToken>())
            .Returns(GuidedViewAuthoringResult.Success());

        var result = await _controller.SaveGuidedViewOverride(new GuidedViewSaveDto(), default);
        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task SaveGuidedViewOverride_ReturnsNotFound_WhenChapterNotFound()
    {
        _authoringServiceMock.SaveChapterOverridesAsync(Arg.Any<GuidedViewSaveDto>(), Arg.Any<CancellationToken>())
            .Returns(GuidedViewAuthoringResult.NotFound("chapter-not-found", "Not found"));

        var result = await _controller.SaveGuidedViewOverride(new GuidedViewSaveDto(), default);
        var notFoundResult = Assert.IsType<NotFoundObjectResult>(result);
        var err = Assert.IsType<GuidedViewErrorResponse>(notFoundResult.Value);
        Assert.Equal("chapter-not-found", err.Code);
        Assert.Equal("Not found", err.Message);
    }

    [Fact]
    public async Task SaveGuidedViewOverride_ReturnsBadRequest_OnInvalid()
    {
        _authoringServiceMock.SaveChapterOverridesAsync(Arg.Any<GuidedViewSaveDto>(), Arg.Any<CancellationToken>())
            .Returns(GuidedViewAuthoringResult.Invalid("invalid-save", "Invalid"));

        var result = await _controller.SaveGuidedViewOverride(new GuidedViewSaveDto(), default);
        var badRequestResult = Assert.IsType<BadRequestObjectResult>(result);
        var err = Assert.IsType<GuidedViewErrorResponse>(badRequestResult.Value);
        Assert.Equal("invalid-save", err.Code);
        Assert.Equal("Invalid", err.Message);
    }

    [Fact]
    public async Task SaveGuidedViewOverride_ReturnsStatusCode413_OnTooLarge()
    {
        _authoringServiceMock.SaveChapterOverridesAsync(Arg.Any<GuidedViewSaveDto>(), Arg.Any<CancellationToken>())
            .Returns(GuidedViewAuthoringResult.TooLarge("too-large", "Too large"));

        var result = await _controller.SaveGuidedViewOverride(new GuidedViewSaveDto(), default);
        var statusCodeResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(413, statusCodeResult.StatusCode);
        var err = Assert.IsType<GuidedViewErrorResponse>(statusCodeResult.Value);
        Assert.Equal("too-large", err.Code);
        Assert.Equal("Too large", err.Message);
    }

    [Fact]
    public async Task SaveGuidedViewOverride_ReturnsConflict_OnConflict()
    {
        _authoringServiceMock.SaveChapterOverridesAsync(Arg.Any<GuidedViewSaveDto>(), Arg.Any<CancellationToken>())
            .Returns(GuidedViewAuthoringResult.Conflict("conflict", "Conflict"));

        var result = await _controller.SaveGuidedViewOverride(new GuidedViewSaveDto(), default);
        var conflictResult = Assert.IsType<ConflictObjectResult>(result);
        var err = Assert.IsType<GuidedViewErrorResponse>(conflictResult.Value);
        Assert.Equal("conflict", err.Code);
        Assert.Equal("Conflict", err.Message);
    }

    [Fact]
    public async Task SaveGuidedViewOverride_ReturnsStatusCode500_OnPersistenceFailure()
    {
        _authoringServiceMock.SaveChapterOverridesAsync(Arg.Any<GuidedViewSaveDto>(), Arg.Any<CancellationToken>())
            .Returns(GuidedViewAuthoringResult.PersistenceFailure("persistence-failure", "Failed"));

        var result = await _controller.SaveGuidedViewOverride(new GuidedViewSaveDto(), default);
        var statusCodeResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, statusCodeResult.StatusCode);
        var err = Assert.IsType<GuidedViewErrorResponse>(statusCodeResult.Value);
        Assert.Equal("persistence-failure", err.Code);
        Assert.Equal("Failed", err.Message);
    }

    [Fact]
    public async Task ImportGuidedViewOverride_ReturnsBadRequest_WhenFileNull()
    {
        var result = await _controller.ImportGuidedViewOverride(1, null, default);
        var badRequestResult = Assert.IsType<BadRequestObjectResult>(result);
        var err = Assert.IsType<GuidedViewErrorResponse>(badRequestResult.Value);
        Assert.Equal("invalid-manifest", err.Code);
        Assert.Equal("Upload is missing or empty.", err.Message);
    }

    [Fact]
    public async Task ImportGuidedViewOverride_ReturnsBadRequest_WhenFileEmpty()
    {
        var fileMock = Substitute.For<IFormFile>();
        fileMock.Length.Returns(0);
        var result = await _controller.ImportGuidedViewOverride(1, fileMock, default);
        var badRequestResult = Assert.IsType<BadRequestObjectResult>(result);
        var err = Assert.IsType<GuidedViewErrorResponse>(badRequestResult.Value);
        Assert.Equal("invalid-manifest", err.Code);
        Assert.Equal("Upload is missing or empty.", err.Message);
        fileMock.DidNotReceive().OpenReadStream();
    }

    [Fact]
    public async Task ImportGuidedViewOverride_Returns413_WhenFileTooLarge()
    {
        var fileMock = Substitute.For<IFormFile>();
        fileMock.Length.Returns(6 * 1024 * 1024); // Exceeds limit
        var result = await _controller.ImportGuidedViewOverride(1, fileMock, default);
        var objResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(413, objResult.StatusCode);
        var err = Assert.IsType<GuidedViewErrorResponse>(objResult.Value);
        Assert.Equal("upload-too-large", err.Code);
        Assert.Equal("Upload exceeds the size limit.", err.Message);
        fileMock.DidNotReceive().OpenReadStream();
    }

    [Fact]
    public async Task ExportGuidedViewOverride_ReturnsFile_OnSuccess()
    {
        var exportDto = new GuidedViewExportDto { FileBytes = new byte[1], ContentType = "application/json", FileName = "GuidedView.json" };
        _authoringServiceMock.ExportFileOverrideAsync(1, Arg.Any<CancellationToken>())
            .Returns(GuidedViewAuthoringResult.Success(exportDto));

        var result = await _controller.ExportGuidedViewOverride(1, default);
        var fileResult = Assert.IsType<FileContentResult>(result);
        Assert.Equal("application/json", fileResult.ContentType);
        Assert.Equal("GuidedView.json", fileResult.FileDownloadName);
    }
}
