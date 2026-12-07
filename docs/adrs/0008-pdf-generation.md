# ADR-0008: Server-side PDF documents with PDFsharp/MigraDoc

- **Status:** Accepted (owner decision 2026-12-07)
- **Date:** 2026-12-07

## Context
Pilot clinics need printed invoices, receipts, visit summaries and (next) prescriptions and estimates. Options considered: QuestPDF (best layout and complex-script support; Community licence free only below US$1M annual revenue), PDFsharp/MigraDoc (MIT, free, no complex-script shaping), browser print views only (no server archive).

## Decision
1. PDFs are produced on the server with **PDFsharp-MigraDoc 6.2.4 (MIT)**, inside a platform package `HealthOS.Platform.Documents` with a neutral document model; modules never reference the PDF library directly, so the engine can be replaced later.
2. Fonts are embedded (**Noto Sans, SIL OFL 1.1**, licence shipped with the package); rendering never depends on fonts installed on the server.
3. **Script limitation:** the engine cannot shape Devanagari or other complex scripts. Documents containing such letters are **refused with a clear message** pointing to the browser print view, never printed with broken glyphs.
4. The first print of a final record is the **original**, archived immutably in `core.documents` (classified PHI) with its SHA-256; later prints carry "DUPLICATE COPY". Every print is audited.
5. A configurable banner (`Documents:Banner`) is printed on every document and defaults to "SYNTHETIC DATA — NOT A VALID DOCUMENT"; it may be cleared only in a deployment the owner has authorised for real use.

## Consequences
- Hindi patient names cannot appear on PDFs until the engine is replaced (e.g. by QuestPDF under a suitable licence, or an HTML-to-PDF service); the abstraction keeps that change local to the platform package.
- `System.Security.Cryptography.Pkcs` (transitive) is pinned to 10.0.x because the version PDFsharp references has known vulnerabilities.
