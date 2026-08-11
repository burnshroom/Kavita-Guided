import {
  ChangeDetectorRef,
  Component,
  ElementRef,
  HostListener,
  inject,
  input,
  OnInit,
  ViewChild,
  DestroyRef
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NgbActiveModal } from '@ng-bootstrap/ng-bootstrap';
import { MangaReaderService } from '../../_service/manga-reader.service';
import { ReaderService } from 'src/app/_services/reader.service';
import { ToastrService } from 'ngx-toastr';
import { HttpErrorResponse } from '@angular/common/http';
import { finalize } from 'rxjs/operators';
import { ConfirmService } from 'src/app/shared/confirm.service';
import {
  GuidedViewEditableChapterDto,
  GuidedViewEditableFileDto,
  GuidedViewEditablePageDto,
  GuidedViewSaveDto,
  GuidedViewSource
} from 'src/app/_models/readers/guided-view-authoring';
import { GuidedViewPanelDto } from 'src/app/_models/readers/guided-view';
import { TranslocoDirective, TranslocoService } from '@jsverse/transloco';
import { SAVER } from 'src/app/_providers/saver.provider';
@Component({
  selector: 'app-guided-editor',
  standalone: true,
  imports: [CommonModule, TranslocoDirective],
  templateUrl: './guided-editor.component.html',
  styleUrls: ['./guided-editor.component.scss']
})
export class GuidedEditorComponent implements OnInit {
  chapterId = input.required<number>();
  initialPage = input<number>(0);

  private readonly activeModal = inject(NgbActiveModal);
  private readonly mangaReaderService = inject(MangaReaderService);
  private readonly readerService = inject(ReaderService);
  private readonly toastr = inject(ToastrService);
  private readonly confirmService = inject(ConfirmService);
  private readonly translocoService = inject(TranslocoService);
  private readonly saver = inject(SAVER);
  private readonly destroyRef = inject(DestroyRef);
  private readonly cdRef = inject(ChangeDetectorRef);

  @ViewChild('imageStage', { static: false }) imageStage!: ElementRef<HTMLImageElement>;
  @ViewChild('fileInput', { static: false }) fileInput!: ElementRef<HTMLInputElement>;

  private _stageContainer!: ElementRef<HTMLElement>;
  @ViewChild('stageContainer', { static: false })
  set stageContainer(element: ElementRef<HTMLElement>) {
    if (this._stageContainer?.nativeElement === element?.nativeElement) return;

    if (this.resizeObserver && this._stageContainer) {
      this.resizeObserver.disconnect();
    }

    this._stageContainer = element;

    if (this.resizeObserver && this._stageContainer) {
      this.resizeObserver.observe(this._stageContainer.nativeElement);
      this.calculateFitDimensions();
      this.cdRef.detectChanges();
    }
  }
  get stageContainer(): ElementRef<HTMLElement> {
    return this._stageContainer;
  }

  renderedWidth = 0;
  renderedHeight = 0;
  naturalWidth = 0;
  naturalHeight = 0;

  private resizeObserver: ResizeObserver | null = null;

  draft: GuidedViewEditableChapterDto | null = null;

  currentFileIndex = 0;
  currentPageIndex = 0; // Local index within file

  selectedPanelIndex: number | null = null;

  private baselineData: string = '';

  get isDirty(): boolean {
    return this.baselineData !== '' && this.baselineData !== JSON.stringify(this.getCleanSaveDto());
  }

  isLoading = false;
  isSaving = false;
  isImporting = false;
  isReverting = false;
  isExporting = false;
  isConfirming = false;

  get isOperationActive(): boolean {
    return this.isLoading || this.isSaving || this.isImporting || this.isReverting || this.isExporting || this.isConfirming;
  }

  hasMadeChangesInSession = false; // To return true if anything was saved/reverted/imported

  imageLoaded = false;
  imageFailed = false;

  private resetSizingState() {
    this.imageLoaded = false;
    this.imageFailed = false;
    this.naturalWidth = 0;
    this.naturalHeight = 0;
    this.renderedWidth = 0;
    this.renderedHeight = 0;
  }

  get hasData(): boolean {
    return this.currentFile !== null && this.currentPage !== null;
  }

  // Drawing state
  isDrawing = false;
  drawStartX = 0;
  drawStartY = 0;
  currentDrawRect: { x: number, y: number, width: number, height: number } | null = null;

