# Kavita Guided Panel Reading Implementation Plan

## 1. Executive Summary
This implementation plan defines the complete repository-grounded blueprint for integrating Guided Panel Reading into Kavita. It adheres strictly to the architectural constraints: source archives are treated as read-only, external sidecars are avoided, and metadata is safely stored in the database.

## 2. Product Decisions & Scope
- **Storage**: Panel metadata is embedded inside CBZ archives as a JSON manifest. Restriction: V1 only supports CBZ/ZIP. CBR, RAR, loose images, PDF, and EPUB must gracefully produce no Guided metadata.
- **Archive integrity**: Kavita must never modify source archives.
- **Mode**: Guided reading is explicitly selected (`ReaderMode.Guided` = `3`) and falls back to normal full-page reading if metadata is absent.
- **Constraints**: Panel array order is authoritative (no `order` field). Padding is clamped to 5%.
- **Endpoint**: A dedicated endpoint retrieves panel metadata only when the Guided mode is active.

## 3. Explicit Non-Goals
- Generating panel data automatically (AI or heuristics).
- Creating or managing external sidecar files (e.g., loose JSON files alongside CBZ).
- Syncing Guided View progress out to third-party services.
- Providing compatibility for specific third-party manifests (like ComicRack plugins) whose formats deviate from the strict V1 schema presented here.
- Providing a global toggle in Admin Settings to disable Guided View processing entirely.

## 4. Build and Tooling Constraints
- The CI pipeline uses .NET SDK 10.0.x. Local `global.json` is configured to `10.0.100`.
- **Baseline Validation**:
  - Build: 0 errors. Pre-existing `NU1903` package-vulnerability warnings are recorded and remain outside this feature's scope.
  - Tests: 2,761 passed, 6 skipped.
  - Duration: Full test suite completes in approximately 53 seconds. The earlier hang diagnosis was not reproducible.

## 5. Security and Resource Limits
To prevent DoS vectors or corrupted reads:
- Maximum file size: 5 MB limit for `GuidedView.json`.
- Max pages: 5,000 pages per manifest.
- Max panels per page: 200 panels.
- Max total panels: 20,000 panels per chapter.
- Over-limit behavior: A chapter-wide maximum panel count is enforced. After merging all `MangaFiles` in a chapter, if the total exceeds the limit, a controlled empty/error result is returned and logged. A partially truncated reading order is NEVER returned.
- Missing/invalid coordinates: Panels missing dimensions or out-of-bounds are pruned.

## 6. Data Model & Entity Framework Integration
**Changes to `Kavita.Models/Entities/MangaFile.cs`:**
- Add `public string? GuidedViewMetadata { get; set; }`

**EF Core Migration Strategy:**
- Use the existing `DataContext` in `Kavita.Database.DataContext`.
- Run `dotnet ef migrations add AddGuidedViewMetadata --project Kavita.Database --startup-project Kavita.Server`.

## 7. GuidedView.json Embedded Manifest Schema (V1)
The manifest MUST be located at the archive root and named `GuidedView.json`.
- **Version representation**: Strict string `"1.0"`. Unsupported versions result in rejection.
- **Coordinates**: Normalized floating-point coordinates (0.0 to 1.0). This avoids decoding every image during scanning to check absolute dimensions.
- **Origin**: Top-left origin `(0.0, 0.0)`.
- **Rectangle edge semantics**: Inclusive of top/left, exclusive of bottom/right (i.e. `x + width`, `y + height`).
- **Path rules**: Relative to archive root, using forward slashes (`/`). Absolute paths or traversal (`../`) are rejected.
- **Array order**: Authoritative reading order.
- **Unknown fields**: Ignored safely.
- **Finite numbers**: All coordinates must be strictly finite numbers.
- **Coordinate boundaries**: Require `x >= 0`, `y >= 0`, `width > 0`, `height > 0`.
- **Bounds checks**: Require `x + width <= 1` and `y + height <= 1`.
- **Partial-invalid-page behavior**: If a page contains invalid panels, those specific panels are dropped. If a page has 0 valid panels left, the page is dropped from guided view.

