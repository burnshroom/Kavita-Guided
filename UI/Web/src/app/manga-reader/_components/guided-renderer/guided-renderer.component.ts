import {AsyncPipe} from '@angular/common';
import {
  ChangeDetectionStrategy,
  ChangeDetectorRef,
  Component,
  DestroyRef,
  ElementRef,
  HostListener,
  inject,
  Input,
  OnChanges,
  OnInit,
  SimpleChanges,
  viewChild,
} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {Observable} from 'rxjs';

import {GuidedViewPageDto, GuidedViewPanelDto} from '../../../_models/readers/guided-view';
import { PAGING_DIRECTION } from '../../_models/reader-enums';

export type GuidedState = { type: 'Overview' } | { type: 'Panel', index: number };

export interface GuidedTransform {
  scale: number;
  translateX: number;
  translateY: number;
  style: string;
}

export function calculateGuidedTransform(panel: GuidedViewPanelDto, imageWidth: number, imageHeight: number,
                                         viewWidth: number, viewHeight: number, imageLeft = 0, imageTop = 0): GuidedTransform | null {
  if (imageWidth <= 0 || imageHeight <= 0 || viewWidth <= 0 || viewHeight <= 0) return null;

  const panelWidth = panel.width * imageWidth;
  const panelHeight = panel.height * imageHeight;
  if (panelWidth <= 0 || panelHeight <= 0) return null;

  const scale = Math.min(viewWidth / (panelWidth * 1.1), viewHeight / (panelHeight * 1.1));
  const panelCenterX = (panel.x + panel.width / 2) * imageWidth;
  const panelCenterY = (panel.y + panel.height / 2) * imageHeight;
  const translateX = viewWidth / 2 - imageLeft - panelCenterX * scale;
  const translateY = viewHeight / 2 - imageTop - panelCenterY * scale;

  return {
    scale,
    translateX,
    translateY,
    style: `translate(${translateX}px, ${translateY}px) scale(${scale})`,
  };
}

@Component({
    selector: 'app-guided-renderer',
    templateUrl: './guided-renderer.component.html',
    styleUrls: ['./guided-renderer.component.scss'],
    imports: [AsyncPipe],
    changeDetection: ChangeDetectionStrategy.OnPush,
    standalone: true
})
export class GuidedRendererComponent implements OnInit, OnChanges {
  private readonly cdRef = inject(ChangeDetectorRef);
  private readonly destroyRef = inject(DestroyRef);

  @Input({required: true}) image$!: Observable<HTMLImageElement | null>;
  @Input({required: true}) pageData!: GuidedViewPageDto | null;
  @Input() enterAtLastPanel = false;

  readonly imageElement = viewChild<ElementRef<HTMLImageElement>>('image');
  readonly container = viewChild<ElementRef<HTMLDivElement>>('container');

  currentState: GuidedState = { type: 'Overview' };
  transformStyle: string = 'none';
  suppressTransition = true;

  ngOnInit() {
    this.image$.pipe(takeUntilDestroyed(this.destroyRef)).subscribe(() => {
      this.suppressTransition = true;
      this.recalculateTransform();
    });
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (!changes['pageData'] && !changes['enterAtLastPanel']) return;

    this.suppressTransition = true;
    if (this.enterAtLastPanel && this.pageData?.panels.length) {
      this.currentState = {type: 'Panel', index: this.pageData.panels.length - 1};
    } else {
      this.currentState = {type: 'Overview'};
    }
    this.recalculateTransform();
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
    requestAnimationFrame(() => {
      this.suppressTransition = false;
      this.cdRef.markForCheck();
    });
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

    const transform = calculateGuidedTransform(panel, imgEl.clientWidth, imgEl.clientHeight,
      containerEl.clientWidth, containerEl.clientHeight, imgEl.offsetLeft, imgEl.offsetTop);
    this.transformStyle = transform?.style ?? 'none';
    this.cdRef.markForCheck();
  }
}
