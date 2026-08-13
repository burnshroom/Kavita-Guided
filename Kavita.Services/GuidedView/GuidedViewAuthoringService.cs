using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kavita.API.Database;
using Kavita.API.Repositories;
using Kavita.API.Services;
using Kavita.Common.Extensions;
using Kavita.Models.Constants;
using Kavita.Models.DTOs.Reader;
using Kavita.Models.Entities;
using Kavita.Models.Metadata.GuidedView;
using Microsoft.Extensions.Logging;
using AuthorManifestDto = Kavita.Models.Metadata.GuidedView.GuidedViewManifestDto;
using AuthorPageDto = Kavita.Models.Metadata.GuidedView.GuidedViewPageDto;
using AuthorPanelDto = Kavita.Models.Metadata.GuidedView.GuidedViewPanelDto;
using ReaderPanelDto = Kavita.Models.DTOs.Reader.GuidedViewPanelDto;

namespace Kavita.Services.GuidedView;

public class GuidedViewAuthoringService(
    IUnitOfWork unitOfWork,
    IArchiveService archiveService,
    IGuidedViewSidecarService sidecarService,
    IGuidedViewValidator validator,
    ILogger<GuidedViewAuthoringService> logger) : IGuidedViewAuthoringService
{
    public async Task<GuidedViewAuthoringResult> SaveChapterOverridesAsync(GuidedViewSaveDto request, CancellationToken ct = default)
    {
        if (request == null) return GuidedViewAuthoringResult.Invalid("invalid-save", "Request is null.");

        var chapter = await unitOfWork.ChapterRepository.GetChapterAsync(request.ChapterId, ChapterIncludes.Files, ct);
        if (chapter == null)
            return GuidedViewAuthoringResult.NotFound("chapter-not-found", "Chapter not found.");

        if (chapter.Files == null || chapter.Files.Count == 0)
        {
            if (request.Files == null || request.Files.Count == 0)
                return GuidedViewAuthoringResult.Success();
            return GuidedViewAuthoringResult.Invalid("invalid-save", "Chapter has no files, but request contains files.");
        }

        if (request.Files == null)
            return GuidedViewAuthoringResult.Invalid("invalid-save", "Files collection is required.");

        var requestMangaFileIds = new HashSet<int>();
        var requestGlobalPageIndices = new HashSet<int>();
        long totalPanels = 0;

        foreach (var reqFile in request.Files)
        {
            if (reqFile == null) return GuidedViewAuthoringResult.Invalid("invalid-save", "File entry cannot be null.");
            if (!requestMangaFileIds.Add(reqFile.MangaFileId))
                return GuidedViewAuthoringResult.Invalid("invalid-save", $"Duplicate MangaFileId {reqFile.MangaFileId} in request.");

            if (reqFile.Pages == null)
                return GuidedViewAuthoringResult.Invalid("invalid-save", "Pages collection is required.");

            foreach (var reqPage in reqFile.Pages)
            {
                if (reqPage == null) return GuidedViewAuthoringResult.Invalid("invalid-save", "Page entry cannot be null.");
                if (!requestGlobalPageIndices.Add(reqPage.GlobalPageIndex))
                    return GuidedViewAuthoringResult.Invalid("invalid-save", $"Duplicate GlobalPageIndex {reqPage.GlobalPageIndex} in request.");

                if (reqPage.Panels == null)
                    return GuidedViewAuthoringResult.Invalid("invalid-save", "Panels collection is required.");

                totalPanels += reqPage.Panels.Count;
                if (totalPanels > GuidedViewConstants.MaxGuidedViewPanels)
                    return GuidedViewAuthoringResult.Invalid("invalid-save", $"Total panels across the chapter exceeds the limit of {GuidedViewConstants.MaxGuidedViewPanels}.");

                foreach (var panel in reqPage.Panels)
                {
                    if (panel == null || !validator.IsValidPanel(panel.X, panel.Y, panel.Width, panel.Height))
                        return GuidedViewAuthoringResult.Invalid("invalid-save", $"Invalid panel dimensions/coordinates in GlobalPageIndex {reqPage.GlobalPageIndex}.");
                }
            }
        }

        var sortedFiles = chapter.Files.OrderByNatural(f => f.FilePath).ToList();
        var fileToRequestFile = request.Files.ToDictionary(f => f.MangaFileId);

        foreach (var reqFileId in requestMangaFileIds)
        {
            if (!sortedFiles.Any(f => f.Id == reqFileId))
                return GuidedViewAuthoringResult.Invalid("invalid-save", $"Requested MangaFileId {reqFileId} does not belong to the chapter.");
        }

        var fileOverrides = new Dictionary<int, string?>();
        long pageOffset = 0;

        foreach (var file in sortedFiles)
        {
            if (file.Pages < 0 || pageOffset + file.Pages > int.MaxValue)
                return GuidedViewAuthoringResult.Conflict("invalid-save", "Invalid page count.");

            if (fileToRequestFile.TryGetValue(file.Id, out var reqFile))
            {
                if (reqFile.Pages.Count == 0)
                {
                    fileOverrides[file.Id] = "{\"version\":1,\"pages\":[]}";
                }
                else
                {
                    var canonicalPages = new List<GuidedViewCanonicalPage>();
                    // deterministic ordering by global page index
                    foreach (var reqPage in reqFile.Pages.OrderBy(p => p.GlobalPageIndex))
                    {
                        if (reqPage.GlobalPageIndex < pageOffset || reqPage.GlobalPageIndex >= pageOffset + file.Pages)
                            return GuidedViewAuthoringResult.Invalid("invalid-save", $"GlobalPageIndex {reqPage.GlobalPageIndex} does not map to MangaFile {file.Id}.");

                        var canonicalPanels = reqPage.Panels.Select(p => new GuidedViewCanonicalPanel(p.X, p.Y, p.Width, p.Height)).ToList();
                        canonicalPages.Add(new GuidedViewCanonicalPage((int)(reqPage.GlobalPageIndex - pageOffset), canonicalPanels));
                    }

                    var canonicalMetadata = new GuidedViewCanonicalMetadata(1, canonicalPages);
                    var json = JsonSerializer.Serialize(canonicalMetadata);

                    if (json.Length > GuidedViewConstants.MaxGuidedViewMetadataLength)
                        return GuidedViewAuthoringResult.TooLarge("upload-too-large", $"Serialized canonical metadata for MangaFile {file.Id} exceeds the size limit.");

                    fileOverrides[file.Id] = json;
                }
            }
            else
            {
                fileOverrides[file.Id] = null;
            }

            pageOffset += file.Pages;
        }

        var previousOverrides = new Dictionary<int, string?>();
        foreach (var file in sortedFiles)
        {
            previousOverrides[file.Id] = file.GuidedViewOverride;
            file.GuidedViewOverride = fileOverrides[file.Id];
        }

        try
        {
            await unitOfWork.CommitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to commit GuidedView override changes.");
            foreach (var file in sortedFiles)
            {
                file.GuidedViewOverride = previousOverrides[file.Id];
            }
            return GuidedViewAuthoringResult.PersistenceFailure("persistence-failure", "Failed to save changes due to a database error.");
        }

        var warnings = new List<string>();
        foreach (var file in sortedFiles)
        {
            var warning = file.GuidedViewOverride == null
                ? await sidecarService.DeleteSidecarAsync(file, ct)
                : await WriteCurrentSidecarAsync(file, ct);
            if (warning != null) warnings.Add(warning);
        }

        return GuidedViewAuthoringResult.Success(warnings);
    }

    public async Task<GuidedViewAuthoringResult> DeleteChapterOverridesAsync(int chapterId, CancellationToken ct = default)
    {
        var chapter = await unitOfWork.ChapterRepository.GetChapterAsync(chapterId, ChapterIncludes.Files, ct);
        if (chapter == null)
            return GuidedViewAuthoringResult.NotFound("chapter-not-found", "Chapter not found.");

        if (chapter.Files == null || chapter.Files.Count == 0)
            return GuidedViewAuthoringResult.Success();

        var changedFiles = chapter.Files.Where(file => file.GuidedViewOverride != null).ToList();
        var previousOverrides = changedFiles.ToDictionary(file => file.Id, file => file.GuidedViewOverride);
        foreach (var file in changedFiles) file.GuidedViewOverride = null;

        if (changedFiles.Count > 0)
        {
            try
            {
                await unitOfWork.CommitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to remove Guided View overrides.");
                foreach (var file in changedFiles)
                {
                    file.GuidedViewOverride = previousOverrides[file.Id];
                }
                return GuidedViewAuthoringResult.PersistenceFailure("persistence-failure", "Failed to remove overrides due to a database error.");
            }
        }

        var warnings = new List<string>();
        foreach (var file in chapter.Files)
        {
            var warning = await sidecarService.DeleteSidecarAsync(file, ct);
            if (warning != null) warnings.Add(warning);
        }

        return GuidedViewAuthoringResult.Success(warnings);
    }

    public async Task<GuidedViewAuthoringResult> ImportFileOverrideAsync(int mangaFileId, Stream fileStream, long fileLength, CancellationToken ct = default)
    {
        if (fileLength == 0)
            return GuidedViewAuthoringResult.Invalid("invalid-manifest", "Upload is missing or empty.");

        if (fileLength > GuidedViewConstants.MaxGuidedViewMetadataLength)
            return GuidedViewAuthoringResult.TooLarge("upload-too-large", "Upload exceeds the size limit.");

        var file = await unitOfWork.MangaFileRepository.GetByIdTrackedAsync(mangaFileId, ct);
        if (file == null)
            return GuidedViewAuthoringResult.NotFound("manga-file-not-found", "MangaFile not found.");

        var imageEntriesResult = await archiveService.GetReadingOrderImageEntriesAsync(file.FilePath, ct);
        if (imageEntriesResult == null)
            return GuidedViewAuthoringResult.Conflict("archive-unreadable", "Archive image entries could not be resolved.");
        if (imageEntriesResult.Error != null)
            return GuidedViewAuthoringResult.Conflict("archive-unreadable", $"Archive mapping error: {imageEntriesResult.Error}");

        var archiveImages = imageEntriesResult.Entries;
        if (archiveImages.Count != file.Pages)
            return GuidedViewAuthoringResult.Conflict("archive-page-count-mismatch", $"Archive image-entry count ({archiveImages.Count}) does not match stored page count ({file.Pages}).");

        AuthorManifestDto? manifest;
        try
        {
            manifest = await JsonSerializer.DeserializeAsync<AuthorManifestDto>(fileStream, cancellationToken: ct);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Failed to parse imported Guided View manifest.");
            return GuidedViewAuthoringResult.Invalid("invalid-manifest", "Invalid JSON format.");
        }

        if (manifest == null)
            return GuidedViewAuthoringResult.Invalid("invalid-manifest", "Manifest is null.");

        if (manifest.Version != "1.0")
            return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Unsupported version: {manifest.Version}. Expected '1.0'.");

        if (manifest.Pages == null)
            return GuidedViewAuthoringResult.Invalid("invalid-manifest", "Pages collection is required.");

        var identityError = GuidedViewArchiveExtensions.ValidateManifestIdentity(file, manifest.Identity);
        if (identityError != null)
            return GuidedViewAuthoringResult.Conflict("archive-identity-mismatch", identityError);

        if (manifest.Pages.Count > GuidedViewConstants.MaxGuidedViewPagesPerManifest)
            return GuidedViewAuthoringResult.Invalid("invalid-manifest", "Exceeds maximum of " + GuidedViewConstants.MaxGuidedViewPagesPerManifest + " pages.");

        var archiveImagesMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < archiveImages.Count; i++)
        {
            if (GuidedViewArchiveExtensions.TryNormalizeEntryPath(archiveImages[i], out var normalized))
            {
                archiveImagesMap.TryAdd(normalized, i);
            }
        }

        var canonicalPages = new List<GuidedViewCanonicalPage>();
        var seenImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalPanels = 0;

        foreach (var page in manifest.Pages)
        {
            if (page == null) return GuidedViewAuthoringResult.Invalid("invalid-manifest", "Page cannot be null.");
            if (!GuidedViewArchiveExtensions.TryNormalizeEntryPath(page.Image, out var normalizedImage))
                return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Unsafe or empty image path rejected: {page.Image}");

            if (!seenImages.Add(normalizedImage))
                return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Duplicate image path rejected: {page.Image}");

            if (!archiveImagesMap.TryGetValue(normalizedImage, out int localIndex))
                return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Unknown image path rejected: {page.Image}");

            if (page.Panels == null)
                return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Panels collection is required for image {page.Image}.");

            if (page.Panels.Count > GuidedViewConstants.MaxGuidedViewPanelsPerPage)
                return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Exceeds maximum of " + GuidedViewConstants.MaxGuidedViewPanelsPerPage + " panels per page for image {page.Image}.");

            totalPanels += page.Panels.Count;
            if (totalPanels > GuidedViewConstants.MaxGuidedViewPanels)
                return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Total panels exceeds the limit of {GuidedViewConstants.MaxGuidedViewPanels}.");

            var canonicalPanels = new List<GuidedViewCanonicalPanel>();
            foreach (var panel in page.Panels)
            {
                if (panel == null || !validator.IsValidPanel(panel.X, panel.Y, panel.Width, panel.Height))
                    return GuidedViewAuthoringResult.Invalid("invalid-manifest", $"Invalid panel dimensions/coordinates in image {page.Image}.");
                canonicalPanels.Add(new GuidedViewCanonicalPanel(panel.X, panel.Y, panel.Width, panel.Height));
            }

            canonicalPages.Add(new GuidedViewCanonicalPage(localIndex, canonicalPanels));
        }

        var previousOverride = file.GuidedViewOverride;
        if (manifest.Pages.Count == 0)
        {
            file.GuidedViewOverride = "{\"version\":1,\"pages\":[]}";
        }
        else
        {
            var canonicalMetadata = new GuidedViewCanonicalMetadata(1, canonicalPages);
            var json = JsonSerializer.Serialize(canonicalMetadata);

            if (json.Length > GuidedViewConstants.MaxGuidedViewMetadataLength)
                return GuidedViewAuthoringResult.TooLarge("upload-too-large", "Serialized canonical metadata exceeds the size limit.");

            file.GuidedViewOverride = json;
        }

        try
        {
            await unitOfWork.CommitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to commit GuidedView import override.");
            file.GuidedViewOverride = previousOverride;
            return GuidedViewAuthoringResult.PersistenceFailure("persistence-failure", "Failed to save changes due to a database error.");
        }

        var sidecarWarning = await WriteCurrentSidecarAsync(file, ct);
        return sidecarWarning == null
            ? GuidedViewAuthoringResult.Success()
            : GuidedViewAuthoringResult.Success([sidecarWarning]);
    }

    public async Task<GuidedViewAuthoringResult> ExportFileOverrideAsync(int mangaFileId, CancellationToken ct = default)
    {
        var file = await unitOfWork.MangaFileRepository.GetByIdTrackedAsync(mangaFileId, ct);
        if (file == null)
            return GuidedViewAuthoringResult.NotFound("manga-file-not-found", "MangaFile not found.");

        return await BuildExportPayloadAsync(file, file.GuidedViewOverride ?? file.GuidedViewMetadata, ct);
    }

    private async Task<string?> WriteCurrentSidecarAsync(MangaFile file, CancellationToken ct)
    {
        var exportResult = await BuildExportPayloadAsync(file, file.GuidedViewOverride, ct);
        if (exportResult.Status != GuidedViewAuthoringStatus.Success || exportResult.ExportPayload == null)
        {
            var reason = exportResult.SafeMessage ?? "Unable to generate the portable manifest.";
            logger.LogWarning("Guided View was saved to the database but no sidecar was written for {FilePath}: {Reason}", file.FilePath, reason);
            return $"Could not create portable sidecar for {Path.GetFileName(file.FilePath)}: {reason}";
        }

        return await sidecarService.WriteSidecarAsync(file, exportResult.ExportPayload.FileBytes, ct);
    }

    private async Task<GuidedViewAuthoringResult> BuildExportPayloadAsync(MangaFile file, string? sourceJson, CancellationToken ct)
    {
        var identity = new GuidedViewManifestIdentityDto(
            Path.GetFileName(file.FilePath),
            file.Bytes,
            file.KoreaderHash,
            file.Pages);

        if (sourceJson == null)
        {
            var emptyManifest = new AuthorManifestDto("1.0", new List<AuthorPageDto>()) { Identity = identity };
            var emptyBytes = JsonSerializer.SerializeToUtf8Bytes(emptyManifest, new JsonSerializerOptions { WriteIndented = true });
            return GuidedViewAuthoringResult.Success(new GuidedViewExportDto
            {
                FileBytes = emptyBytes,
                FileName = GetPortableFileName(file),
                ContentType = "application/json"
            });
        }

        var parsedPages = validator.ValidateCanonicalMetadata(file, sourceJson);
        if (parsedPages == null)
        {
            return GuidedViewAuthoringResult.Conflict("stale-canonical-index", "Stored canonical override is malformed or invalid.");
        }

        var imageEntriesResult = await archiveService.GetReadingOrderImageEntriesAsync(file.FilePath, ct);
        if (imageEntriesResult == null)
            return GuidedViewAuthoringResult.Conflict("archive-unreadable", "Archive image entries could not be resolved.");
        if (imageEntriesResult.Error != null)
            return GuidedViewAuthoringResult.Conflict("archive-unreadable", $"Archive mapping error: {imageEntriesResult.Error}");

        var archiveImages = imageEntriesResult.Entries;
        if (archiveImages.Count != file.Pages)
            return GuidedViewAuthoringResult.Conflict("archive-page-count-mismatch", $"Archive image-entry count ({archiveImages.Count}) does not match stored page count ({file.Pages}).");

        var manifestPages = new List<AuthorPageDto>();
        var seenLocalIndices = new HashSet<int>();

        foreach (var page in parsedPages)
        {
            if (!seenLocalIndices.Add(page.PageIndex)) continue; // first-entry wins

            if (page.PageIndex < 0 || page.PageIndex >= archiveImages.Count)
                return GuidedViewAuthoringResult.Conflict("stale-canonical-index", $"Stored canonical override has out-of-bounds page index: {page.PageIndex}.");

            if (!GuidedViewArchiveExtensions.TryNormalizeEntryPath(archiveImages[page.PageIndex], out var normalizedImage))
            {
                return GuidedViewAuthoringResult.Conflict("archive-entry-invalid", $"Cannot map canonical page {page.PageIndex} to a valid archive image path.");
            }

            var manifestPanels = page.Panels?.Select(p => new AuthorPanelDto(p.X, p.Y, p.Width, p.Height)).ToList() ?? new List<AuthorPanelDto>();
            manifestPages.Add(new AuthorPageDto(normalizedImage, manifestPanels));
        }

        var manifest = new AuthorManifestDto("1.0", manifestPages) { Identity = identity };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true });

        var exportDto = new GuidedViewExportDto
        {
            FileBytes = bytes,
            FileName = GetPortableFileName(file),
            ContentType = "application/json"
        };

        return GuidedViewAuthoringResult.Success(exportDto);
    }

    private static string GetPortableFileName(MangaFile file) => Path.GetFileName(file.FilePath) + ".guidedview.json";
}
