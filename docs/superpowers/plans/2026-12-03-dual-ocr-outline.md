# Dual OCR and Sentence Outline Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal** — Compare PaddleOCR and Surya on the same PDF regions and provide a per-page sentence outline with bidirectional navigation, editable recognized text, and translations.

**Architecture** — A separate optional Surya Python worker returns the same local bitmap geometry contract as PaddleOCR. The .NET application retains raw readings, computes disagreement from aligned page geometry, and builds a document-wide sentence index. User changes are separate overlays on the source sentence anchors and are saved with the project.

**Tech Stack** — .NET 10, Avalonia, PDFium, PaddleOCR, Surya OCR, PyTorch, ZIP and JSON.

**Spec** — The user requested red disagreement highlighting, sentence-by-sentence outlines owned by the page where each sentence starts, navigation in both directions, and collapsible original and translation editors. The existing PDF and project design applies.

## Global Constraints

- Run both engines locally and use the same page-space transform. Surya is independently installable so PaddleOCR remains usable while it is unavailable.
- Expose comparison explicitly, report engine failures, and distinguish unavailable results from actual text disagreement.
- Keep raw OCR from both providers and preserve old `.taproj` files. Save user text edits and translations without modifying the PDF.
- Page outlines show the full sentence on its start page. All known locations can select that same entry.

## Review Focus

- An empty or unavailable Surya result is distinguished from a disagreement.
- Detected word and line segmentation differences do not automatically create red highlights.
- Clicking the continuation of a cross-page sentence reaches its entry on the preceding page.
- Opening an earlier project restores its OCR; saving/reopening a new project retains sentence corrections, translations, and both raw readings.
- Source text corrections do not change the recorded comparison values or disappear during OCR refresh.

## Tasks

1. Surya worker — implement and test `ocr/surya_worker.py` and its isolated dependency file using one JSON request per bitmap. Verify real detection and recognition on a local fixture.
2. Sentence index — implement `SentenceOutline.Create`, `GetPage` and `Find`. Test ordered sentences, same-line boundaries, cross-page ownership and hit-testing on the continuation, and no merges across OCR page gaps.
3. Comparison and persistence — test geometric matching, segmentation equivalence, and missing readings. Feed both engines the same rendered areas, retain raw results and comparison coverage, and round-trip user edits and translations through the existing project format.
4. Desktop — add the per-page outline and expanded sentence editors to the inspector, red overlays on PDF and outline, both directions of navigation, and build/publish verification plus real desktop screenshots.
