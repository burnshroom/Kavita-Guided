using System.Collections.Generic;
using System.Text.Json;
using Kavita.Models.Constants;
using Kavita.Models.DTOs.Reader;
using Kavita.Models.Entities;
using Microsoft.Extensions.Logging;
using GuidedViewCanonicalMetadata = Kavita.Models.Metadata.GuidedView.GuidedViewCanonicalMetadata;

namespace Kavita.Services.GuidedView;

public interface IGuidedViewValidator
{
    /// <summary>
    /// Validates canonical Guided View metadata for a file.
    /// Returns the parsed pages if valid.
    /// If invalid (e.g. malformed or violating constraints), returns null.
    /// </summary>
    List<GuidedViewPageDto>? ValidateCanonicalMetadata(MangaFile file, string? metadataJson);
}

public class GuidedViewValidator(ILogger<GuidedViewValidator> logger) : IGuidedViewValidator
{
    public List<GuidedViewPageDto>? ValidateCanonicalMetadata(MangaFile file, string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson))
        {
            return new List<GuidedViewPageDto>();
        }

        if (metadataJson.Length > GuidedViewConstants.MaxGuidedViewMetadataLength)
        {
            return null;
        }

        GuidedViewCanonicalMetadata? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<GuidedViewCanonicalMetadata>(metadataJson);
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Stored Guided View metadata for {FilePath} is invalid", file.FilePath);
            return null;
        }

        if (metadata is not { Version: 1, Pages: not null })
        {
            return null;
        }

        var resultPages = new List<GuidedViewPageDto>(metadata.Pages.Count);

        foreach (var page in metadata.Pages)
        {
            if (page?.Panels == null || page.PageIndex < 0 || page.PageIndex >= file.Pages)
            {
                return null;
            }

            var pagePanels = new List<GuidedViewPanelDto>(page.Panels.Count);
            foreach (var panel in page.Panels)
            {
                if (panel == null
                    || !double.IsFinite(panel.X) || !double.IsFinite(panel.Y)
                    || !double.IsFinite(panel.Width) || !double.IsFinite(panel.Height)
                    || panel.X < 0 || panel.Y < 0 || panel.Width <= 0 || panel.Height <= 0
                    || panel.X + panel.Width > 1 || panel.Y + panel.Height > 1)
                {
                    return null;
                }

                pagePanels.Add(new GuidedViewPanelDto
                {
                    X = panel.X,
                    Y = panel.Y,
                    Width = panel.Width,
                    Height = panel.Height
                });
            }

            resultPages.Add(new GuidedViewPageDto
            {
                PageIndex = page.PageIndex, // Store local page index here. Caller adjusts to global.
                Panels = pagePanels
            });
        }

        return resultPages;
    }
}
