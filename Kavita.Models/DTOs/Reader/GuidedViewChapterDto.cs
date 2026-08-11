using System.Collections.Generic;

namespace Kavita.Models.DTOs.Reader;

public sealed record GuidedViewChapterDto
{
    public int ChapterId { get; init; }
    public IReadOnlyList<GuidedViewPageDto> Pages { get; init; } = [];
}
