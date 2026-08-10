using System.Collections.Generic;

namespace Kavita.Models.DTOs.Reader;

public enum GuidedViewSource
{
    None,
    Override,
    Embedded
}

public class GuidedViewEditableChapterDto
{
    public int ChapterId { get; set; }
    public bool HasAnyOverride { get; set; }
    public List<GuidedViewEditableFileDto> Files { get; set; } = [];
}

public class GuidedViewEditableFileDto
{
    public int MangaFileId { get; set; }
    public string DisplayFileName { get; set; } = string.Empty;
    public int GlobalPageStart { get; set; }
    public int PageCount { get; set; }
    public List<GuidedViewEditablePageDto> Pages { get; set; } = [];
}

public class GuidedViewEditablePageDto
{
    public int GlobalPageIndex { get; set; }
    public int LocalPageIndex { get; set; }
    public string ArchiveImageName { get; set; } = string.Empty;
    public List<GuidedViewPanelDto> Panels { get; set; } = [];
    public GuidedViewSource Source { get; set; }
}
