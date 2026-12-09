# Pilot readiness plan — dental clinic ("P1")

**Status:** approved by the owner 2026-12-07 — pilot country **India** · **Decision record:** ADR-0007 (Accepted) · **Date:** 2026-12-07

## Goal
A small dental clinic (1–3 dentists, one front desk) can run a full working day in HealthOS: book and remind patients, examine and chart, plan and estimate treatment, write prescriptions, bill with the right tax lines, print documents, attach X-rays, and bring in its existing patient list. The pilot runs in a hosted, backed-up environment under supervision.

## Gate
1. **Clinic day, end to end (automated + owner demo):** import patients → book → reminder queued → check-in → chart and note → treatment estimate accepted → treatment → prescription PDF → invoice with tax and discount → payment → receipt PDF → recall reminder. Synthetic data.
2. **Restore drill:** a backup of the pilot environment is restored into a fresh environment and the restored data matches (row counts + audit chain verification).
3. **Security baseline:** automated web vulnerability scan (OWASP ZAP baseline) with no high findings; TLS only; secrets outside the repository.
4. **Owner sign-off** on the demo and on the legal checklist below. Real patient data stays off until that checklist is done and the owner authorizes it in writing.

## Quality bar (owner requirement: world-class UI, features, customizability, configurability)
Every slice must meet these before it is reported done:
- **UI:** consistent with the design system; responsive to phone width; keyboard-accessible with axe checks in tests; clear empty, loading and error states; live previews where the user configures something visible (e.g. documents); no dead or placeholder controls; actions offered only to people who may take them.
- **Configurability:** clinic-specific choices (prices, tax rates, templates, reminder timing, paper size, branding) are settings or definitions changeable by an administrator without code; defaults suit India.
- **Customizability:** documents carry the clinic's own branding; message and document texts are editable templates; forms follow the clinic's published definitions.
- **Integrity:** final records are immutable and corrections are explicit; every action is audited (identifiers only).

## Slices (each one: code + tests + CI green before the next)

| # | Slice | What is built | Notes / limits |
|---|---|---|---|
| P1.1 | **Clinic profile & documents** | Organization branding profile in Core (name, address with Indian states and PIN, GSTIN, registration number, logo, brand colour, footer, time zone) with live letterhead preview; server-side PDFs for invoice, receipt and visit summary; originals archived immutably in `core.documents`, later prints marked as copies; paper size A4/A5 setting | PDFsharp/MigraDoc (MIT) chosen by the owner — ADR-0008; Latin-script PDFs only, Devanagari refused with a pointer to the print view |
| P1.2 | **Prescriptions** | Practitioner writes a prescription in an encounter: drug name, strength, dose, frequency, duration, instructions (free text lines); signed like a note (fresh MFA); printable PDF with practitioner name and registration number; reprints marked "copy" | Written by the clinician only. No drug database, interaction checking or dose suggestions (not in scope; no AI) |
| P1.3 | **Treatment estimates** | Clinic price list (codes, categories, retire/restore, price changes audited); estimates per patient with lines per treatment/tooth, validity (setting `clinicos.estimates.validDays`), issue (fixed), PDF, patient decision recorded with method, one-time conversion to a draft invoice; dental chart can price the open treatment plan | Patient e-signature on tablet is out of scope for P1 |
| P1.4 | **Billing for real clinics** | Tax lines (rate per line, tax ID on the invoice, tax summary), discounts (line or invoice, with reason and permission), credit notes for refunds (never edit an issued invoice), daily cash summary, CSV export for the accountant | Tax rates are configuration with **no built-in claim of correctness**; the clinic's accountant confirms them (healthcare-service tax treatment differs by country and service) |
| P1.5 | **Reminders** | Appointment and recall reminders scheduled automatically (e.g. 24 h before; recall due date), respecting the patient's *communication* consent and opt-out; message templates per clinic; delivery log; `IMessageSender` interface with a **development outbox** (visible in the UI as "not sent — no provider configured") | A real SMS/WhatsApp provider needs the owner's choice, account and (in India) sender/template registration; adapter built only then |
| P1.6 | **X-ray & image attachments** | Upload images (JPEG/PNG; DICOM files stored and downloadable, not rendered) to a patient, encounter or tooth; thumbnails and an image viewer on the dental chart; classified PHI | Malware scanning still a hook (M4 gap) — must be connected before real files (part of P1.8) |
| P1.7 | **Getting data in & daily use** | CSV patient import with preview, duplicate check, error report and audit; week calendar view per practitioner with working hours and breaks; patient merge (two records → one, with full history kept and reversible audit); UI translation framework with Hindi as the first extra language | Import of other systems' formats only via CSV for P1 |
| P1.8 | **Pilot environment** | One deployment recipe (Docker Compose on a single VM or a managed container service — owner choice) with TLS, managed PostgreSQL or nightly encrypted backups + point-in-time recovery, real SMTP, structured logs and uptime alerts, malware scanner (ClamAV) wired to `core.documents`, restore drill script, ZAP baseline scan in CI | Hosting account, region and domain are owner decisions; no real PHI until the legal checklist is done |
| P1.9 | **Pilot pack** | Synthetic demo clinic seeding, clinic onboarding guide, front-desk and dentist quick guides, support runbook, feedback channel, privacy notice and consent text **templates** marked "to be reviewed by counsel" | Templates are drafts, not legal advice |

