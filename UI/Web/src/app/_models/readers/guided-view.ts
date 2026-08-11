export interface GuidedViewChapterDto {
  chapterId: number;
  pages: GuidedViewPageDto[];
}

export interface GuidedViewPageDto {
  pageIndex: number;
  panels: GuidedViewPanelDto[];
}

export interface GuidedViewPanelDto {
  x: number;
  y: number;
  width: number;
  height: number;
}
