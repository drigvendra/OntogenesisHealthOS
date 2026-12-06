# M7 Report — Dental and Vision specialty packs

**Date:** 2026-12-06 · **Branch:** `dev` → `main` when green · **Evidence:** GitHub Actions (PostgreSQL 17, Keycloak, Mailpit, ai-service, Chromium)

## Gate (spec §9): "activate/deactivate each pack in separate clinics without code changes; core ClinicOS continues functioning"

| Gate item | Evidence | Result |
|---|---|---|
| Each pack active only where switched on | `Packs_are_activated_per_clinic_and_disabling_keeps_records_and_clinicos_running`: a dental clinic, an eye clinic and a general clinic (all from templates) — each sees only its own pack's API and navigation; the others answer 404 | ✅ CI |
| Deactivate without code changes; ClinicOS continues | Same test: the dental clinic disables the Dental pack through the modules API → pack API 404, navigation without it; ClinicOS opens records and registers patients; the other clinics are unaffected | ✅ CI |
| Records preserved | Same test: re-enabling the pack shows the chart unchanged | ✅ CI |
| Configurable | `Dental_chart_uses_the_published_form_and_keeps_findings_permanent`: findings follow the clinic's published `dental-finding` form; publishing a new form version (adding an option) changes behaviour with no code change. Treatment stages and eye follow-ups run on the clinic's published workflows; schedules and reference values are settings | ✅ CI |
| Packaging | Bundles `dental-clinic` = `clinicos.core specialty.dental`, `eye-clinic` = `clinicos.core specialty.vision` (CI bundle job; also built locally) | ✅ CI |
| Demo | Steps in `docs/product/specialty-packs.md`. **Not yet demoed by the owner.** | ⏳ owner |

## Delivered
| Area | What |
|---|---|
| ClinicOS contract | `IClinicRecords` (open patient — audited, get encounter, treatment consent, describe patients) so packs never touch ClinicOS tables |
| `specialty.dental` 0.2.0 | FDI odontogram (permanent and primary teeth, surfaces), form-validated findings, entered-in-error marking (findings permanent by trigger), treatment plan items on the `treatment-plan` workflow (pack-managed), recalls from findings or directly, recalls-due list |
| `specialty.vision` 0.2.0 | Exams with one row per eye (laterality enforced by service and database), Snellen/CF/HM/LP/NLP acuity, IOP with configurable reference flag (display only), refraction in 0.25 D steps with the axis rule, form-driven extra fields, corrections as new exams; procedures (right/left/both) with follow-ups scheduled from configuration on the `procedure-follow-up` workflow; follow-ups-due list |
| Safety | Treatment consent required before recording; all actions audited against the patient with identifiers only; no AI |
| admin-web | Odontogram with legend and primary-teeth toggle, finding form driven by the published form, plan stages, recalls; two-eye exam form, exam table with right and left eye columns, procedures and follow-up steps; due lists; links from the patient record |
| Docs | `docs/product/specialty-packs.md` |

## Tests
CI run 47666873434, commit 4fd15ad — all 10 jobs green.
- .NET: **186 / 186 passed, 0 skipped** (182 before M7 + 4 new `SpecialtyPacksApiTests` incl. database-rule checks; EF/schema check and forced-RLS check cover the 7 new tables). Compiled locally with no warnings; not runnable on the owner's PC (Smart App Control).
- Web: typecheck, production build and **25 tests** (2 new: odontogram records a finding for the selected tooth with form options; eye record shows each eye separately with the IOP flag; axe checks). Also run locally: 25 passed.
- Bundles 5 / 5; e2e Playwright 3 / 3; ai-service; security passed.

## Known gaps
- Not yet demoed by the owner (M5, M6 and M7 demos pending).
- Dental: no graphical surface drawing, periodontal charting or imaging. Vision: no visual fields, OCT, imaging or prescription printouts.
- New structured measurement columns need a pack release; forms configure options and rules of the existing fields.
- Technical controls only; no clinical-safety certification or medical-device claim.