### App completion before hosting (owner decision 2026-12-09)
The owner decided to finish and test the application first and host it afterwards on **AWS** as the flagship product. P1.8 waits until then; these slices come first:

| # | Slice | What is built | Notes / limits |
|---|---|---|---|
| P1.10 | **Setup checklist** | Each module reports its own setup steps from its own records (SDK `ISetupContributor`); `GET /api/core/setup` combines the steps of the modules active in the organization and shows each person only the steps they may act on; checklist on Home, reminder with the next step on the clinic overview | Generic for every template (clinic, dental, eye, pharma QA, equipment): a new module adds its steps without changing Core |
| P1.11 | **Eye clinic readiness** | Spectacle prescription PDF from an eye exam's refraction, eye demo data, Hindi for the eye screens | Same quality bar as the dental slices |

Order: P1.1 → P1.2 → P1.3 → P1.4 → P1.5 → P1.6 → P1.7 → P1.8 → P1.9. P1.1–P1.7 need no owner decisions beyond the PDF library ADR; P1.8 needs the hosting decisions; the real reminder adapter needs the provider decision.

## Progress
| Slice | Status | Evidence |
|---|---|---|
| P1.1 Branding & documents | ✅ done | CI green on 5e7ae26 (main) |
| P1.2 Allergies & prescriptions | ✅ done | CI green on c05d037 (main); .NET 189/189 |
| P1.3 Treatment estimates & price list | ✅ done (CI green on 47840854520; .NET 190/190) | price list with codes/categories, estimates (draft → issued → accepted/declined, expiry), estimate PDF, one-time conversion to invoice, "estimate open treatment" from the dental chart |
| P1.4 Billing for real clinics | ✅ done (CI green on ec7c77b; .NET 192/192) | tax mode setting (none / GST), GST per line from the price list (rate, SAC), CGST+SGST or IGST, line discounts with permission and reason, credit notes with optional refunds (never editing issued invoices), day close by payment method in the clinic's time zone, accountant CSV; Configuration Studio "whole organization" (`*`) scope fixed |
| P1.5 Reminders | ✅ done (CI green on 41b92ed; .NET 193/193) | appointment reminders (hours before, configurable) and dental recall reminders (days before) queued per subject, communication consent and phone checked at send time, clinic templates in English and Hindi with placeholders and live preview, outbox with masked numbers; **development outbox only — nothing is sent until the owner chooses an SMS/WhatsApp provider** (India: DLT registration) |
| P1.6 X-ray & image attachments | ✅ done (CI green on aa6ef50, all jobs) | dental images (IOPA, bitewing, OPG, CBCT, photos) per patient and tooth, stored immutably in core.documents as PHI with content-checked type (JPEG/PNG/DICOM), gallery filtered by tooth, viewer with zoom/brightness/contrast/invert, DICOM kept for download, entered-in-error marking, every opening audited |
| P1.7 Getting data in & daily use | ✅ done (CI green on eea5e47, all jobs) | CSV patient import (preview, row errors, duplicates against the register and within the file, import with reason, audit); practitioner working hours and time off with booking guard (reason to override) and a week calendar in clinic time with click-to-book; reversible patient merge (records linked, never moved; read-only merged record; undo with reason); UI translation framework (per-browser language, dates follow it) with draft Hindi for menus, clinic overview, appointments, patients, calendar and import — more screens and native-speaker review to follow |
| P1.8 Pilot environment | ⏸ deferred: hosting on AWS after the app is complete and tested (owner, 2026-12-09) | — |
| P1.9 Pilot pack | ✅ done (CI green on c0df345, all jobs; done ahead of P1.8 as it needs no hosting decision) | demo data for an empty clinic (`ClinicOS:DemoData:Enabled`, off by default; invented patients, a week of appointments, unsigned draft notes, invoices, estimate, follow-ups; dental findings, plans and recalls), member suspension and role removal (an active administrator always remains), `docs/pilot/` onboarding guide, front-desk and dentist quick guides, support runbook, feedback channel with a no-patient-data issue form, privacy notice and consent text templates marked for counsel review. Operations sections of the runbook wait for P1.8 |
| P1.10 Setup checklist | ✅ done (CI green on 11fee22, all jobs) | modules report their own steps (`ISetupContributor`), `GET /api/core/setup`, Home checklist, next-step reminder on the clinic overview |
| P1.11 Eye clinic readiness | ✅ done (CI green on 11fee22, all jobs) | signed spectacle prescriptions (final, voidable, PDF original + copies), eye demo data, eye screens in Hindi |
| Clinic day (gate item 1, automated) | ✅ passing (CI green on aabfff0) | `ClinicDayApiTests`: onboarding → letterhead and GST → CSV import → booking and reminder → check-in → finding and signed note → accepted estimate → treatment completed → signed prescription PDF → GST invoice with discount → payment and receipt PDF → recall reminder → day close. The owner demo is still to do |
| P1.12 Periodontal charts and lab work | ✅ done (CI green on aabfff0, all jobs) | six-site perio charts (permanent, corrections as new charts, counts as display aid), dental lab orders from order to fitting with lab slip PDF (no patient name) and open-work list |
| P1.13 Contact-lens prescriptions | ✅ done (CI green on 7e46145, all jobs) | contact-lens prescriptions with prescriber-entered powers, base curve and diameter, wear and replacement; same signing, finality and PDF as spectacles |

