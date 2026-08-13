using System;
using System.IO;
using System.IO.Abstractions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kavita.API.Services;
using Kavita.Models.Constants;
using Kavita.Models.Entities;
using Kavita.Models.Metadata.GuidedView;
using Microsoft.Extensions.Logging;

namespace Kavita.Services.GuidedView;

public class GuidedViewSidecarService(
    IFileSystem fileSystem,
    IArchiveService archiveService,
    ILogger<GuidedViewSidecarService> logger) : IGuidedViewSidecarService
{
    public string GetSidecarPath(string archivePath) => archivePath + ".guidedview.json";

    public async Task<GuidedViewParseResult> ReadSidecarAsync(MangaFile file, CancellationToken ct = default)
    {
        var sidecarPath = GetSidecarPath(file.FilePath);
        if (!fileSystem.File.Exists(sidecarPath))
            return new GuidedViewParseResult(GuidedViewParseStatus.Missing);

        try
        {
            var fileInfo = fileSystem.FileInfo.New(sidecarPath);
            if (fileInfo.Length == 0)
                return Invalid(sidecarPath, "Sidecar is empty.");
            if (fileInfo.Length > GuidedViewConstants.MaxGuidedViewMetadataLength)
                return new GuidedViewParseResult(GuidedViewParseStatus.TooLarge, null, "Sidecar exceeds the metadata size limit.");

            var bytes = await fileSystem.File.ReadAllBytesAsync(sidecarPath, ct);
            GuidedViewManifestDto? manifest;
            try
            {
                manifest = JsonSerializer.Deserialize<GuidedViewManifestDto>(bytes);
            }
            catch (JsonException ex)
            {
                return Invalid(sidecarPath, ex.Message);
            }

            if (manifest == null) return Invalid(sidecarPath, "Sidecar manifest is null.");
            var identityError = GuidedViewArchiveExtensions.ValidateManifestIdentity(file, manifest.Identity);
            if (identityError != null) return Invalid(sidecarPath, identityError);

            var imageEntries = await archiveService.GetReadingOrderImageEntriesAsync(file.FilePath, ct);
            if (imageEntries.Error != null) return Invalid(sidecarPath, imageEntries.Error);

            await using var stream = new MemoryStream(bytes, writable: false);
            return await GuidedViewArchiveExtensions.ParseGuidedViewManifestStreamAsync(stream, imageEntries.Entries, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unable to read Guided View sidecar {SidecarPath}", sidecarPath);
            return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null, ex.Message);
        }
    }

    public async Task<string?> WriteSidecarAsync(MangaFile file, byte[] manifestBytes, CancellationToken ct = default)
    {
        var sidecarPath = GetSidecarPath(file.FilePath);
        var temporaryPath = sidecarPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await fileSystem.File.WriteAllBytesAsync(temporaryPath, manifestBytes, ct);
            fileSystem.File.Move(temporaryPath, sidecarPath, true);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Guided View was saved to the database but sidecar {SidecarPath} could not be written", sidecarPath);
            return $"Could not write portable sidecar for {fileSystem.Path.GetFileName(file.FilePath)}: {ex.Message}";
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryPath);
        }
    }

    public Task<string?> DeleteSidecarAsync(MangaFile file, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var sidecarPath = GetSidecarPath(file.FilePath);
        try
        {
            if (fileSystem.File.Exists(sidecarPath)) fileSystem.File.Delete(sidecarPath);
            return Task.FromResult<string?>(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Guided View override was removed from the database but sidecar {SidecarPath} could not be deleted", sidecarPath);
            return Task.FromResult<string?>($"Could not delete portable sidecar for {fileSystem.Path.GetFileName(file.FilePath)}: {ex.Message}");
        }
    }

    private GuidedViewParseResult Invalid(string sidecarPath, string error)
    {
        logger.LogWarning("Invalid Guided View sidecar {SidecarPath}: {Error}", sidecarPath, error);
        return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null, error);
    }

    private void TryDeleteTemporaryFile(string temporaryPath)
    {
        try
        {
            if (fileSystem.File.Exists(temporaryPath)) fileSystem.File.Delete(temporaryPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Unable to remove temporary Guided View sidecar {TemporaryPath}", temporaryPath);
        }
    }
}
