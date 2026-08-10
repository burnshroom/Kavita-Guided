using System.Collections.Generic;

namespace Kavita.Models.DTOs.Reader;

public class GuidedViewSaveDto
{
    public int ChapterId { get; set; }
    public List<GuidedViewSaveFileDto> Files { get; set; } = [];
}

public class GuidedViewSaveFileDto
{
    public int MangaFileId { get; set; }
    public List<GuidedViewSavePageDto> Pages { get; set; } = [];
}

public class GuidedViewSavePageDto
{
    public int GlobalPageIndex { get; set; }
    public List<GuidedViewPanelDto> Panels { get; set; } = [];
}