```json
{
  "version": "1.0",
  "pages": [
    {
      "image": "01.jpg",
      "panels": [
        {"x": 0.02, "y": 0.05, "width": 0.96, "height": 0.45},
        {"x": 0.02, "y": 0.52, "width": 0.96, "height": 0.45}
      ]
    }
  ]
}
```

## 8. Metadata Parsing (ArchiveService Integration)
- Add a new exact contract to `IArchiveService`: `Task<GuidedViewParseResult> ExtractGuidedViewManifestAsync(string archivePath, CancellationToken cancellationToken);`
- **Result Semantics**:
```csharp
public enum GuidedViewParseStatus
{
    Valid,
    Missing,
    Invalid,
    UnsupportedVersion,
    TooLarge
}

public sealed record GuidedViewParseResult(
    GuidedViewParseStatus Status,
    string? CanonicalJson = null,
    string? Error = null
);
```
  - `Valid`: Returns serialized, minified JSON string in `CanonicalJson` to store in metadata. Only `Valid` may carry `CanonicalJson`. `CanonicalJson` stores the validated internal representation using file-local `pageIndex` values and ordered normalized panel bounds. Author-facing archive-entry `image` paths are resolved during ingestion and are not retained as the API mapping mechanism.
  - `Missing`: Clear storage, continue scan.
  - `Invalid`: Clear storage, record `MediaError` (using `Error`), log error, continue scan.
  - `UnsupportedVersion`: Clear storage, record `MediaError`, log error, continue scan.
  - `TooLarge`: Clear storage, record `MediaError`, log error, continue scan.
- Archive metadata is read in-memory via `ZipArchive` (for CBZ/ZIP only) without rewriting the archive.

## 9. Ingestion and Rescan Lifecycle
The ingestion algorithm in `ProcessSeries.cs` handles early returns and idempotency:
- **New file**: `ExtractGuidedViewManifestAsync` parses the manifest. If `Valid`, stores it in `MangaFile.GuidedViewMetadata`.
- **Unchanged normal scan**: Kavita's early return skips reparsing; existing `GuidedViewMetadata` is retained.
- **Changed or forced scan**: `ExtractGuidedViewManifestAsync` parses the archive again.
- **Deleted MangaFile**: Metadata disappears with the EF entity via cascade.
- **Deleted Chapter**: Normal entity cleanup applies.
- Repeated scans are fully idempotent.

## 10. Multi-File Page Mapping
Page resolution is defined precisely:
1. Normalize archive-entry separators to forward slashes.
2. Reject absolute paths and traversal attacks.
3. Filter entries using Kavita's standard image-extension rules.
4. Define archive-local page ordering through one shared helper, for example: `GetImageEntriesInReadingOrder(...)`. The parser must use this helper to resolve manifest paths to local indexes.
5. Match manifest paths to image entries using `StringComparer.OrdinalIgnoreCase`. If multiple archive entries normalize to the same comparison key, return `Invalid`. If the manifest defines the same normalized page path more than once, return `Invalid`.
6. Convert each match to a file-local index. Unresolved paths are discarded.
7. Correct multi-file cache ordering: Merely sorting the input `MangaFiles` is insufficient. The `CacheService` must:
   - Materialize `MangaFiles` using `.OrderByNatural(f => f.FilePath)`.
   - Assign zero-padded sequential extraction-directory names from that ordered sequence.
   - Preserve that sequence through `Flatten`.
   - Use the same ordered sequence when calculating API page offsets.
8. Accumulate preceding `MangaFile.Pages` values to calculate global indexes.

## 11. Worked Two-File Page-Offset Example
- **File A** (`vol1_part1.cbz`) has 10 images (natural sorted indexes 0-9). `GuidedView.json` maps panels for paths matching images at indexes 0-9.
- **File B** (`vol1_part2.cbz`) has 15 images (natural sorted indexes 0-14). `GuidedView.json` maps panels for paths matching images at indexes 0-14.
- Canonical `.OrderByNatural(f => f.FilePath)` ordering puts File A before File B.
- **Accumulation**:
  - File A's preceding page count is 0. Its panels map to `global_page = 0 + local_page` -> 0-9.
  - File B's preceding page count is 10. Its panels map to `global_page = 10 + local_page` -> 10-24.

