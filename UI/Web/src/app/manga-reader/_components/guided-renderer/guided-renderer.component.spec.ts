import { ComponentFixture, TestBed } from '@angular/core/testing';
import { calculateGuidedTransform, GuidedRendererComponent } from './guided-renderer.component';
import { of } from 'rxjs';
import {GuidedViewPageDto} from '../../../_models/readers/guided-view';

describe('GuidedRendererComponent', () => {
  let component: GuidedRendererComponent;
  let fixture: ComponentFixture<GuidedRendererComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [GuidedRendererComponent],
    })
    .compileComponents();

    fixture = TestBed.createComponent(GuidedRendererComponent);
    component = fixture.componentInstance;
    component.image$ = of(null);
    component.pageData = null;
    fixture.detectChanges();
  });

  it('should create', () => {
    expect(component).toBeTruthy();
  });

  it('calculates a centered transform with five percent padding on each side', () => {
    const transform = calculateGuidedTransform(
      {x: 0.25, y: 0.25, width: 0.5, height: 0.5},
      1000, 1000, 500, 500,
    );

    expect(transform).not.toBeNull();
    expect(transform!.scale).toBeCloseTo(500 / 550, 8);
    expect(transform!.translateX).toBeCloseTo(250 - 500 * transform!.scale, 8);
    expect(transform!.translateY).toBeCloseTo(250 - 500 * transform!.scale, 8);
    expect(transform!.style.startsWith('translate(')).toBeTrue();
  });

  it('accounts for the image layout offset', () => {
    const transform = calculateGuidedTransform(
      {x: 0, y: 0, width: 1, height: 1},
      200, 100, 400, 400, 100, 150,
    );

    expect(transform).not.toBeNull();
    expect(transform!.translateX).toBeCloseTo(200 - 100 - 100 * transform!.scale, 8);
    expect(transform!.translateY).toBeCloseTo(200 - 150 - 50 * transform!.scale, 8);
  });

  function verifyTransform(panel: GuidedViewPanelDto, imgW: number, imgH: number, viewW: number, viewH: number, imgL = 0, imgT = 0) {
    const transform = calculateGuidedTransform(panel, imgW, imgH, viewW, viewH, imgL, imgT);
    expect(transform).not.toBeNull();

    const panelCenterX = (panel.x + panel.width / 2) * imgW;
    const panelCenterY = (panel.y + panel.height / 2) * imgH;

    const renderedCenterX = imgL + transform!.translateX + panelCenterX * transform!.scale;
    const renderedCenterY = imgT + transform!.translateY + panelCenterY * transform!.scale;

    expect(renderedCenterX).toBeCloseTo(viewW / 2, 5);
    expect(renderedCenterY).toBeCloseTo(viewH / 2, 5);
  }

  it('centers various panel types correctly', () => {
    // Wide panel near the top
    verifyTransform({x: 0.1, y: 0.05, width: 0.8, height: 0.2}, 1000, 2000, 800, 600);
    // Full-width middle panel
    verifyTransform({x: 0, y: 0.4, width: 1, height: 0.2}, 1000, 2000, 800, 600);
    // Bottom-left panel
    verifyTransform({x: 0, y: 0.8, width: 0.4, height: 0.2}, 1000, 2000, 800, 600);
    // Bottom-right panel
    verifyTransform({x: 0.6, y: 0.8, width: 0.4, height: 0.2}, 1000, 2000, 800, 600);
    // Tall panel
    verifyTransform({x: 0.3, y: 0.1, width: 0.4, height: 0.8}, 1000, 2000, 800, 600);
    // Non-zero centered-image offsets
    verifyTransform({x: 0.2, y: 0.3, width: 0.5, height: 0.4}, 1000, 2000, 1200, 2200, 100, 100);
  });

  it('disables transforms for zero dimensions', () => {
    expect(calculateGuidedTransform(
      {x: 0, y: 0, width: 1, height: 1}, 0, 100, 500, 500,
    )).toBeNull();
  });

  it('moves through overview and panel states in both directions', () => {
    component.pageData = createPage(2);

    expect(component.currentState).toEqual({type: 'Overview'});
    expect(component.nextPanel()).toBeTrue();
    expect(component.currentState).toEqual({type: 'Panel', index: 0});
    expect(component.nextPanel()).toBeTrue();
    expect(component.currentState).toEqual({type: 'Panel', index: 1});
    expect(component.nextPanel()).toBeFalse();
    expect(component.prevPanel()).toBeTrue();
    expect(component.currentState).toEqual({type: 'Panel', index: 0});
    expect(component.prevPanel()).toBeTrue();
    expect(component.currentState).toEqual({type: 'Overview'});
  });

  it('enters the final panel for reverse page navigation', () => {
    component.pageData = createPage(3);

    component.enterLastPanel();

    expect(component.currentState).toEqual({type: 'Panel', index: 2});
  });
});

function createPage(panelCount: number): GuidedViewPageDto {
  return {
    pageIndex: 0,
    panels: Array.from({length: panelCount}, (_, index) => ({
      x: index / panelCount,
      y: 0,
      width: 1 / panelCount,
      height: 1,
    })),
  };
}