  // Moving state
  isMoving = false;
  moveStartX = 0;
  moveStartY = 0;
  originalPanelRect: GuidedViewPanelDto | null = null;

  // Resizing state
  isResizing = false;
  resizeHandle: 'nw' | 'ne' | 'sw' | 'se' | null = null;

  ngOnInit(): void {
    this.resizeObserver = new ResizeObserver(() => {
      this.calculateFitDimensions();
      this.cdRef.detectChanges();
    });
    this.destroyRef.onDestroy(() => {
      if (this.resizeObserver) {
        this.resizeObserver.disconnect();
      }
    });
    this.loadData(this.initialPage());
  }

  loadData(preferredGlobalPage?: number) {
    if (this.isLoading) return;
    this.cancelInteraction();
    this.isLoading = true;

    this.mangaReaderService.getEditableGuidedView(this.chapterId()).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.isLoading = false)
    ).subscribe({
      next: (data) => {
        this.cancelInteraction();
        this.draft = JSON.parse(JSON.stringify(data));
        this.baselineData = JSON.stringify(this.getCleanSaveDto());

        this.currentFileIndex = 0;
        this.currentPageIndex = 0;
        this.selectedPanelIndex = null;
        this.resetSizingState();

        if (preferredGlobalPage !== undefined) {
          this.navigateToGlobalPage(preferredGlobalPage);
        } else if (this.initialPage() !== undefined) {
          this.navigateToGlobalPage(this.initialPage());
        }
      },
      error: (err) => {
        this.showError(this.translocoService.translate('guided-editor.load-failed'), err);
      }
    });
  }

  get currentFile(): GuidedViewEditableFileDto | null {
    if (!this.draft || !this.draft.files.length || this.currentFileIndex < 0 || this.currentFileIndex >= this.draft.files.length) return null;
    return this.draft.files[this.currentFileIndex] ?? null;
  }

  get currentPage(): GuidedViewEditablePageDto | null {
    const file = this.currentFile;
    if (!file || !file.pages.length || this.currentPageIndex < 0 || this.currentPageIndex >= file.pages.length) return null;
    return file.pages[this.currentPageIndex] ?? null;
  }

  get currentPanels(): GuidedViewPanelDto[] {
    return this.currentPage?.panels || [];
  }

  get imageUrl(): string {
    const page = this.currentPage;
    if (!page) return '';
    return this.readerService.getPageUrl(this.chapterId(), page.globalPageIndex);
  }

  onImageLoad(event: Event) {
    const img = event.target as HTMLImageElement;
    this.naturalWidth = img.naturalWidth;
    this.naturalHeight = img.naturalHeight;
    this.calculateFitDimensions();
    this.imageLoaded = true;
    this.imageFailed = false;
  }

  calculateFitDimensions() {
    if (!this.naturalWidth || !this.naturalHeight || !this.stageContainer) return;

    const inset = 12; // Provide a small fitting inset to avoid clipping resize handles
    const stageWidth = Math.max(0, this.stageContainer.nativeElement.clientWidth - (inset * 2));
    const stageHeight = Math.max(0, this.stageContainer.nativeElement.clientHeight - (inset * 2));

    if (stageWidth === 0 || stageHeight === 0) return;

    const scale = Math.min(stageWidth / this.naturalWidth, stageHeight / this.naturalHeight);

    this.renderedWidth = this.naturalWidth * scale;
    this.renderedHeight = this.naturalHeight * scale;
  }

  onImageError() {
    this.cancelInteraction();
    this.resetSizingState();
    this.imageFailed = true;
  }

  get sourceName(): string {
    const src = this.currentPage?.source;
    if (src === GuidedViewSource.Override) return 'Override';
    if (src === GuidedViewSource.Embedded) return 'Embedded';
    return 'None';
  }

  navigateToGlobalPage(globalPage: number) {
    if (!this.draft) return;
    for (let f = 0; f < this.draft.files.length; f++) {
      const file = this.draft.files[f];
      for (let p = 0; p < file.pages.length; p++) {
        if (file.pages[p].globalPageIndex === globalPage) {
          this.cancelInteraction();
          this.currentFileIndex = f;
          this.currentPageIndex = p;
          this.selectedPanelIndex = null;
          this.resetSizingState();
          return;
        }
      }
    }
  }

  prevPage() {
    if (this.isOperationActive) return;
    if (this.isInteractionActive()) this.cancelInteraction();

    if (this.currentPageIndex > 0) {
      this.currentPageIndex--;
      this.selectedPanelIndex = null;
      this.resetSizingState();
    } else if (this.currentFileIndex > 0) {
      this.currentFileIndex--;
      const file = this.draft!.files[this.currentFileIndex];
      this.currentPageIndex = file.pages.length - 1;
      this.selectedPanelIndex = null;
      this.resetSizingState();
    }
  }

  nextPage() {
    if (this.isOperationActive) return;
    if (this.isInteractionActive()) this.cancelInteraction();

    if (!this.currentFile) return;
    if (this.currentPageIndex < this.currentFile.pages.length - 1) {
      this.currentPageIndex++;
      this.selectedPanelIndex = null;
      this.resetSizingState();
    } else if (this.currentFileIndex < this.draft!.files.length - 1) {
      this.currentFileIndex++;
      this.currentPageIndex = 0;
      this.selectedPanelIndex = null;
      this.resetSizingState();
    }
  }

  onFileChange(event: Event) {
    if (this.isOperationActive) return;
    this.cancelInteraction();
    const select = event.target as HTMLSelectElement;
    this.currentFileIndex = parseInt(select.value, 10);
    this.currentPageIndex = 0;
    this.selectedPanelIndex = null;
    this.resetSizingState();
  }

  // Pointer tracking
  activePointerId: number | null = null;
  captureElement: HTMLElement | null = null;

  isInteractionActive(): boolean {
    return this.isDrawing || this.isMoving || this.isResizing;
  }

  cancelInteraction() {
    if (this.isMoving || this.isResizing) {
      if (this.originalPanelRect && this.selectedPanelIndex !== null && this.currentPanels[this.selectedPanelIndex]) {
        const panel = this.currentPanels[this.selectedPanelIndex];
        panel.x = this.originalPanelRect.x;
        panel.y = this.originalPanelRect.y;
        panel.width = this.originalPanelRect.width;
        panel.height = this.originalPanelRect.height;
      }
    }

    if (this.captureElement && this.activePointerId !== null) {
      try { this.captureElement.releasePointerCapture(this.activePointerId); } catch {}
    }

    this.isDrawing = false;
    this.isMoving = false;
    this.isResizing = false;
    this.currentDrawRect = null;
    this.originalPanelRect = null;
    this.resizeHandle = null;
    this.activePointerId = null;
    this.captureElement = null;
  }

  @HostListener('window:keydown.escape')
  onEscape() {
    if (this.isInteractionActive()) {
      this.cancelInteraction();
    } else {
      this.closeModal();
    }
  }

  @HostListener('window:keydown.delete', ['$event'])
  @HostListener('window:keydown.backspace', ['$event'])
  onDeleteKey(event: Event) {
    if (this.selectedPanelIndex !== null && !this.isInteractionActive()) {
      const target = event.target as HTMLElement;
      if (target.tagName !== 'INPUT' && target.tagName !== 'TEXTAREA' && target.tagName !== 'BUTTON') {
        this.deletePanel();
        event.preventDefault();
      }
    }
  }

  // Pointer events on the stage
  onPointerDown(event: PointerEvent) {
    if (this.isOperationActive) return;
    // Only left click or primary touch
    if (!event.isPrimary || (event.pointerType === 'mouse' && event.button !== 0)) return;

    const target = event.target as HTMLElement;
    if (target.classList.contains('resize-handle')) {
      // Handled by resize pointerdown
      return;
    }
    if (target.classList.contains('panel-overlay')) {
      // Handled by panel pointerdown
      return;
    }

    // Start drawing
    if (!this.imageLoaded || this.imageFailed) return;

    const rect = this.imageStage.nativeElement.getBoundingClientRect();
    if (!Number.isFinite(rect.width) || rect.width <= 0 || !Number.isFinite(rect.height) || rect.height <= 0) return;

    const coords = this.getNormalizedCoordinates(event);
    if (!coords) return;

    event.preventDefault();
    this.captureElement = this.imageStage.nativeElement;
    this.activePointerId = event.pointerId;
    this.captureElement.setPointerCapture(this.activePointerId);

    const { x, y } = coords;
    this.isDrawing = true;
    this.drawStartX = x;
    this.drawStartY = y;
    this.currentDrawRect = { x, y, width: 0, height: 0 };
    this.selectedPanelIndex = null;
  }

  onPanelPointerDown(event: PointerEvent, index: number) {
    if (this.isOperationActive) return;
    if (!event.isPrimary || (event.pointerType === 'mouse' && event.button !== 0)) return;
    if (!this.imageLoaded || this.imageFailed) return;
    const coords = this.getNormalizedCoordinates(event);
    if (!coords) return;

    event.preventDefault();
    event.stopPropagation();

    this.selectedPanelIndex = index;
    const panel = this.currentPanels[index];

    this.isMoving = true;
    const { x, y } = coords;
    this.moveStartX = x;
    this.moveStartY = y;
    this.originalPanelRect = { ...panel };

    this.captureElement = event.target as HTMLElement;
    this.activePointerId = event.pointerId;
    this.captureElement.setPointerCapture(this.activePointerId);
  }

  onResizePointerDown(event: PointerEvent, index: number, handle: 'nw' | 'ne' | 'sw' | 'se') {
    if (this.isOperationActive) return;
    if (!event.isPrimary || (event.pointerType === 'mouse' && event.button !== 0)) return;
    if (!this.imageLoaded || this.imageFailed) return;
    const coords = this.getNormalizedCoordinates(event);
    if (!coords) return;

    event.preventDefault();
    event.stopPropagation();

    this.selectedPanelIndex = index;
    const panel = this.currentPanels[index];

    this.isResizing = true;
    this.resizeHandle = handle;
    const { x, y } = coords;
    this.moveStartX = x;
    this.moveStartY = y;
    this.originalPanelRect = { ...panel };

    this.captureElement = event.target as HTMLElement;
    this.activePointerId = event.pointerId;
    this.captureElement.setPointerCapture(this.activePointerId);
  }

  @HostListener('pointermove', ['$event'])
  onPointerMove(event: PointerEvent) {
    if (this.isOperationActive) return;
    if (this.activePointerId === null || event.pointerId !== this.activePointerId) return;

    if (this.isDrawing && this.currentDrawRect) {
      const coords = this.getNormalizedCoordinates(event);
      if (!coords) return;
      const { x, y } = coords;
      this.currentDrawRect.x = Math.min(x, this.drawStartX);
      this.currentDrawRect.y = Math.min(y, this.drawStartY);
      this.currentDrawRect.width = Math.abs(x - this.drawStartX);
      this.currentDrawRect.height = Math.abs(y - this.drawStartY);
    } else if (this.isMoving && this.originalPanelRect && this.selectedPanelIndex !== null) {
      const coords = this.getNormalizedCoordinates(event);
      if (!coords) return;
      const { x, y } = coords;
      const dx = x - this.moveStartX;
      const dy = y - this.moveStartY;

      const panel = this.currentPanels[this.selectedPanelIndex];
      panel.x = this.clamp(this.originalPanelRect.x + dx, 0, 1 - panel.width);
      panel.y = this.clamp(this.originalPanelRect.y + dy, 0, 1 - panel.height);
    } else if (this.isResizing && this.originalPanelRect && this.selectedPanelIndex !== null) {
      const coords = this.getNormalizedCoordinates(event);
      if (!coords) return;
      const { x, y } = coords;
      const dx = x - this.moveStartX;
      const dy = y - this.moveStartY;

      const panel = this.currentPanels[this.selectedPanelIndex];
      const orig = this.originalPanelRect;

      if (this.resizeHandle === 'nw') {
        panel.x = this.clamp(orig.x + dx, 0, orig.x + orig.width - 0.005);
        panel.y = this.clamp(orig.y + dy, 0, orig.y + orig.height - 0.005);
        panel.width = orig.width - (panel.x - orig.x);
        panel.height = orig.height - (panel.y - orig.y);
      } else if (this.resizeHandle === 'ne') {
        panel.x = orig.x;
        panel.y = this.clamp(orig.y + dy, 0, orig.y + orig.height - 0.005);
        panel.width = this.clamp(orig.width + dx, 0.005, 1 - orig.x);
        panel.height = orig.height - (panel.y - orig.y);
      } else if (this.resizeHandle === 'sw') {
        panel.x = this.clamp(orig.x + dx, 0, orig.x + orig.width - 0.005);
        panel.y = orig.y;
        panel.width = orig.width - (panel.x - orig.x);
        panel.height = this.clamp(orig.height + dy, 0.005, 1 - orig.y);
      } else if (this.resizeHandle === 'se') {
        panel.x = orig.x;
        panel.y = orig.y;
        panel.width = this.clamp(orig.width + dx, 0.005, 1 - orig.x);
        panel.height = this.clamp(orig.height + dy, 0.005, 1 - orig.y);
      }
    }
  }

  @HostListener('pointerup', ['$event'])
  onPointerUp(event: PointerEvent) {
    if (this.activePointerId === null || event.pointerId !== this.activePointerId) return;

    if (this.isDrawing && this.currentDrawRect) {
      this.isDrawing = false;
      const rect = this.currentDrawRect;
      this.currentDrawRect = null;

      // Reject too small
      if (rect.width > 0.005 && rect.height > 0.005) {
        this.currentPanels.push({
          x: rect.x,
          y: rect.y,
          width: rect.width,
          height: rect.height
        });
        this.selectedPanelIndex = this.currentPanels.length - 1;
      }
    } else if (this.isMoving) {
      this.isMoving = false;
    } else if (this.isResizing) {
      this.isResizing = false;
    }

    if (this.captureElement && this.activePointerId !== null) {
      try { this.captureElement.releasePointerCapture(this.activePointerId); } catch {}
    }
    this.activePointerId = null;
    this.captureElement = null;
    this.originalPanelRect = null;
    this.resizeHandle = null;
  }

  @HostListener('pointercancel', ['$event'])
  onPointerCancel(event: PointerEvent) {
    if (this.activePointerId === null || event.pointerId !== this.activePointerId) return;
    this.cancelInteraction();
  }

  private getNormalizedCoordinates(event: PointerEvent): { x: number, y: number } | null {
    const rect = this.imageStage.nativeElement.getBoundingClientRect();
    if (!Number.isFinite(rect.width) || rect.width <= 0 || !Number.isFinite(rect.height) || rect.height <= 0) {
      return null;
    }
    const x = this.clamp((event.clientX - rect.left) / rect.width, 0, 1);
    const y = this.clamp((event.clientY - rect.top) / rect.height, 0, 1);
    return { x, y };
  }

  private clamp(val: number, min: number, max: number): number {
    return Math.max(min, Math.min(max, val));
  }

  selectPanel(index: number) {
    if (this.isOperationActive) return;
    this.selectedPanelIndex = index;
  }

  movePanelUp(index: number) {
    if (this.isOperationActive) return;
    if (index > 0) {
      const panels = this.currentPanels;
      const temp = panels[index - 1];
      panels[index - 1] = panels[index];
      panels[index] = temp;
      this.selectedPanelIndex = index - 1;
    }
  }

  movePanelDown(index: number) {
    if (this.isOperationActive) return;
    const panels = this.currentPanels;
    if (index < panels.length - 1) {
      const temp = panels[index + 1];
      panels[index + 1] = panels[index];
      panels[index] = temp;
      this.selectedPanelIndex = index + 1;
    }
  }

  deletePanel() {
    if (this.isOperationActive) return;
    if (this.selectedPanelIndex !== null) {
      this.currentPanels.splice(this.selectedPanelIndex, 1);
      this.selectedPanelIndex = null;
    }
  }

  getCleanSaveDto(): GuidedViewSaveDto | null {
    if (!this.draft) return null;
    return {
      chapterId: this.draft.chapterId,
      files: this.draft.files.map(f => ({
        mangaFileId: f.mangaFileId,
        pages: f.pages.map(p => ({
          globalPageIndex: p.globalPageIndex,
          panels: p.panels.map(panel => ({ ...panel }))
        }))
      }))
    };
  }

  save() {
    if (this.isOperationActive) return;
    const saveDto = this.getCleanSaveDto();
    if (!saveDto) return;
    this.isSaving = true;
    const targetGlobalPage = this.currentPage?.globalPageIndex;

    this.mangaReaderService.saveGuidedViewOverride(saveDto).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.isSaving = false)
    ).subscribe({
      next: (result) => {
        this.toastr.success(this.translocoService.translate('guided-editor.save-success'));
        this.showOperationWarnings(result);
        this.hasMadeChangesInSession = true;
        this.loadData(targetGlobalPage); // reload
      },
      error: (err) => {
        this.showError(this.translocoService.translate('guided-editor.save-failed'), err);
      }
    });
  }

  revert() {
    if (this.isOperationActive) return;
    this.isConfirming = true;
    this.confirmService.confirm(this.translocoService.translate('guided-editor.revert-prompt')).then(result => {
      if (result) {
        this.isReverting = true;
        const targetGlobalPage = this.currentPage?.globalPageIndex;
        this.mangaReaderService.deleteGuidedViewOverride(this.chapterId()).pipe(
          takeUntilDestroyed(this.destroyRef),
          finalize(() => this.isReverting = false)
        ).subscribe({
          next: (operation) => {
            this.toastr.success(this.translocoService.translate('guided-editor.revert-success'));
            this.showOperationWarnings(operation);
            this.hasMadeChangesInSession = true;
            this.loadData(targetGlobalPage);
          },
          error: (err) => {
            this.showError(this.translocoService.translate('guided-editor.revert-failed'), err);
          }
        });
      }
    }).finally(() => {
      this.isConfirming = false;
    });
  }

  importFile() {
    if (this.isOperationActive) return;
    if (this.isDirty) {
      this.isConfirming = true;
      this.confirmService.confirm(this.translocoService.translate('guided-editor.import-confirm')).then(result => {
        if (result) {
          this.fileInput.nativeElement.click();
        } else {
          this.fileInput.nativeElement.value = '';
        }
      }).finally(() => {
        this.isConfirming = false;
      });
    } else {
      this.fileInput.nativeElement.click();
    }
  }

  onFileSelected(event: Event) {
    const input = event.target as HTMLInputElement;
    if (input.files && input.files.length > 0 && this.currentFile) {
      if (this.isOperationActive) return;
      this.isImporting = true;
      const file = input.files[0];
      const fileId = this.currentFile.mangaFileId;
      const targetGlobalPage = this.currentPage?.globalPageIndex;

      this.mangaReaderService.importGuidedViewOverride(fileId, file).pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.isImporting = false)
      ).subscribe({
        next: (result) => {
          this.toastr.success(this.translocoService.translate('guided-editor.import-success'));
          this.showOperationWarnings(result);
          this.hasMadeChangesInSession = true;
          this.loadData(targetGlobalPage);
        },
        error: (err) => {
          this.showError(this.translocoService.translate('guided-editor.import-failed'), err);
        }
      });
    }
    input.value = '';
  }

  exportFile() {
    if (!this.currentFile || this.isOperationActive) return;
    this.isExporting = true;
    this.mangaReaderService.exportGuidedViewOverride(this.currentFile.mangaFileId).pipe(
      takeUntilDestroyed(this.destroyRef),
      finalize(() => this.isExporting = false)
    ).subscribe({
      next: (blob) => {
        this.saver(blob, `${this.currentFile!.displayFileName}.guidedview.json`);
      },
      error: (err) => {
        this.showError(this.translocoService.translate('guided-editor.export-failed'), err);
      }
    });
  }

  private showError(fallback: string, err: unknown) {
    let msg = fallback;
    if (err instanceof HttpErrorResponse && err.error !== null) {
      const errorObj = err.error as unknown;
      if (errorObj && typeof errorObj === 'object' && 'message' in errorObj) {
        const msgProp = (errorObj as {message: unknown}).message;
        if (typeof msgProp === 'string') {
          msg = msgProp;
        }
      }
    }
    this.toastr.error(msg);
  }

  private showOperationWarnings(result: {warnings: string[]} | null) {
    result?.warnings.forEach(warning => this.toastr.warning(warning));
  }

  closeModal() {
    if (this.isOperationActive) return;
    if (this.isDirty) {
      if (this.isConfirming) return;
      this.isConfirming = true;
      this.confirmService.confirm(this.translocoService.translate('guided-editor.unsaved-prompt')).then(result => {
        if (result) {
          this.activeModal.close(this.hasMadeChangesInSession);
        }
      }).finally(() => {
        this.isConfirming = false;
      });
    } else {
      this.activeModal.close(this.hasMadeChangesInSession);
    }
  }
}
