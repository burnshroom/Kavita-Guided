namespace Kavita.Models.Metadata.GuidedView;

public sealed record GuidedViewParseResult(
    GuidedViewParseStatus Status,
    string? CanonicalJson = null,
    string? Error = null
);
