import {AsyncPipe, DOCUMENT} from '@angular/common';
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  inject,
  Input,
  OnInit,
  output,
  viewChild,
  ElementRef,
  HostListener
} from '@angular/core';
import {Observable} from 'rxjs';

import {MangaReaderService} from '../../_service/manga-reader.service';
import {SafeStylePipe} from '../../../_pipes/safe-style.pipe';
import {GuidedViewPageDto, GuidedViewPanelDto} from '../../../_models/readers/guided-view';
import { PAGING_DIRECTION } from '../../_models/reader-enums';

export type GuidedState = { type: 'Overview' } | { type: 'Panel', index: number };

@Component({
    selector: 'app-guided-renderer',
    templateUrl: './guided-renderer.component.html',
    styleUrls: ['./guided-renderer.component.scss'],
    imports: [AsyncPipe, SafeStylePipe],
    changeDetection: ChangeDetectionStrategy.OnPush,
    standalone: true
})
export class GuidedRendererComponent implements OnInit {
  private readonly cdRef = inject(ChangeDetectorRef);
  private readonly document = inject<Document>(DOCUMENT);
  protected readonly mangaReaderService = inject(MangaReaderService);

  @Input({required: true}) image$!: Observable<HTMLImageElement | null>;
  @Input({required: true}) pageData!: GuidedViewPageDto | null;

  readonly imageElement = viewChild<ElementRef<HTMLImageElement>>('image');
  readonly container = viewChild<ElementRef<HTMLDivElement>>('container');

  currentState: GuidedState = { type: 'Overview' };
  transformStyle: string = 'none';
  prefersReducedMotion: boolean = false;

  ngOnInit() {
    this.prefersReducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    this.image$.subscribe((img) => {
      this.resetToOverview();
      this.recalculateTransform();
    });
  }

  resetToOverview() {
    this.currentState = { type: 'Overview' };
    this.recalculateTransform();
    this.cdRef.markForCheck();
  }

  getPageAmount(direction: PAGING_DIRECTION): number {
    return 1;
  }
  
  shouldMovePrev(): boolean {
    return true; // Used by split logic, guided is single page
  }

  nextPanel(): boolean {
    if (!this.pageData || !this.pageData.panels.length) {
      return false; // No panels, can't advance within page
    }

    if (this.currentState.type === 'Overview') {
      this.currentState = { type: 'Panel', index: 0 };
    } else {
      if (this.currentState.index < this.pageData.panels.length - 1) {
        this.currentState = { type: 'Panel', index: this.currentState.index + 1 };
      } else {
        return false; // Already at last panel
      }
    }
    this.recalculateTransform();
    this.cdRef.markForCheck();
    return true;
  }

  prevPanel(): boolean {
    if (!this.pageData || !this.pageData.panels.length) {
      return false; 
    }

    if (this.currentState.type === 'Overview') {
      // From Overview going backwards? The requirement says:
      // Overview -> previous page's last panel when available
      // This is handled by manga-reader.component (which will transition to prev page, then call enterLastPanel)
      return false;
    } else {
      if (this.currentState.index > 0) {
        this.currentState = { type: 'Panel', index: this.currentState.index - 1 };
      } else {
        this.currentState = { type: 'Overview' };
      }
    }
    this.recalculateTransform();
    this.cdRef.markForCheck();
    return true;
  }
  
  enterLastPanel(): void {
    if (this.pageData && this.pageData.panels.length > 0) {
      this.currentState = { type: 'Panel', index: this.pageData.panels.length - 1 };
      this.recalculateTransform();
      this.cdRef.markForCheck();
    }
  }

  @HostListener('window:resize')
  @HostListener('window:orientationchange')
  onResize() {
    this.recalculateTransform();
  }
  
  onImageLoad() {
    this.recalculateTransform();
  }

  private recalculateTransform() {
    if (this.currentState.type === 'Overview' || !this.pageData || this.pageData.panels.length === 0) {
      this.transformStyle = 'none';
      return;
    }

    const panel = this.pageData.panels[this.currentState.index];
    const imgEl = this.imageElement()?.nativeElement;
    const containerEl = this.container()?.nativeElement;
    
    if (!imgEl || !containerEl || imgEl.clientWidth === 0 || imgEl.clientHeight === 0 || containerEl.clientWidth === 0 || containerEl.clientHeight === 0) {
      this.transformStyle = 'none';
      return;
    }

    const viewWidth = containerEl.clientWidth;
    const viewHeight = containerEl.clientHeight;
    
    // Panel coordinates are normalized (0 to 1)
    const panelRectWidth = panel.width * imgEl.clientWidth;
    const panelRectHeight = panel.height * imgEl.clientHeight;
    
    // Apply 5% padding on every side
    const paddedWidth = panelRectWidth / 0.9;
    const paddedHeight = panelRectHeight / 0.9;
    
    const scaleX = viewWidth / paddedWidth;
    const scaleY = viewHeight / paddedHeight;
    const scale = Math.min(scaleX, scaleY);
    
    const panelCenterX = (panel.x + panel.width / 2) * imgEl.clientWidth;
    const panelCenterY = (panel.y + panel.height / 2) * imgEl.clientHeight;
    
    const translateX = (viewWidth / 2) / scale - panelCenterX;
    const translateY = (viewHeight / 2) / scale - panelCenterY;
    
    this.transformStyle = `scale(${scale}) translate(${translateX}px, ${translateY}px)`;
    this.cdRef.markForCheck();
  }
}
