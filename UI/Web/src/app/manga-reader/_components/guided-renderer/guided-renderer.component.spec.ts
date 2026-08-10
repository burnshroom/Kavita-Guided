import { ComponentFixture, TestBed } from '@angular/core/testing';
import { GuidedRendererComponent } from './guided-renderer.component';
import { MangaReaderService } from '../../_service/manga-reader.service';
import { of } from 'rxjs';

describe('GuidedRendererComponent', () => {
  let component: GuidedRendererComponent;
  let fixture: ComponentFixture<GuidedRendererComponent>;

  beforeEach(async () => {
    const mangaReaderServiceSpy = jasmine.createSpyObj('MangaReaderService', ['isWidePage']);

    await TestBed.configureTestingModule({
      imports: [GuidedRendererComponent],
      providers: [
        { provide: MangaReaderService, useValue: mangaReaderServiceSpy }
      ]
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
});
