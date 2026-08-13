using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kavita.API.Database;
using Kavita.API.Repositories;
using Kavita.API.Services;
using Kavita.Models.Constants;
using Kavita.Models.DTOs.Archive;
using Kavita.Models.DTOs.Reader;
using Kavita.Models.Entities;
using Kavita.Services.GuidedView;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Kavita.Services.Tests.GuidedView;

public class GuidedViewAuthoringServiceTests
{
    private readonly IUnitOfWork _unitOfWorkMock = Substitute.For<IUnitOfWork>();
    private readonly IChapterRepository _chapterRepoMock = Substitute.For<IChapterRepository>();
    private readonly IMangaFileRepository _mangaFileRepoMock = Substitute.For<IMangaFileRepository>();
    private readonly IArchiveService _archiveServiceMock = Substitute.For<IArchiveService>();
    private readonly IGuidedViewSidecarService _sidecarServiceMock = Substitute.For<IGuidedViewSidecarService>();
    private readonly IGuidedViewValidator _validator = new GuidedViewValidator(NullLogger<GuidedViewValidator>.Instance);
    private readonly GuidedViewAuthoringService _service;

    public GuidedViewAuthoringServiceTests()
    {
        _unitOfWorkMock.ChapterRepository.Returns(_chapterRepoMock);
        _unitOfWorkMock.MangaFileRepository.Returns(_mangaFileRepoMock);
        _service = new GuidedViewAuthoringService(_unitOfWorkMock, _archiveServiceMock, _sidecarServiceMock, _validator, NullLogger<GuidedViewAuthoringService>.Instance);
    }

