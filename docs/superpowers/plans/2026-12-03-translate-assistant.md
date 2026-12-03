# TranslateAssistant Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal** — A desktop PDF reader with spatial OCR, editable annotations, and compressed portable projects.

**Architecture** — PDFium, OCR geometry and persistence live in a .NET core library. The Avalonia desktop uses the same page coordinates for display, clicks, selections, and annotations. A local Python worker runs PaddleOCR and returns positional results through request-response JSON over standard streams.

**Tech Stack** — .NET 10, Avalonia, PDFium, Python 3.12, PaddleOCR, ZIP and JSON.

**Spec** — [TranslateAssistant 首版设计](../specs/2026-12-03-translate-assistant-design.md)

## Global Constraints

- Windows x64 is the first release target. macOS arm64 follows with the same feature flow.
- The original PDF is read-only, and the project includes the exact original PDF bytes.
- Whole-page OCR defaults to 300 DPI with a 600 DPI option. Selection OCR targets 600 DPI.
- All OCR and annotation locations use the top-left of the displayed page and normalized page coordinates.
- PaddleOCR runs locally on CPU. Large renders are tiled without allocating the full page bitmap.

## Review Focus

- A scan split across OCR tiles preserves cross-tile words and avoids duplicate hit targets.
- A rotated, cropped PDF uses identical display and OCR coordinate origins.
- An unavailable original path still permits reading and editing a copied project.
- A cancelled or interrupted save preserves the previous archive.
- A background result from a prior document never alters a newly opened document.

## File Structure

- `src/TranslateAssistant.Core/Pdf` owns native PDF loading and region rendering.
- `src/TranslateAssistant.Core/Ocr` owns the worker client, tiling, page-wide merging, and sentence hit testing.
- `src/TranslateAssistant.Core/Projects` owns the document models and ZIP save/load.
- `src/TranslateAssistant.Desktop` owns the Avalonia window, interaction surface, and document lifetime.
- `ocr/worker.py` implements PaddleOCR inference and the wire response.
- `tests/TranslateAssistant.Tests` exercises native rendering and the document model.

## Tasks

### 1. Page rendering and geometry

Files `Pdf/PdfDocument.cs`, `Pdf/PdfNative.cs`, `PageGeometry.cs`, and `PdfTests.cs`.

- [x] Scaffold the solution, .NET 10 projects, and native PDFium packages.
- [x] Add a native render test that creates a PDF with a rotated crop box and compares a clipped result with pixels in the full render.
- [x] Run the tests before adding the renderer and verify that the render contract is missing.
- [x] Implement `PdfDocument.Open(string)`, `GetPageSize(int)`, and `Render(int, RasterArea)`. `RasterArea` carries full pixel dimensions and the clipped output region.
- [x] Run `dotnet test` and verify the cropped-raster coordinates and page size.
- [x] Commit the rendering layer.

### 2. Spatial OCR

Files `Ocr/OcrModels.cs`, `Ocr/OcrWorker.cs`, `Ocr/OcrProcessor.cs`, `Ocr/SentenceMap.cs`, `ocr/worker.py`, and `OcrTests.cs`.

- [x] Test multi-line and same-line sentence hits, tile overlap merging, and manual selection replacing matching automatic text while preserving unmatched text.
- [x] Run the tests before adding OCR and verify that the OCR contracts are missing. Reproduce returned fragments and conflicting tile readings with failing regression assertions.
- [x] Implement `OcrProcessor.RecognizeAsync(PdfDocument, int, PageRect, int, CancellationToken)` and `SentenceMap.Find(PagePoint)` using `OcrLine` and word geometry from the worker. Use overlapping tile bounds derived from the page render dimensions. Run a single long-lived Python worker, restarting it after cancellation or process failure, and send one cropped BMP at a time to preserve coordinates with a small encoding cost.
- [x] Run `dotnet test`, then exercise `worker.py` with a local scanned-text image and inspect returned coordinates.
- [x] Commit the OCR pipeline.

### 3. Portable compressed projects

Files `Projects/ProjectState.cs`, `Projects/ProjectArchive.cs`, and `ProjectTests.cs`.

- [x] Test round trip after deleting the source PDF, byte identity of the embedded PDF, persisted manual OCR and annotations, and cancellation preserving existing archive bytes.
- [x] Run the tests before adding ZIP persistence and verify that the archive contract is missing.
- [x] Implement `ProjectArchive.SaveAsync(string target, string pdfPath, ProjectState state, CancellationToken)` and `OpenAsync(string path, CancellationToken)`. Use deflated ZIP entries and a temporary file in the target directory until a complete save can replace the prior file.
- [x] Run `dotnet test` and verify the archive entries, restoration, and cancellation.
- [x] Commit persistence.

### 4. Desktop interaction and release verification

Files `MainWindow.axaml`, `MainWindow.axaml.cs`, `PageSurface.cs`, `DocumentSession.cs`, and `README.md`.

- [x] Test the document session's cancellation when switching documents, plus the surface transform round trip after zoom and scroll.
- [x] Connect open PDF/project, zoom, navigation, OCR progress and cancellation, click highlighting, box OCR, annotation tools, and save to the core. Use a snapshot of completed page results and annotations when saving.
- [x] Exercise opening, zoom, annotation, OCR, save and reopen on the Linux desktop with a real 600 DPI scan. Cross-publish Windows x64 first and then macOS arm64.
- [x] Document Windows and macOS setup, publishing, Python dependencies, and model provisioning.
- [x] Run `dotnet test` and `dotnet publish`, then commit the desktop application and setup instructions.
- [ ] Run the Windows x64 and macOS arm64 builds on their native operating systems.
