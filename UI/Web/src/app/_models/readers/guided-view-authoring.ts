import { GuidedViewPanelDto } from './guided-view';

export enum GuidedViewSource {
  None = 0,
  Override = 1,
  Embedded = 2
}

export interface GuidedViewEditableChapterDto {
  chapterId: number;
  hasAnyOverride: boolean;
  files: GuidedViewEditableFileDto[];
}

export interface GuidedViewEditableFileDto {
  mangaFileId: number;
  displayFileName: string;
  globalPageStart: number;
  pageCount: number;
  pages: GuidedViewEditablePageDto[];
}

export interface GuidedViewEditablePageDto {
  globalPageIndex: number;
  localPageIndex: number;
  archiveImageName: string;
  panels: GuidedViewPanelDto[];
  source: GuidedViewSource;
}

export interface GuidedViewSaveDto {
  chapterId: number;
  files: GuidedViewSaveFileDto[];
}

export interface GuidedViewSaveFileDto {
  mangaFileId: number;
  pages: GuidedViewSavePageDto[];
}

export interface GuidedViewSavePageDto {
  globalPageIndex: number;
  panels: GuidedViewPanelDto[];
}

export interface GuidedViewErrorResponse {
  code: string;
  message: string;
}

export interface GuidedViewOperationDto {
  warnings: string[];
}
