# P1 report — pilot readiness (application complete, hosting deferred)

**Date:** 2026-12-09 · **Branch:** `dev` → `main` when green · **Evidence:** GitHub Actions (PostgreSQL 17, Keycloak, Mailpit, ai-service, Chromium)
**Status:** application slices done and green; **stopped for the owner's testing**. Hosting (P1.8) is deferred by the owner's decision of 2026-12-09: the application is finished and tested first, then hosted on AWS.

## What was built in P1

| Slice | What a clinic gets | CI evidence |
|---|---|---|
| P1.1 Branding & documents | Letterhead (address with Indian states and PIN, GSTIN, registration number, logo, colour, footer, time zone) with live preview; invoice, receipt and visit-summary PDFs; first print archived as the original, later prints marked as copies; A4/A5 | green on 5e7ae26 |
| P1.2 Allergies & prescriptions | Allergies on the patient; prescriptions written in the encounter, signed with a fresh second factor, PDF with prescriber and registration number, void with reason | green on c05d037 |
| P1.3 Price list & estimates | Price list (codes, categories, retire/restore); estimates per patient and tooth, validity, issue, PDF, patient decision, one-time conversion to an invoice | green |
| P1.4 Billing for real clinics | GST (CGST+SGST or IGST) per line with SAC codes, discounts with permission and reason, credit notes and refunds, day close by payment method, accountant CSV | green on ec7c77b |
| P1.5 Reminders | Appointment and recall reminders with consent checks and editable English/Hindi templates; **development outbox only — nothing is sent until a messaging provider is chosen** | green on 41b92ed |
| P1.6 X-rays & images | Dental images per patient and tooth, viewer, DICOM kept for download, entered-in-error marking, audited opening | green on aa6ef50 |
| P1.7 Getting data in & daily use | CSV patient import with preview and duplicate check, working hours and time off with a week calendar, reversible patient merge, Hindi interface (draft) | green on eea5e47 |
| P1.9 Pilot pack | Demo data for an empty clinic (off by default), suspending members and removing roles, onboarding guide, front-desk and dentist guides, support runbook, feedback channel, privacy-notice and consent templates for counsel | green on c0df345 |
| P1.10 Setup checklist | Each module reports its own setup steps from its own records; Home shows the checklist for the modules the organization uses, only the steps each person may do; the clinic overview shows the next step | green on 11fee22 |
| P1.11 Eye clinic readiness | Signed spectacle prescriptions (powers frozen at signing, final, voidable, PDF original and copies), eye demo data, eye screens in Hindi | green on 11fee22 |
| P1.12 Periodontal charts & lab work | Six-site periodontal charts (permanent, corrections as new charts, counts as a display aid only); dental lab orders from order to fitting with a lab slip that names no patient; open lab work list | green on aabfff0 |
| P1.13 Contact-lens prescriptions | Contact-lens prescriptions (prescriber's powers, base curve, diameter, wear, replacement) with the same signing, finality and PDF as spectacles | green on 7e46145 (all jobs) |

## Gate
| Gate item (plan) | Result |
|---|---|
| 1. Clinic day, end to end | **Automated part passes**: `ClinicDayApiTests` walks onboarding → letterhead and GST → CSV import → booking and reminder → check-in → tooth finding and signed note → accepted estimate → treatment completed (signed) → signed prescription PDF → GST invoice with discount → UPI payment and receipt PDF → recall reminder → encounter close → day close and overview figures (green on aabfff0). **Owner demo: pending** (this test stop). |
| 2. Restore drill | **Not done** — needs the hosted environment (P1.8, deferred to AWS). |
| 3. Security baseline (ZAP scan, TLS) | **Not done** — needs the hosted environment. The CI security job (dependency and secret checks) passes on every run. |
| 4. Owner sign-off and legal checklist | **Pending** — owner testing now; the legal checklist (DPDP Act, clinic agreement, provider terms, prescription rules) is an owner task with counsel. |

Real patient data stays off: no hosting, no backups of record, no malware scanning of uploads and no messaging provider yet.

## Commands run in this environment
- `dotnet build HealthOS.slnx` — succeeds with no warnings. .NET tests **cannot run on the owner's PC** (Smart App Control blocks freshly built test binaries); they run in CI.
- `pnpm` web: `npx tsc --noEmit` clean; `npx vitest run` — **49 / 49 passed** locally.
- CI on every push: .NET (unit, architecture, integration against PostgreSQL), web, ai-service, security, five bundles, end-to-end browser tests.

## How to test (owner)
Follow `docs/operations/codespaces.md` (branch `main`), then:
1. **Dental clinic:** create a tenant from **Dental clinic**, India; appoint yourself; on **Home** work through the setup checklist; on **Clinic** click **Fill with demo data**. Then: book and check in a patient, chart a tooth, write and sign a note (you will be asked to sign in again with your code), estimate and accept, complete the treatment, write and sign a prescription and download its PDF, issue an invoice with a discount, take payment and download the receipt, set a recall, record a periodontal chart, order lab work and print the lab slip, and close the day under **Billing**.
2. **Eye clinic:** a second tenant from **Eye clinic**; fill with demo data; open a patient's **Eye record**, sign a spectacle prescription and a contact-lens prescription, download both PDFs (the second download says DUPLICATE COPY), review a procedure follow-up.
3. **Hindi:** switch the language in the top bar and walk the same screens.
4. Report anything through the **Pilot feedback** issue form (no patient details).

## Known gaps
- **Hosting and operations (P1.8):** deferred to AWS; no backups, monitoring, TLS deployment, malware scanning or ZAP scan yet.
- **Messaging:** reminders stay in the development outbox until an SMS/WhatsApp provider (India: DLT registration) is chosen.
- **Hindi:** draft translations; native-speaker review with clinic staff still needed. PDFs are Latin-script only (ADR-0008).
- **Dental:** no graphical surface drawing, orthodontic or implant records, or electronic exchange with labs.
- **Eye:** no visual fields, OCT or imaging, no contact-lens trial fittings, no optical shop.
- **Not in P1:** hospitals (HospitalOS, spec M10 — to be planned after this test stop, as the owner asked), FHIR/hospital integration (M8), online payments, patient portal, insurance claims, inventory, AI drafting with a real model.
- No regulatory compliance or certification is claimed.
