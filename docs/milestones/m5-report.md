# M5 Report — CareOps Quality AI standalone v1

**Date:** 2026-12-06 · **Branch:** `dev` → `main` when green · **Evidence:** GitHub Actions (PostgreSQL 17, Keycloak, Mailpit, ai-service, Chromium)

## Gate (spec §9): "deploy Core + CareOps only with no ClinicOS dependency; full end-to-end workflow tested and demoed"

| Gate item | Evidence | Result |
|---|---|---|
| Core + CareOps only | `careops.quality` declares dependencies on platform modules only (audit, configuration, identity, documents, workflows, notifications); architecture tests reject references to other products. The `careops` bundle builds alone and its package contains only `careops.quality` and the optional `ai.assistant` add-on — no ClinicOS, Dental, Vision or MedTech assembly (CI bundle job; also built locally) | ✅ CI |
| No patient records | CareOps has no patient entity and no dependency on a clinical module; published documents are stored with classification `none`; UI copy tells users not to enter patient identifiers | ✅ by design |
| SOP authoring → review → approval → publish → revision | `Sop_is_authored_reviewed_signed_published_acknowledged_and_revised`, `Superseded_training_obsolete_documents_and_send_back` | ✅ CI |
| Training assignment / acknowledgement | Same tests: assignment on publication, acknowledgement only by the assignee with the fixed statement, final and fingerprinted; superseded revisions cannot be acknowledged; manager assignment | ✅ CI |
| Basic deviation and CAPA | `Deviation_with_capa_follows_the_rules_and_closes_with_a_signature`: root cause before CAPA, all actions completed with evidence before the effectiveness check and closure, closure e-signed by a different person | ✅ CI |
| Knowledge assistant | Published revisions are stored in `core.documents`, which the M4 assistant indexes ("Use as AI source" on the document page when the AI add-on is licensed); the assistant's own gate evidence is in the M4 report | ✅ (integration via core.documents) |
| Reporting | `Reports_count_real_records_and_export_a_safe_training_matrix`: counts computed from records; CSV neutralises formula cells | ✅ CI |
| Isolation and database controls | `Other_organizations_and_unlicensed_tenants_have_no_access`, `Database_enforces_four_eyes_final_records_and_no_deletion`; generic RLS test covers the five new tables | ✅ CI |
| Demo | Step-by-step demo in `docs/product/careops-quality.md` for Codespaces. **Not yet demoed by the owner.** | ⏳ owner |

## Delivered
| Area | What |
|---|---|
| `careops.quality` 0.2.0 | Controlled documents with numbering, revisions, effective dates, periodic review dates, supersession and obsolescence; approval on the core workflow engine with four-eyes and e-signatures; immutable published copies in `core.documents`; training assignments and acknowledgements; deviations with root cause and CAPA actions; quality summary and training-matrix CSV; capabilities endpoint so the UI offers only permitted actions |
| `core.workflows` 0.3.0 | Module-managed items: started by a module, shown in Workflows but moved only through the owning module; notifications link to the module's page |
| admin-web | Quality section: overview with live figures, document register and filters, draft editor with preview, review/sign/publish/revise/obsolete, training (read & acknowledge, everyone's records), deviations & CAPA |
| Configuration | pharma-qa template roles cover the new permissions; settings `careops.quality.training.defaultDueDays`, `careops.quality.review.defaultIntervalMonths` |
| Docs | `docs/product/careops-quality.md` (flows, controls, demo, limitations) |

## Tests
CI run 47656900575, commit 475407c — all 10 jobs green.
- .NET: **177 / 177 passed, 0 skipped** (171 before M5 + 6 new `CareOpsQualityApiTests` against PostgreSQL 17, incl. the EF-model/schema check for `careops_quality` and the forced-RLS check for its five tables). Not runnable on the owner's PC (Smart App Control blocks test executables); compiled locally with no warnings.
- Web: typecheck, production build and **18 tests** (4 new: quality figures, no authoring controls without permission, approver signing with structured content, training acknowledgement needs confirmation — all with axe accessibility checks). Also run locally: 18 passed.
- Bundles: 5 / 5; `careops` = `ai.assistant careops.quality`.
- e2e via `scripts/dev-start.sh`: Playwright 3 / 3; ai-service; security (gitleaks, SBOM) passed.

## Known gaps
- Not yet demoed by the owner (the demo script is ready).
- No DOCX/PDF export, no AI-assisted SOP drafting, no document comparison (spec §1.2 items beyond the M5 list).
- No change control or audit-programme workflows; deviation fields are fixed rather than rendered from the `deviation-report` form.
- Training audiences are chosen by permission; no per-role/per-site matrix, quizzes or retraining intervals.
- Publishing writes to `core.documents` and then to CareOps in two steps; a failure between them leaves an extra stored version (safe to retry).
- Technical controls only; no claim of compliance with any GxP/e-records regulation.
