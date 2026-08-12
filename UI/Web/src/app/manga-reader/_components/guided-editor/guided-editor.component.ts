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

  // ---------------------------------------------------------------------------
  // Spoiler-safe mode (experimental) -- never persisted anywhere
  // ---------------------------------------------------------------------------

  /** Whether spoiler-safe mode is currently active. Always false on open. */
  spoilerSafe = false;

  /**
   * Proxy generation lifecycle state.
   *   idle          – mode is off, no proxy work required
   *   loading       – source image is being decoded
   *   generating    – canvas pipeline is running
   *   ready         – proxy canvas is rendered and shown
   *   failed        – generation failed; clear page is hidden, error shown
   */
  spoilerState: 'idle' | 'loading' | 'generating' | 'ready' | 'failed' = 'idle';

  /** Incremented each time a new page or proxy generation cycle begins. Stale callbacks check this before writing to the view. */
  private proxyGenId = 0;

  /** requestAnimationFrame ID for the currently queued canvas pipeline tick, or null if none is pending. */
  private proxyRafId: number | null = null;

  /** Current data URL for the proxy image (displayed in the proxy <img> slot). Null when mode is off or proxy is not ready. */
  proxyDataUrl: string | null = null;

  /** Whether the user is actively holding the reveal control (pointer or keyboard). */
  revealActive = false;

  /** The keyboard key currently held for reveal (space / enter). */
  private revealKey: string | null = null;

  /** Release the current proxy data URL and cancel any queued generation frame. */
  private clearProxy(): void {
    this.proxyDataUrl = null;
  }

  /** Toggle spoiler-safe mode on or off. Never stores any state outside this component. */
  toggleSpoilerSafe(): void {
    this.spoilerSafe = !this.spoilerSafe;
    this.revealActive = false;
    this.revealKey = null;
    if (this.spoilerSafe) {
      this.generateProxy();
    } else {
      // Cancel any queued rAF before invalidating the generation ID.
      if (this.proxyRafId !== null) {
        cancelAnimationFrame(this.proxyRafId);
        this.proxyRafId = null;
      }
      this.proxyGenId++;
      this.clearProxy();
      this.spoilerState = 'idle';
    }
  }

  /**
   * Generate the spoiler-safe proxy for the current page.
   *
   * Pipeline (actual implementation):
   *   1. Decode the source URL into a temporary off-screen HTMLImageElement.
   *      The element is never shown in the DOM.
   *   2. Downsample to a medium intermediate canvas
   *      (max PROXY_MAX_SIZE px on the longest side; default 512 px).
   *      This retains broad structural information — panel borders, gutters,
   *      approximate composition — while discarding fine text and facial detail.
   *   3. Convert to grayscale and apply moderate contrast amplification via
   *      direct ImageData pixel manipulation. Contrast boost widens the
   *      apparent width of dark gutters.
   *   4. Mosaic pixelation: reduce to PIXEL_BLOCK-sized cells then scale
   *      back with imageSmoothingEnabled = false. At PIXEL_BLOCK = 8 and
   *      PROXY_MAX_SIZE = 512, each mosaic cell is 8 intermediate pixels,
   *      which renders as roughly 10-15 screen pixels at typical editor
   *      zoom — sufficient to obscure text while keeping gutter bands visible.
   *   5. Export the result as a PNG data URL.
   *
   * A 1 px CSS blur filter is applied on the proxy <img> element itself
   * (see spoiler-proxy-img in the SCSS). This softens hard block edges
   * in the rendered result without affecting the canvas pipeline and
   * has negligible impact on the broad gutter bands.
   *
   * A monotonically increasing proxyGenId and a stored rAF ID guard
   * against stale results from superseded pages or cancelled frames.
   *
   * CORS note: `crossOrigin = 'anonymous'` is set so that toDataURL()
   * can read canvas pixels without a SecurityError. This requires the
   * Kavita image endpoint to respond with Access-Control-Allow-Origin.
   * If the response lacks that header, src.onerror will fire (or the
   * canvas will be tainted and toDataURL will throw), and spoilerState
   * will transition to 'failed'. Browser testing must confirm this
   * assumption.
   */
  private generateProxy(): void {
    const url = this.imageUrl;
    if (!url) {
      this.spoilerState = 'failed';
      return;
    }

    // Cancel any queued rAF from a previous generation cycle.
    if (this.proxyRafId !== null) {
      cancelAnimationFrame(this.proxyRafId);
      this.proxyRafId = null;
    }

    this.proxyGenId++;
    const myGenId = this.proxyGenId;
    this.clearProxy();
    this.spoilerState = 'loading';
    this.revealActive = false;
    this.revealKey = null;
    this.cdRef.detectChanges();

    const src = new Image();
    // crossOrigin must be set before assigning src so that the browser
    // sends an anonymous CORS preflight. Required for toDataURL() access.
    src.crossOrigin = 'anonymous';

    src.onload = () => {
      if (this.proxyGenId !== myGenId) {
        // Navigation invalidated this decode. Release handlers.
        src.onload = null;
        src.onerror = null;
        return;
      }
      this.spoilerState = 'generating';
      this.cdRef.detectChanges();

      // Queue the canvas work after the 'generating' state is painted.
      this.proxyRafId = requestAnimationFrame(() => {
        this.proxyRafId = null;
        if (this.proxyGenId !== myGenId) return; // Invalidated before rAF fired
        try {
          const dataUrl = this.runProxyPipeline(src);
          if (this.proxyGenId !== myGenId) return; // Raced with another navigation
          this.proxyDataUrl = dataUrl;
          this.spoilerState = 'ready';
        } catch {
          if (this.proxyGenId !== myGenId) return;
          this.spoilerState = 'failed';
        }
        src.onload = null;
        src.onerror = null;
        this.cdRef.detectChanges();
      });
    };

    src.onerror = () => {
      if (this.proxyGenId !== myGenId) return;
      src.onload = null;
      src.onerror = null;
      this.spoilerState = 'failed';
      this.cdRef.detectChanges();
    };

    // Assign src last to start the browser decode.
    src.src = url;
  }

  /**
   * Execute the full degradation pipeline synchronously on the main thread.
   *
   * Tuning constants — adjust after browser testing:
   *
   *   PROXY_MAX_SIZE  Maximum pixels on the longest side of the intermediate
   *                   canvas. Larger values preserve more structural detail
   *                   (gutters, panel borders) at the cost of a larger data URL.
   *                   512 is a good balance for typical comic pages.
   *
   *   PIXEL_BLOCK     Mosaic cell size in intermediate pixels. Each cell
   *                   becomes a solid-colour block. Smaller values preserve
   *                   more detail; larger values improve concealment.
   *                   At 512 px intermediate and 8 px block the mosaic grid
   *                   is 64 × (height/8) cells, rendering at roughly 10–15
   *                   screen pixels per block at typical editor zoom.
   *
   *   CONTRAST        Contrast multiplier applied after grayscale conversion
   *                   (centred at 128). Values > 1 widen dark gutter bands
   *                   and push bright panel backgrounds toward white.
   *                   1.4 is moderate; increase toward 2.0 for bolder gutters.
   *
   * All canvases are local variables; no persistent canvas reference is
   * retained after this method returns.
   */
  private runProxyPipeline(src: HTMLImageElement): string {
    // ── Tuning constants ─────────────────────────────────────────────────────
    const PROXY_MAX_SIZE = 512; // px — longest side of intermediate canvas
    const PIXEL_BLOCK    = 8;   // px — mosaic cell size in intermediate space
    const CONTRAST       = 1.4; // contrast multiplier (centred at 128)
    // ─────────────────────────────────────────────────────────────────────────

    const aspect = src.naturalWidth / src.naturalHeight;
    let iW: number, iH: number;
    if (aspect >= 1) {
      iW = PROXY_MAX_SIZE;
      iH = Math.max(1, Math.round(PROXY_MAX_SIZE / aspect));
    } else {
      iH = PROXY_MAX_SIZE;
      iW = Math.max(1, Math.round(PROXY_MAX_SIZE * aspect));
    }

    // Step 1: Downsample source to the intermediate canvas using bilinear
    // smoothing. 'high' quality here retains broad structural information
    // (gutters, panel borders) while discarding fine pixel detail.
    const step1 = document.createElement('canvas');
    step1.width = iW;
    step1.height = iH;
    const ctx1 = step1.getContext('2d')!;
    ctx1.imageSmoothingEnabled = true;
    ctx1.imageSmoothingQuality = 'high';
    ctx1.drawImage(src, 0, 0, iW, iH);

    // Step 2: Grayscale + moderate contrast via ImageData pixel manipulation.
    // Grayscale removes colour cues that help identify faces and story action.
    // Contrast amplification widens the apparent width of dark gutter lines
    // so they remain clearly visible after pixelation.
    const imgData = ctx1.getImageData(0, 0, iW, iH);
    const d = imgData.data;
    const INTERCEPT = 128 * (1 - CONTRAST);
    for (let i = 0; i < d.length; i += 4) {
      // BT.601 luminance weights
      const gray = 0.299 * d[i] + 0.587 * d[i + 1] + 0.114 * d[i + 2];
      const contrasted = Math.min(255, Math.max(0, gray * CONTRAST + INTERCEPT));
      d[i] = d[i + 1] = d[i + 2] = contrasted;
      // alpha channel unchanged
    }
    ctx1.putImageData(imgData, 0, 0);

    // Step 3: Mosaic pixelation — reduce to PIXEL_BLOCK-sized cells then
    // scale back up with imageSmoothingEnabled = false to produce hard
    // rectangular blocks. This destroys readable text (character-level
    // features are sub-block in size) while keeping broad structural
    // bands (gutters span many blocks) intact.
    const mW = Math.max(1, Math.round(iW / PIXEL_BLOCK));
    const mH = Math.max(1, Math.round(iH / PIXEL_BLOCK));

    const step2 = document.createElement('canvas');
    step2.width = mW;
    step2.height = mH;
    const ctx2 = step2.getContext('2d')!;
    ctx2.imageSmoothingEnabled = true; // Smooth average for each block cell
    ctx2.drawImage(step1, 0, 0, mW, mH);

    // Output canvas matches the intermediate size so the proxy <img> can
    // fill the stage container using the same CSS as the source image.
    const step3 = document.createElement('canvas');
    step3.width = iW;
    step3.height = iH;
    const ctx3 = step3.getContext('2d')!;
    ctx3.imageSmoothingEnabled = false; // Hard block upscale — no blending
    ctx3.drawImage(step2, 0, 0, iW, iH);

    return step3.toDataURL('image/png');
  }

  /** Retry proxy generation after a failure. */
  retryProxy(): void {
    if (this.spoilerSafe) {
      this.generateProxy();
    }
  }

  // ---------------------------------------------------------------------------
  // Reveal hold control
  // ---------------------------------------------------------------------------

  onRevealPointerDown(event: PointerEvent): void {
    event.preventDefault();
    this.revealActive = true;
  }

  onRevealPointerUp(): void {
    this.revealActive = false;
  }

  onRevealPointerLeave(): void {
    this.revealActive = false;
  }

  onRevealPointerCancel(): void {
    this.revealActive = false;
  }

  @HostListener('window:keydown', ['$event'])
  onRevealKeyDown(event: KeyboardEvent): void {
    if (!this.spoilerSafe || this.spoilerState !== 'ready') return;
    if ((event.key === ' ' || event.key === 'Enter') && this.revealKey === null) {
      // Only activate if the focus is on the reveal button or the stage
      const target = event.target as HTMLElement;
      if (target.dataset['revealBtn'] === 'true' || target.dataset['revealStage'] === 'true') {
        event.preventDefault();
        this.revealKey = event.key;
        this.revealActive = true;
      }
    }
  }

  @HostListener('window:keyup', ['$event'])
  onRevealKeyUp(event: KeyboardEvent): void {
    if (this.revealKey !== null && event.key === this.revealKey) {
      this.revealKey = null;
      this.revealActive = false;
    }
  }

  @HostListener('window:blur')
  onWindowBlur(): void {
    // Always clear reveal on window blur to prevent stale hold state
    this.revealActive = false;
    this.revealKey = null;
  }

  // ---------------------------------------------------------------------------
  // Spoiler-safe page lifecycle hooks
  // ---------------------------------------------------------------------------

  /** Called by every navigation method that changes the current page/file. */
  private onPageChanged(): void {
    // Cancel any queued rAF before invalidating the generation ID.
    if (this.proxyRafId !== null) {
      cancelAnimationFrame(this.proxyRafId);
      this.proxyRafId = null;
    }
    this.selectedPanelIndex = null;
    this.resetSizingState();
    if (this.spoilerSafe) {
      this.generateProxy(); // generateProxy increments proxyGenId, clears reveal
    }
  }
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
      // Cancel any queued rAF, then invalidate and release proxy resources.
      if (this.proxyRafId !== null) {
        cancelAnimationFrame(this.proxyRafId);
        this.proxyRafId = null;
      }
      this.proxyGenId++;
      this.clearProxy();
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
        // Reset spoiler proxy for new chapter data
        if (this.spoilerSafe) {
          this.generateProxy();
        }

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
          this.onPageChanged();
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
      this.onPageChanged();
    } else if (this.currentFileIndex > 0) {
      this.currentFileIndex--;
      const file = this.draft!.files[this.currentFileIndex];
      this.currentPageIndex = file.pages.length - 1;
      this.onPageChanged();
    }
  }

  nextPage() {
    if (this.isOperationActive) return;
    if (this.isInteractionActive()) this.cancelInteraction();

    if (!this.currentFile) return;
    if (this.currentPageIndex < this.currentFile.pages.length - 1) {
      this.currentPageIndex++;
      this.onPageChanged();
    } else if (this.currentFileIndex < this.draft!.files.length - 1) {
      this.currentFileIndex++;
      this.currentPageIndex = 0;
      this.onPageChanged();
    }
  }

  onFileChange(event: Event) {
    if (this.isOperationActive) return;
    this.cancelInteraction();
    const select = event.target as HTMLSelectElement;
    this.currentFileIndex = parseInt(select.value, 10);
    this.currentPageIndex = 0;
    this.onPageChanged();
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
    // Capture on the element that actually received the pointer (source img or
    // proxy img). Coordinates are always computed from imageStage.getBoundingClientRect()
    // so the coordinate origin is the canonical source-image box regardless of
    // which surface is hit-tested.
    this.captureElement = event.currentTarget as HTMLElement;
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