## Decisions needed from the owner
| Decision | Needed for | Recommendation |
|---|---|---|
| First pilot country | tax lines, reminder provider, language, legal checklist | India (Hindi as first extra language) |
| SMS / WhatsApp provider | real reminders (P1.5 adapter) | Decide after a short comparison of cost, India DLT support and WhatsApp Business API availability; until then the outbox |
| Hosting | P1.8 | Managed PostgreSQL + container hosting in an India region; single small VM acceptable for a supervised pilot |
| Domain and sender email | P1.8 | A subdomain for the pilot; transactional email service |
| Real data for the pilot | after the gate | Dry-run pilot on synthetic data first; real data only after the legal checklist and written authorization |

## Legal and organisational checklist (owner, with qualified advice)
- Data-protection obligations for the pilot country (in India: Digital Personal Data Protection Act 2023 and rules; health-record retention expectations) — controller/processor roles, consent wording, breach process.
- Agreement with the pilot clinic (data processing, support, liability, exit/export of their data).
- Hosting and messaging providers' data-processing terms and data location.
- Professional/medical-council requirements for prescriptions and records in the pilot state/country.

None of these are claimed as satisfied by the software.

## Not in P1
Hospital integration and FHIR (M8), online payments and patient portal, insurance claims, inventory, lab orders, AI note drafting, mobile apps, multi-clinic chains beyond what Core already supports.
