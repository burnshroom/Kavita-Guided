using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kavita.Common.Extensions;
using Kavita.Models.Entities;
using Kavita.Models.Metadata.GuidedView;
using Kavita.Services.Scanner;

namespace Kavita.Services.GuidedView;

public static class GuidedViewArchiveExtensions
{
    private const int MaxPages = 5_000;
    private const int MaxPanelsPerPage = 200;
    private const int MaxPanels = 20_000;

    public static string? ValidateManifestIdentity(MangaFile file, GuidedViewManifestIdentityDto? identity)
    {
        if (identity == null) return null;

        if (identity.PageCount != file.Pages)
        {
            return $"Manifest page count ({identity.PageCount}) does not match the archive page count ({file.Pages}).";
        }

        if (!string.IsNullOrWhiteSpace(identity.KoreaderHash) &&
            !string.IsNullOrWhiteSpace(file.KoreaderHash) &&
            !identity.KoreaderHash.Equals(file.KoreaderHash, StringComparison.OrdinalIgnoreCase))
        {
            return "Manifest archive fingerprint does not match this file.";
        }

        return null;
    }

    public static async Task<GuidedViewParseResult> ParseGuidedViewManifestStreamAsync(Stream stream, IEnumerable<string> allEntries, CancellationToken cancellationToken = default)
    {
        try
        {
            var manifest = await JsonSerializer.DeserializeAsync<GuidedViewManifestDto>(stream, cancellationToken: cancellationToken);
            if (manifest == null) return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null, "Deserialized manifest is null.");

            if (!string.Equals(manifest.Version, "1.0", StringComparison.Ordinal))
            {
                return new GuidedViewParseResult(GuidedViewParseStatus.UnsupportedVersion, null,
                    $"Unsupported Guided View manifest version '{manifest.Version}'.");
            }

            if (manifest.Pages == null)
            {
                return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null, "Manifest pages are required.");
            }

            if (manifest.Pages.Count > MaxPages)
            {
                return new GuidedViewParseResult(GuidedViewParseStatus.TooLarge, null,
                    $"Manifest exceeds the {MaxPages} page limit.");
            }

            var orderedEntriesResult = GetImageEntriesInReadingOrder(allEntries);
            if (orderedEntriesResult.Error != null)
            {
                return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null, orderedEntriesResult.Error);
            }

            var imageEntries = orderedEntriesResult.Entries;
            var imageIndex = imageEntries
                .Select((path, index) => (path, index))
                .ToDictionary(item => item.path, item => item.index, StringComparer.OrdinalIgnoreCase);

            var canonicalPages = new List<GuidedViewCanonicalPage>();
            var manifestPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var totalPanelCount = 0;

            foreach (var page in manifest.Pages)
            {
                if (page == null || page.Panels == null || !TryNormalizeEntryPath(page.Image, out var normalizedImage))
                {
                    return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null,
                        "Every manifest page must contain a safe relative image path and a panels array.");
                }

                if (!manifestPaths.Add(normalizedImage))
                {
                    return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null,
                        $"Manifest contains duplicate page path '{normalizedImage}'.");
                }

                if (page.Panels.Count > MaxPanelsPerPage)
                {
                    return new GuidedViewParseResult(GuidedViewParseStatus.TooLarge, null,
                        $"Page '{normalizedImage}' exceeds the {MaxPanelsPerPage} panel limit.");
                }

                totalPanelCount += page.Panels.Count;
                if (totalPanelCount > MaxPanels)
                {
                    return new GuidedViewParseResult(GuidedViewParseStatus.TooLarge, null,
                        $"Manifest exceeds the {MaxPanels} panel limit.");
                }

                if (!imageIndex.TryGetValue(normalizedImage, out var matchedIndex)) continue;

                var canonicalPanels = new List<GuidedViewCanonicalPanel>();
                foreach (var panel in page.Panels)
                {
                    if (!double.IsFinite(panel.X) || !double.IsFinite(panel.Y) || !double.IsFinite(panel.Width) || !double.IsFinite(panel.Height))
                        continue;
                    if (panel.X < 0 || panel.Y < 0 || panel.Width <= 0 || panel.Height <= 0)
                        continue;
                    if (panel.X + panel.Width > 1 || panel.Y + panel.Height > 1)
                        continue;

                    canonicalPanels.Add(new GuidedViewCanonicalPanel(panel.X, panel.Y, panel.Width, panel.Height));
                }

                if (canonicalPanels.Count > 0)
                {
                    canonicalPages.Add(new GuidedViewCanonicalPage(matchedIndex, canonicalPanels));
                }
            }

            var canonicalMetadata = new GuidedViewCanonicalMetadata(1, canonicalPages);
            var json = JsonSerializer.Serialize(canonicalMetadata);
            return new GuidedViewParseResult(GuidedViewParseStatus.Valid, json);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            return new GuidedViewParseResult(GuidedViewParseStatus.Invalid, null, ex.Message);
        }
    }

    internal static (List<string> Entries, string? Error) GetImageEntriesInReadingOrder(IEnumerable<string> allEntries)
    {
        var normalizedEntries = new List<string>();
        var uniqueEntries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in allEntries)
        {
            if (!TryNormalizeEntryPath(entry, out var normalizedEntry)) continue;
            if (Parser.HasBlacklistedFolderInPath(normalizedEntry) || !Parser.IsImage(normalizedEntry)) continue;

            if (!uniqueEntries.Add(normalizedEntry))
            {
                return ([], $"Archive contains duplicate image path '{normalizedEntry}'.");
            }

            normalizedEntries.Add(normalizedEntry);
        }

        return (normalizedEntries.OrderByNatural(path => path).ToList(), null);
    }

    internal static bool TryNormalizeEntryPath(string? path, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;

        var candidate = path.Replace('\\', '/').Trim();
        if (candidate.StartsWith('/') || Path.IsPathRooted(candidate)) return false;

        var segments = candidate.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment is "." or "..")) return false;

        normalizedPath = string.Join('/', segments);
        return true;
    }
}
