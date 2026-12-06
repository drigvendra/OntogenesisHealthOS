# M6 Report — ClinicOS AI standalone v1

**Date:** 2026-12-06 · **Branch:** `dev` → `main` when green · **Evidence:** GitHub Actions (PostgreSQL 17, Keycloak, Mailpit, ai-service, Chromium)

## Gate (spec §9): "deploy Core + ClinicOS only with no CareOps dependency; safety and data integrity tests pass"

| Gate item | Evidence | Result |
|---|---|---|
| Core + ClinicOS only | `clinicos.core` depends only on platform modules (audit, configuration, identity, notifications). The `clinicos` bundle builds alone and its package contains only `clinicos.core` — no CareOps, AI, pack or MedTech assembly (CI bundle job: "bundle clinicos: clinicos.core"; also built locally) | ✅ CI |
| Registration → appointment → encounter → clinician-approved note → follow-up → billing/receipt | `Registration_to_receipt_with_signed_note_follow_up_and_reports` | ✅ CI |
| Consent | `Consent_is_required_and_withdrawal_stops_new_encounters` | ✅ CI |
| Safety: who can sign, what signing means | Same flow test: front desk cannot start encounters or sign; another doctor cannot sign; the encounter's practitioner needs a fresh MFA sign-in (401 otherwise) and a stated meaning (400 otherwise); signature SHA-256 recorded; encounter closes only with a signed note | ✅ CI |
| Data integrity: signed notes final, corrections are signed amendments | `Signed_notes_are_final_and_corrections_are_signed_amendments` | ✅ CI |
| Data integrity enforced by the database | `Database_enforces_clinical_and_billing_integrity`: signed note UPDATE refused (23514), overlapping appointment refused (23P01), line on issued invoice / total change / overpayment refused (23514), payment UPDATE and patient/note DELETE refused (42501), RLS hides rows from another tenant | ✅ CI |
| Duplicate detection | Flow test: same and similar name + date of birth flagged (409 with candidates); registering anyway needs a stored reason | ✅ CI |
| Clinical audit | Flow test: registration, record opening, search, consent, booking, encounter, signing, invoice and payment are audited; audit details contain no names or clinical text | ✅ CI |
| Basic reports | Flow test: new patients, completed appointments, encounters, invoiced/collected/outstanding | ✅ CI |
| Isolation and licensing | `Other_clinics_and_unlicensed_tenants_have_no_access` + generic forced-RLS test over all ten `clinicos` tables + EF/schema check | ✅ CI |
| Demo | Steps in `docs/product/clinicos.md`. **Not yet demoed by the owner.** | ⏳ owner |

## Delivered
| Area | What |
|---|---|
| `clinicos.core` 0.2.0 | Patients (MRN numbering, duplicate detection, demographics), consent (treatment / data processing / communication), practitioners, appointments (check-in, cancel, no-show), encounters, SOAP notes with practitioner e-signature and signed amendments, follow-ups with assignment notifications, invoices (draft → issued → void), payments with numbered receipts, clinic summary report, capabilities endpoint |
| Database | 10 tables, all with forced RLS; deletes revoked; triggers for double booking (with a per-practitioner advisory lock), final signed notes, invoice freezing and payment ceilings (with a per-invoice lock) |
| SDK | `HealthOsClaims.CanSignElectronically` (MFA + auth_time within 5 minutes) |
| admin-web | Clinic section: overview, patient search and registration (duplicate warning), patient chart (consent, booking, walk-in, follow-ups, invoices), schedule, encounter and note signing (sign-in-again link), follow-ups, billing, printable receipt, practitioners; synthetic-data notice |
| Templates | general/dental/eye clinic roles include consent, follow-ups and reports; Dental and Vision packs now require `clinicos.core ^0.2.0` |
| Docs | `docs/product/clinicos.md` (flow, rules, permissions, demo, limitations) |

## Tests
CI run 47662290545, commit d16451b — all 10 jobs green.
- .NET: **182 / 182 passed, 0 skipped** (177 before M6 + 5 new `ClinicOsApiTests`, against PostgreSQL 17). Compiled locally with no warnings; not runnable on the owner's PC (Smart App Control).
- Web: typecheck, production build and **23 tests** (5 new: duplicate warning with reason, only the encounter's practitioner gets the sign panel, signed notes shown as final, printable receipt, money input parsing; axe accessibility checks). Also run locally: 23 passed.
- Bundles: 5 / 5 (`clinicos` = `clinicos.core` only).
- e2e via `scripts/dev-start.sh`: Playwright 3 / 3; ai-service; security (gitleaks, SBOM) passed.

## Known gaps
- Not yet demoed by the owner.
- No merge of duplicate records; no PDF/document outputs beyond the printable receipt; no reminders, recurring appointments, working hours or per-site time zones.
- The configurable `general-intake` form and the template's `appointment` workflow are not yet used by the ClinicOS screens.
- Site-scoped roles still not used in access decisions.
- Billing: one currency per organization; no taxes, discounts, refunds, credit notes or insurance.
- No AI documentation drafts yet (planned later behind the AI add-on, drafts only with clinician attestation); no FHIR mapping (M8).
- Synthetic data only; technical controls only — no claim of compliance with any health-records, privacy or e-signature regulation.