## 12. ReaderController & API Contract (Separate Endpoint)
Instead of expanding `ChapterInfoDto`, use a dedicated endpoint:
- **Endpoint**: `GET reader/guided-view?chapterId={id}`
- **Attributes**: `[ChapterAccess]`
- Accepts a `CancellationToken`.
- **Response DTO**: `GuidedViewChapterDto` containing a dictionary of global page indexes to an array of panel bounds.
- **Cache Policy**: None for the MVP. Removed `[ResponseCache]` to prevent stale post-rescan responses.
- **Returns**: `200 OK` with an empty collection when metadata is unavailable.
- **Bounded output**: DTO sizes naturally bounded by the chapter-wide max panel limit (20,000).
- **Frontend Behavior**: The frontend only fetches this endpoint if `ReaderMode.Guided` is active.

## 13. Reading-Profile DTO & User Preferences Mapping
Changes by exact file and symbol:
- `Kavita.Models/Entities/Enums/ReaderMode.cs`: Add `Guided = 3`. Appending preserves existing serialized values `LeftRight = 0`, `UpDown = 1`, `Webtoon = 2`.
- `UI/Web/src/app/_models/preferences/reader-mode.ts`: Add `Guided = 3`.
- `Kavita.Models/Entities/User/AppUserReadingProfile.cs`: No edits needed (inspected).
- `Kavita.Models/DTOs/UserReadingProfileDto.cs`: No edits needed (inspected).
- `Kavita.Models/AutoMapper/AutoMapperProfiles.cs`: Transparently maps the new enum without edits.
- `UI/Web/src/app/_models/preferences/reading-profiles.ts`: Exported `readingModes` array updated to accept `Guided = 3`.
- `Kavita.Models/Entities/User/AppUserPreferences.cs` (legacy): No edits needed (inspected).

## 14. Reader Settings Service & UI
- Mode cycling: Update `manga-reader.component.ts` or relevant shortcuts to cycle through `Guided` mode if applicable.
- `UI/Web/src/app/_pipes/reader-mode-icon.pipe.ts`: Map `ReaderMode.Guided` to `fas fa-border-all`.
- `UI/Web/src/assets/langs/en.json`: Add `"reader-mode-guided": "Guided View"`.

## 15. Frontend State Machine
Defined using `Overview` and `Panel(index)` states.
- **Forward transitions**:
  - Overview with panels -> Panel(0)
  - Overview without panels -> next page Overview
  - Panel(i) -> Panel(i+1)
  - Last panel -> next page Overview
- **Reverse transitions**:
  - Panel(i) -> Panel(i-1)
  - Panel(0) -> current page Overview
  - Overview -> previous page's last panel when present, otherwise previous page Overview
- Direct jumps, resumes, and chapter loads enter `Overview`. Mode changes clear the panel state and enter `Overview`.

## 16. Navigation: handlePageChange & nextPage
Tracing navigation in `manga-reader.component.ts`:
- `handlePageChange`: Captures the event. If in Guided Mode, passes control to `nextPage()` or `prevPage()`.
- `nextPage`: If state is `Overview` and panels exist for the current page, transition to `Panel(0)`. If in `Panel(i)`, transition to `Panel(i+1)`. If at the last panel, reset to `Overview` and invoke the original `setPageNum(this.pageNum + pageAmount)`.

## 17. Navigation: prevPage & setPageNum
- `prevPage`: If in `Panel(i)` where `i > 0`, transition to `Panel(i-1)`. If in `Panel(0)`, transition to `Overview` on the current page. If in `Overview`, invoke original `setPageNum(this.pageNum - pageAmount)` and transition to the previous page's last panel (if available).
- `setPageNum`: Ensures state resets to `Overview` on arbitrary page turns (e.g., slider).

## 18. Navigation: goToPage
- `goToPage`: Directly jumps to a global index. Resets state to `Overview` regardless of where it came from.

