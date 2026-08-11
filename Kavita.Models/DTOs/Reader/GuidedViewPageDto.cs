using System.Collections.Generic;

namespace Kavita.Models.DTOs.Reader;

public sealed record GuidedViewPageDto
{
    public int PageIndex { get; init; }
    public IReadOnlyList<GuidedViewPanelDto> Panels { get; init; } = [];
}
