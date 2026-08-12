using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Kavita.Models.Metadata.GuidedView;

public sealed record GuidedViewManifestDto(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("pages")] List<GuidedViewPageDto> Pages
)
{
    [JsonPropertyName("identity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GuidedViewManifestIdentityDto? Identity { get; init; }
}

public sealed record GuidedViewManifestIdentityDto(
    [property: JsonPropertyName("fileName")] string FileName,
    [property: JsonPropertyName("fileSize")] long FileSize,
    [property: JsonPropertyName("koreaderHash")] string? KoreaderHash,
    [property: JsonPropertyName("pageCount")] int PageCount
);

public sealed record GuidedViewPageDto(
    [property: JsonPropertyName("image")] string Image,
    [property: JsonPropertyName("panels")] List<GuidedViewPanelDto> Panels
);

public sealed record GuidedViewPanelDto(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("width")] double Width,
    [property: JsonPropertyName("height")] double Height
);

public sealed record GuidedViewCanonicalMetadata(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("pages")] List<GuidedViewCanonicalPage> Pages
);

public sealed record GuidedViewCanonicalPage(
    [property: JsonPropertyName("pageIndex")] int PageIndex,
    [property: JsonPropertyName("panels")] List<GuidedViewCanonicalPanel> Panels
);

public sealed record GuidedViewCanonicalPanel(
    [property: JsonPropertyName("x")] double X,
    [property: JsonPropertyName("y")] double Y,
    [property: JsonPropertyName("width")] double Width,
    [property: JsonPropertyName("height")] double Height
);