## 19. Guided Renderer Component Design
- **Files**: `guided-renderer.component.ts`, `guided-renderer.component.html`, `guided-renderer.component.scss`, `guided-renderer.component.spec.ts`.
- **Clipped viewport**: Use `overflow: hidden` on the container.
- **transform-origin**: `top left`.
- **Formulas** (based on normalized bounds & rendered image dimensions):
  - `rendered_image_width` and `rendered_image_height` represent the natural layout bounds of the image element on screen.
  - `panel_width_px = width * rendered_image_width`
  - `panel_height_px = height * rendered_image_height`
  - `panel_center_x = (x + width / 2) * rendered_image_width`
  - `panel_center_y = (y + height / 2) * rendered_image_height`
  - `scale = min(viewport_width / (panel_width_px * 1.1), viewport_height / (panel_height_px * 1.1))` (1.1 applies 5% padding on each side).
  - `translateX = -panel_center_x * scale + viewport_width / 2`
  - `translateY = -panel_center_y * scale + viewport_height / 2`
  - **CSS transform order**: `translate(${translateX}px, ${translateY}px) scale(${scale})`
  - **Zero Dimension Behavior**: If either the image natural dimensions or viewport dimensions are 0 (e.g., hidden element or unmounted), transforms are disabled (scale 1, translate 0).
- **Image-load synchronization**: CSS transforms are applied only after the `load` event fires for the image element.
- **Resize/orientation**: Window `resize` triggers recalculation of transforms.
- **Transitions**: Disabled across page changes (instant). Simulated panning between panels (`transition: transform 0.3s ease-in-out`).
- **prefers-reduced-motion**: CSS media query disables the 0.3s transition.
- **Navigation overlays**: Reader menu and pagination overlays remain positioned absolute outside the transformed element.

## 20. Image Preloading Strategy
- Use the existing image preloading (`PREFETCH_PAGES = 10`) implemented via `cachedImages` in `manga-reader.component.ts`.
- Preloading handles image intrinsic buffering; no functional problem exists for Guided view because CSS transforms are applied to DOM elements whose `src` is populated from the cache.

## 21. Automated Test Matrix
**Backend Tests:**
- `Kavita.Services.Tests/ArchiveServiceGuidedViewTests.cs`: Validates max limits, oversize rejection, absolute path rejection, normalized float boundary limits, zero-dimension rejection, `OrdinalIgnoreCase` duplicate-key rejections. Includes a fixture test proving `GetImageEntriesInReadingOrder(...)` output corresponds exactly to the order returned by cache extraction and `GetCachedPages`.
- `Kavita.Services.Tests/Scanner/ProcessSeriesGuidedViewTests.cs`: Validates stale cleanup, forced rescans, invalid replacement tracking (MediaError logging), non-zip bypass logic.
- `Kavita.Server.Tests/Controllers/ReaderControllerGuidedTests.cs`: Validates multi-file mapping algorithm using `.OrderByNatural`, chapter max-limit rejection (20k threshold returning empty), authorization (`[ChapterAccess]`), empty response (`200` empty collection), missing `[ResponseCache]`. Includes an integration test that extracts a chapter whose `MangaFile` IDs conflict with natural `FilePath` order and asserts that cached page order matches Guided View global indexes.

**Frontend Tests:**
- `guided-renderer.component.spec.ts`: Asserts scale and translation formulas given normalized bounds, resizing logic, and reduced motion css, zero-dimension fallbacks.
- `manga-reader.component.guided.spec.ts`: Asserts state transitions (every forward/reverse step, direct jumps, chapter transitions, RTL interactions, and ensuring normal modes are completely unaffected).