    // SAVE TESTS
    [Fact]
    public async Task Save_SingleFileSuccess()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto>
            {
                new GuidedViewSaveFileDto
                {
                    MangaFileId = 1,
                    Pages = new List<GuidedViewSavePageDto>
                    {
                        new GuidedViewSavePageDto
                        {
                            GlobalPageIndex = 0,
                            Panels = new List<GuidedViewPanelDto> { new GuidedViewPanelDto { X = 0, Y = 0, Width = 1, Height = 1 } }
                        }
                    }
                }
            }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        Assert.NotNull(System.Linq.Enumerable.First(chapter.Files).GuidedViewOverride);
        await _unitOfWorkMock.Received(1).CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_EmptyChapterAndEmptyRequest_SuccessNoMutation()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile>() };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto { ChapterId = 1, Files = new List<GuidedViewSaveFileDto>() };
        var res = await _service.SaveChapterOverridesAsync(request);

        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        await _unitOfWorkMock.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Save_EmptyChapterAndNonEmptyRequest_Invalid()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile>() };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto { ChapterId = 1, Files = new List<GuidedViewSaveFileDto> { new GuidedViewSaveFileDto { MangaFileId = 1 } } };
        var res = await _service.SaveChapterOverridesAsync(request);

        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Save_DuplicateFile_Invalid()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto>
            {
                new GuidedViewSaveFileDto { MangaFileId = 1, Pages = new List<GuidedViewSavePageDto>() },
                new GuidedViewSaveFileDto { MangaFileId = 1, Pages = new List<GuidedViewSavePageDto>() }
            }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Save_ForeignFile_Invalid()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto> { new GuidedViewSaveFileDto { MangaFileId = 2, Pages = new List<GuidedViewSavePageDto>() } }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Save_OmittedFileRevertsToNull()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10, GuidedViewOverride = "test" } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto { ChapterId = 1, Files = new List<GuidedViewSaveFileDto>() };
        var res = await _service.SaveChapterOverridesAsync(request);

        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        Assert.Null(System.Linq.Enumerable.First(chapter.Files).GuidedViewOverride);
    }

    [Fact]
    public async Task Save_EmptyListedFile_WritesEmptyManifest()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto { ChapterId = 1, Files = new List<GuidedViewSaveFileDto> { new GuidedViewSaveFileDto { MangaFileId = 1, Pages = new List<GuidedViewSavePageDto>() } } };
        var res = await _service.SaveChapterOverridesAsync(request);

        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        Assert.Equal("{\"version\":1,\"pages\":[]}", System.Linq.Enumerable.First(chapter.Files).GuidedViewOverride);
    }

    [Fact]
    public async Task Save_DuplicateGlobalPage_Invalid()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto>
            {
                new GuidedViewSaveFileDto
                {
                    MangaFileId = 1,
                    Pages = new List<GuidedViewSavePageDto>
                    {
                        new GuidedViewSavePageDto { GlobalPageIndex = 0, Panels = new List<GuidedViewPanelDto>() },
                        new GuidedViewSavePageDto { GlobalPageIndex = 0, Panels = new List<GuidedViewPanelDto>() }
                    }
                }
            }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Save_PageMappedToWrongFile_Invalid()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto>
            {
                new GuidedViewSaveFileDto
                {
                    MangaFileId = 1,
                    Pages = new List<GuidedViewSavePageDto>
                    {
                        new GuidedViewSavePageDto { GlobalPageIndex = 15, Panels = new List<GuidedViewPanelDto>() } // Out of bounds for this file
                    }
                }
            }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Save_InvalidPanel_Invalid()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto>
            {
                new GuidedViewSaveFileDto
                {
                    MangaFileId = 1,
                    Pages = new List<GuidedViewSavePageDto>
                    {
                        new GuidedViewSavePageDto { GlobalPageIndex = 0, Panels = new List<GuidedViewPanelDto> { new GuidedViewPanelDto { X = -1, Y = 0, Width = 1, Height = 1 } } }
                    }
                }
            }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Save_Exactly20000Panels_Success()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var panels = new List<GuidedViewPanelDto>();
        for (int i = 0; i < GuidedViewConstants.MaxGuidedViewPanels; i++) panels.Add(new GuidedViewPanelDto { X = 0, Y = 0, Width = 1, Height = 1 });

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto> { new GuidedViewSaveFileDto { MangaFileId = 1, Pages = new List<GuidedViewSavePageDto> { new GuidedViewSavePageDto { GlobalPageIndex = 0, Panels = panels } } } }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
    }

    [Fact]
    public async Task Save_Over20000Panels_Invalid()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10 } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        var panels = new List<GuidedViewPanelDto>();
        for (int i = 0; i < GuidedViewConstants.MaxGuidedViewPanels + 1; i++) panels.Add(new GuidedViewPanelDto { X = 0, Y = 0, Width = 1, Height = 1 });

        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files = new List<GuidedViewSaveFileDto> { new GuidedViewSaveFileDto { MangaFileId = 1, Pages = new List<GuidedViewSavePageDto> { new GuidedViewSavePageDto { GlobalPageIndex = 0, Panels = panels } } } }
        };

        var res = await _service.SaveChapterOverridesAsync(request);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Save_CommitExceptionRestoresAllPreviousOverridesAndReturnsPersistenceFailure()
    {
        var chapter = new Chapter { Id = 1, Range = "1", Files = new List<MangaFile> { new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 10, GuidedViewOverride = "prev" } } };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);

        _unitOfWorkMock.CommitAsync(Arg.Any<CancellationToken>()).Throws(new Exception("DB Error"));

        var request = new GuidedViewSaveDto { ChapterId = 1, Files = new List<GuidedViewSaveFileDto>() };
        var res = await _service.SaveChapterOverridesAsync(request);

        Assert.Equal(GuidedViewAuthoringStatus.PersistenceFailure, res.Status);
        Assert.Equal("prev", System.Linq.Enumerable.First(chapter.Files).GuidedViewOverride); // Restored
    }

    [Fact]
    public async Task Save_SidecarFailurePreservesDatabaseSaveAndReturnsWarning()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        var chapter = new Chapter { Id = 1, Range = "1", Files = [file] };
        _chapterRepoMock.GetChapterAsync(1, Arg.Any<ChapterIncludes>(), Arg.Any<CancellationToken>()).Returns(chapter);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = ["01.jpg"] });
        _sidecarServiceMock.WriteSidecarAsync(file, Arg.Any<byte[]>(), Arg.Any<CancellationToken>())
            .Returns("read-only library");
        var request = new GuidedViewSaveDto
        {
            ChapterId = 1,
            Files =
            [
                new GuidedViewSaveFileDto
                {
                    MangaFileId = 1,
                    Pages =
                    [
                        new GuidedViewSavePageDto
                        {
                            GlobalPageIndex = 0,
                            Panels = [new GuidedViewPanelDto { X = 0, Y = 0, Width = 1, Height = 1 }]
                        }
                    ]
                }
            ]
        };

        var result = await _service.SaveChapterOverridesAsync(request);

        Assert.Equal(GuidedViewAuthoringStatus.Success, result.Status);
        Assert.Equal(["read-only library"], result.Warnings);
        Assert.NotNull(file.GuidedViewOverride);
        await _unitOfWorkMock.Received(1).CommitAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_RemovesOverridesAndSidecars()
    {
        var first = new MangaFile { Id = 1, FilePath = "first.cbz", Pages = 1, GuidedViewOverride = "override" };
        var second = new MangaFile { Id = 2, FilePath = "second.cbz", Pages = 1 };
        var chapter = new Chapter { Id = 1, Range = "1", Files = [first, second] };
        _chapterRepoMock.GetChapterAsync(1, ChapterIncludes.Files, Arg.Any<CancellationToken>()).Returns(chapter);

        var result = await _service.DeleteChapterOverridesAsync(1);

        Assert.Equal(GuidedViewAuthoringStatus.Success, result.Status);
        Assert.Null(first.GuidedViewOverride);
        await _unitOfWorkMock.Received(1).CommitAsync(Arg.Any<CancellationToken>());
        await _sidecarServiceMock.Received(1).DeleteSidecarAsync(first, Arg.Any<CancellationToken>());
        await _sidecarServiceMock.Received(1).DeleteSidecarAsync(second, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Delete_CommitFailureRestoresPreviousOverrideAndKeepsSidecar()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = "previous" };
        var chapter = new Chapter { Id = 1, Range = "1", Files = [file] };
        _chapterRepoMock.GetChapterAsync(1, ChapterIncludes.Files, Arg.Any<CancellationToken>()).Returns(chapter);
        _unitOfWorkMock.CommitAsync(Arg.Any<CancellationToken>()).Throws(new Exception("DB Error"));

        var result = await _service.DeleteChapterOverridesAsync(1);

        Assert.Equal(GuidedViewAuthoringStatus.PersistenceFailure, result.Status);
        Assert.Equal("previous", file.GuidedViewOverride);
        await _sidecarServiceMock.DidNotReceive()
            .DeleteSidecarAsync(Arg.Any<MangaFile>(), Arg.Any<CancellationToken>());
    }

    // IMPORT TESTS
    [Fact]
    public async Task Import_PreservesDeterministicFirstMatchArchiveMapping()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 2 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        // Both "Folder/image.jpg" and "folder\Image.jpg" normalize and case-fold to the same key.
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "Folder/image.jpg", "folder\\Image.jpg" }, Error = null });

        var json = "{\"version\":\"1.0\",\"pages\":[{\"image\":\"folder/image.jpg\",\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);

        // It must map to pageIndex 0 (the first entry), not 1.
        Assert.Contains("\"pageIndex\":0", file.GuidedViewOverride);
        Assert.DoesNotContain("\"pageIndex\":1", file.GuidedViewOverride);
    }

    [Fact]
    public async Task Export_FailClosedOnInvalidArchiveImage()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[]}]}" };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);

        // Return an invalid archive entry (e.g. empty string or "../")
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "  " }, Error = null });

        var res = await _service.ExportFileOverrideAsync(1);
        Assert.Equal(GuidedViewAuthoringStatus.Conflict, res.Status);
        Assert.Equal("archive-entry-invalid", res.ErrorCode);
        Assert.Null(res.ExportPayload);
    }
    [Fact]
    public async Task Import_NestedPath_BackslashNormalization_CaseInsensitiveMatch_Success()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "Folder/image.jpg" } });

        var json = "{\"version\":\"1.0\",\"pages\":[{\"image\":\"folder\\\\Image.jpg\",\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        Assert.Contains("pageIndex\":0", file.GuidedViewOverride);
    }

    [Fact]
    public async Task Import_EmptyManifest_WritesEmpty()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var json = "{\"version\":\"1.0\",\"pages\":[]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        Assert.Equal("{\"version\":1,\"pages\":[]}", file.GuidedViewOverride);
    }

    [Fact]
    public async Task Import_IncorrectVersion_Invalid()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var json = "{\"version\":\"1.1\",\"pages\":[]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Import_RootedPath_Invalid()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var json = "{\"version\":\"1.0\",\"pages\":[{\"image\":\"/01.jpg\",\"panels\":[]}]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Import_DotSegment_Invalid()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var json = "{\"version\":\"1.0\",\"pages\":[{\"image\":\"../01.jpg\",\"panels\":[]}]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Import_UnknownImage_Invalid()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var json = "{\"version\":\"1.0\",\"pages\":[{\"image\":\"02.jpg\",\"panels\":[]}]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Import_DuplicateImageCaseInsensitively_Invalid()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1 };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var json = "{\"version\":\"1.0\",\"pages\":[{\"image\":\"01.jpg\",\"panels\":[]}, {\"image\":\"01.JPG\",\"panels\":[]}]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.Invalid, res.Status);
    }

    [Fact]
    public async Task Import_CommitExceptionRestoresPriorOverride()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = "prev" };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        _unitOfWorkMock.CommitAsync(Arg.Any<CancellationToken>()).Throws(new Exception("DB Error"));

        var json = "{\"version\":\"1.0\",\"pages\":[]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var res = await _service.ImportFileOverrideAsync(1, stream, stream.Length);
        Assert.Equal(GuidedViewAuthoringStatus.PersistenceFailure, res.Status);
        Assert.Equal("prev", file.GuidedViewOverride);
    }

    [Fact]
    public async Task Import_IdentityHashMismatch_ReturnsConflictWithoutMutation()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, KoreaderHash = "EXPECTED" };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = ["01.jpg"] });
        var json = "{\"version\":\"1.0\",\"identity\":{\"fileName\":\"test.cbz\",\"fileSize\":1,\"koreaderHash\":\"OTHER\",\"pageCount\":1},\"pages\":[]}";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var result = await _service.ImportFileOverrideAsync(1, stream, stream.Length);

        Assert.Equal(GuidedViewAuthoringStatus.Conflict, result.Status);
        Assert.Equal("archive-identity-mismatch", result.ErrorCode);
        Assert.Null(file.GuidedViewOverride);
        await _unitOfWorkMock.DidNotReceive().CommitAsync(Arg.Any<CancellationToken>());
    }

    // EXPORT TESTS
    [Fact]
    public async Task Export_OverridePreferred()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[]}]}", GuidedViewMetadata = "{\"version\":1,\"pages\":[]}" };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var res = await _service.ExportFileOverrideAsync(1);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        Assert.Contains("01.jpg", Encoding.UTF8.GetString(res.ExportPayload!.FileBytes));
        Assert.Equal("test.cbz.guidedview.json", res.ExportPayload.FileName);
        Assert.Equal("application/json", res.ExportPayload.ContentType);
        var json = Encoding.UTF8.GetString(res.ExportPayload.FileBytes);
        Assert.Contains("\"identity\"", json);
        Assert.Contains("\"pageCount\": 1", json);
    }

    [Fact]
    public async Task Export_EmbeddedFallback()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = null, GuidedViewMetadata = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[]}]}" };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var res = await _service.ExportFileOverrideAsync(1);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        Assert.Contains("01.jpg", Encoding.UTF8.GetString(res.ExportPayload!.FileBytes));
    }

    [Fact]
    public async Task Export_BothNullProducesEmptyManifest()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = null, GuidedViewMetadata = null };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);

        var res = await _service.ExportFileOverrideAsync(1);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        var json = Encoding.UTF8.GetString(res.ExportPayload!.FileBytes);
        Assert.Contains("\"pages\": []", json);
    }

    [Fact]
    public async Task Export_DuplicateCanonicalIndexFirstWins()
    {
        var file = new MangaFile { Id = 1, FilePath = "test.cbz", Pages = 1, GuidedViewOverride = "{\"version\":1,\"pages\":[{\"pageIndex\":0,\"panels\":[]},{\"pageIndex\":0,\"panels\":[{\"x\":0,\"y\":0,\"width\":1,\"height\":1}]}]}" };
        _mangaFileRepoMock.GetByIdTrackedAsync(1, Arg.Any<CancellationToken>()).Returns(file);
        _archiveServiceMock.GetReadingOrderImageEntriesAsync("test.cbz", Arg.Any<CancellationToken>())
            .Returns(new ArchiveImageEntriesResult { Entries = new List<string> { "01.jpg" } });

        var res = await _service.ExportFileOverrideAsync(1);
        Assert.Equal(GuidedViewAuthoringStatus.Success, res.Status);
        var json = Encoding.UTF8.GetString(res.ExportPayload!.FileBytes);
        // Only one page exported
        var occurrences = (json.Length - json.Replace("01.jpg", "").Length) / "01.jpg".Length;
        Assert.Equal(1, occurrences);
        Assert.DoesNotContain("\"x\":", json); // second was ignored
    }
}