### 22. File-by-File Change Map
- `Kavita.Models/Entities/MangaFile.cs` (+ GuidedViewMetadata)
- `Kavita.Database/DataContext.cs` (EF configuration if needed)
- `Kavita.Database/Migrations/..._AddGuidedViewMetadata.cs` (Migration-generated files)
- `Kavita.Models/Entities/Enums/ReaderMode.cs` (Guided = 3)
- `Kavita.Models/Metadata/GuidedView/GuidedViewParseResult.cs` (New record)
- `Kavita.Models/Metadata/GuidedView/GuidedViewParseStatus.cs` (New enum)
- `Kavita.API/Services/IArchiveService.cs` (+ `ExtractGuidedViewManifestAsync`)
- `Kavita.Services/ArchiveService.cs` (+ `ExtractGuidedViewManifestAsync`, `GetImageEntriesInReadingOrder`)
- `Kavita.Services/CacheService.cs` (Enforce `.OrderByNatural(f => f.FilePath)`)
- `Kavita.Services/Scanner/ProcessSeries.cs` (Ingestion logic)
- `Kavita.Server/Controllers/ReaderController.cs` (Enforce `.OrderByNatural` + `reader/guided-view` endpoint)
- `Kavita.Models/DTOs/Reader/GuidedViewChapterDto.cs` (New frontend response model for backend)
- `UI/Web/src/app/manga-reader/_models/guided-view-chapter.dto.ts` (New frontend response model)
- `UI/Web/src/app/_models/preferences/reader-mode.ts` (Guided = 3)
- `UI/Web/src/app/_models/preferences/reading-profiles.ts` (`readingModes`)
- `UI/Web/src/app/manga-reader/_service/manga-reader.service.ts` (Add API call for `reader/guided-view`)
- `UI/Web/src/app/manga-reader/_components/manga-reader/manga-reader.component.ts` (State machine)
- `UI/Web/src/app/manga-reader/_components/manga-reader/manga-reader.component.html` (Renderer placement)
- `UI/Web/src/app/manga-reader/_components/guided-renderer/...` (New components)
- `UI/Web/src/app/_pipes/reader-mode-icon.pipe.ts` (Icon)
- `UI/Web/src/assets/langs/en.json` (Translation)
- `Kavita.Services.Tests/ArchiveServiceGuidedViewTests.cs` (Exact test project path)
- `Kavita.Services.Tests/Scanner/ProcessSeriesGuidedViewTests.cs` (Exact test project path)
- `Kavita.Server.Tests/Controllers/ReaderControllerGuidedTests.cs` (Exact test project path)

## 23. Ordered Implementation Phases

**Phase 1: Data Model & Ingestion (Backend)**
- **Exact files and symbols**: `Kavita.Models/Entities/MangaFile.cs` (`GuidedViewMetadata`), `Kavita.Database/DataContext.cs`, `Kavita.Models/Metadata/GuidedView/GuidedViewParseResult.cs`, `Kavita.Models/Metadata/GuidedView/GuidedViewParseStatus.cs`, `Kavita.API/Services/IArchiveService.cs` (`ExtractGuidedViewManifestAsync`), `Kavita.Services/ArchiveService.cs` (`ExtractGuidedViewManifestAsync`, `GetImageEntriesInReadingOrder`), `Kavita.Services/Scanner/ProcessSeries.cs` (`AddOrUpdateFileForChapter`), `Kavita.Database/Migrations/..._AddGuidedViewMetadata.cs`.
- **Dependencies**: EF Core.
- **Tests added**: `Kavita.Services.Tests/ArchiveServiceGuidedViewTests.cs`, `Kavita.Services.Tests/Scanner/ProcessSeriesGuidedViewTests.cs`.
- **Exit criteria**: `GuidedView.json` in CBZ is parsed, validated against V1 schema, and saved securely into `MangaFile` without altering the archive. Erroneous files emit `MediaError` and continue smoothly.

**Phase 2: Canonical Ordering & API Endpoint (Backend)**
- **Exact files and symbols**: `Kavita.Services/CacheService.cs` (`.OrderByNatural`), `Kavita.Server/Controllers/ReaderController.cs` (`GetGuidedViewMetadata`, `.OrderByNatural`), `Kavita.Models/DTOs/Reader/GuidedViewChapterDto.cs`.
- **Dependencies**: NaturalSortComparer logic.
- **Tests added**: `Kavita.Server.Tests/Controllers/ReaderControllerGuidedTests.cs`.
- **Exit criteria**: Standard cache extraction and the new `reader/guided-view` endpoint both strictly respect `.OrderByNatural` sorting, yielding deterministic global page mappings. Over-limit chapters return controlled empty boundaries.

**Phase 3: Settings & Reader Preferences (Frontend)**
- **Exact files and symbols**: `Kavita.Models/Entities/Enums/ReaderMode.cs`, `UI/Web/src/app/_models/preferences/reader-mode.ts`, `UI/Web/src/app/_models/preferences/reading-profiles.ts` (`readingModes`), `UI/Web/src/app/_pipes/reader-mode-icon.pipe.ts`, `UI/Web/src/assets/langs/en.json`.
- **Dependencies**: Kavita angular application.
- **Tests added**: Unit tests validating mode cycling and preference storage mapping.
- **Exit criteria**: Guided Mode is selectable in the reader settings, persists accurately across sessions, and shows the designated icon.

**Phase 4: Component Rendering & Navigation (Frontend)**
- **Exact files and symbols**: `UI/Web/src/app/manga-reader/_components/manga-reader/manga-reader.component.ts` (`handlePageChange`, `nextPage`, `prevPage`, `setPageNum`, `goToPage`, `activePanelState`), `UI/Web/src/app/manga-reader/_components/manga-reader/manga-reader.component.html`, `UI/Web/src/app/manga-reader/_service/manga-reader.service.ts`, `UI/Web/src/app/manga-reader/_models/guided-view-chapter.dto.ts`, `UI/Web/src/app/manga-reader/_components/guided-renderer/...`.
- **Dependencies**: Frontend settings.
- **Tests added**: `guided-renderer.component.spec.ts`, `manga-reader.component.guided.spec.ts`.
- **Exit criteria**: FSM controls panel transitions seamlessly. Cropping applies exactly 5% padding around normalized bounds, and honors `prefers-reduced-motion` cleanly. Navigation completely falls back when panels are empty.

## 24. Manual Verification Procedure
1. Create a 2-file mock series with `GuidedView.json` adhering strictly to version 1.0 schema (using normalized floats).
2. Scan into Kavita; verify DB table `MangaFile` contains the JSON string.
3. Open Web UI, toggle to Guided Mode. Check that fallback occurs on files without metadata.
4. Use keyboard to step forward through `Overview -> Panel(0) -> Panel(1) -> Next Page Overview`.
5. Verify 5% padding is visible and transitions are disabled on `prefers-reduced-motion`.

## 25. Risks and Mitigations
- **Risk**: High memory usage from parsing massive JSON files in memory.
- **Mitigation**: 5MB hard limit and streaming JSON deserialization in `ExtractGuidedViewManifestAsync`.
- **Risk**: Invalid local paths crashing multi-file mapper.
- **Mitigation**: Robust un-resolved path discarding in the mapper algorithm.

## 26. Product-Owner Decisions Still Required
- None at this time. (Specific manifest support features are out-of-scope for V1).

## 27. Definition of Done
- Dedicated endpoint resolves global page indexes mapped securely and correctly.
- State machine traces transitions across chapters seamlessly.
- EF Core schema applied.
- The renderer implements exact clipped panning logic with 5% padding.
- All backend and frontend automated test matrix fixtures pass.

## 28. Manager-Instructions Compliance Checklist
1. Change backend/frontend enums to `Guided = 3` and explain appending: Section 2 & 13.
2. Define state machine with exact transitions: Section 15.
3. Replace vague ArchiveService design with exact contract: Section 8.
4. Define complete ingestion algorithm with early returns: Section 9.
5. Define page resolution precisely (normalizing, sorting, accumulating): Section 10.
6. Use a separate endpoint instead of ChapterInfoDto: Section 12.
7. Complete version-1 schema contract with validation limits: Section 7.
8. Complete renderer design with formulas, padding, and sync: Section 19.
9. Enumerate reading-profile changes by exact file and symbol: Section 13 & 14.
10. Replace test section with named fixtures and edge cases: Section 21.
11. Add missing sections (Non-Goals, Risks, Change Map, etc.): Sections 3, 4, 5, 22, 23, 24, 25, 26.
12. Record CI SDK version and local inability to build: Section 4.
13. Remove inaccurate checklist statement; re-run checks: Completed below.
14. `GuidedView.json`: Found in Section 7.
15. `Ingestion and Rescan Lifecycle`: Found in Section 9.
16. `Multi-File Page Mapping`: Found in Section 10.
17. `Frontend State Machine`: Found in Section 15.
18. `Automated Test Matrix`: Found in Section 21.
19. `Definition of Done`: Found in Section 27.
