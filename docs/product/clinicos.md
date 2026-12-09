# ClinicOS — how it works

Module `clinicos.core` (licence feature `CLINICOS:core`, bundle `clinicos`). Runs on Core alone: no dependency on CareOps, HospitalOS or MedTechOS. Status: **development — synthetic data only**. No real patient data may be entered until the owner gives written authorisation (CLAUDE.md, hard rule 5).

## Flow
Registration (duplicate check) → consent → appointment → check-in → encounter → clinical note (SOAP) → **signed by the encounter's practitioner** → close encounter → follow-up → invoice → payments → receipt. Clinic overview and reports summarise activity and billing.

## Safety and integrity rules
| Rule | Where it is enforced |
|---|---|
| Possible duplicates (same name and date of birth, similar name and same date of birth, same phone or email) are shown before registering; registering anyway needs a reason, which is stored | Service |
| No encounter without the patient's recorded consent to treatment; withdrawing consent stops new encounters | Service |
| A practitioner cannot be double-booked | Database trigger with a per-practitioner lock (also under concurrency) |
| Only the encounter's own practitioner can sign its note, with the sign permission, a multi-factor sign-in within 5 minutes and a stated meaning; the signature is a SHA-256 over who, when, meaning and the note's content hash | Service + permission (MFA) |
| A signed note can never change; corrections are amendments (new version, reason required) that are signed again; the earlier version is kept and shown as superseded | Database trigger + service |
| An encounter closes only with a signed note and no unsigned draft | Service |
| Lines only on draft invoices; issuing freezes a total that must equal its lines; issued invoices can only be voided (with a reason, and only without payments) | Database triggers + service |
| Payments only on issued invoices, never above the balance (also under concurrency); payments are an append-only ledger with numbered receipts | Database trigger + revoked UPDATE/DELETE |
| No deletion of any clinical or billing record | DELETE/TRUNCATE revoked |
| Tenant isolation | Row-level security on all ten `clinicos` tables; module gate (404 without licence) |
| Clinical audit | Every registration, record opening (`clinicos.patient.viewed`), search, consent change, booking, encounter, note save/sign/amend, follow-up, invoice and payment is audited against the patient — identifiers only, never names or clinical text |
| Notifications | Follow-up assignment says only "A patient follow-up task is assigned to you" (no patient details, as it may be emailed) |
| No AI | Nothing in ClinicOS is written, suggested or signed by AI |
| Spreadsheet import (P1.7) | CSV preview first (nothing saved): every row validated like a registration and checked for duplicates against the register and within the file; import adds only clean rows, possible duplicates only with a recorded reason; consent is never imported; needs `clinicos.patients.import`; one audit event per import (counts only) |
| Working hours (P1.7) | Weekly sessions per practitioner in clinic local time (breaks are the gaps), time off by date; booking outside them is refused unless a reason is given, which is kept on the appointment and flagged in the audit. A practitioner without sessions has no hours restriction |
| Patient merge (P1.7) | The duplicate is linked to the surviving record; nothing is moved or rewritten (signed notes, issued invoices and prescriptions stay with the record they were made for). The survivor's chart, consents, allergies (also for the prescription allergy check) and the dental/vision records include the merged records. A merged record takes nothing new (service checks + database trigger); its booked appointments lead to encounters on the survivor. Needs both records active and no open encounter, draft invoice or draft estimate on the duplicate. Undo needs a reason; merge history is append-only (only the undo can be recorded, once) |

## Permissions (general-clinic template)
| Role | Permissions |
|---|---|
| Doctor | patients.read, appointments.manage, notes.write, notes.sign (MFA), followups.manage, reports.read |
| Front desk | patients.read, patients.register, consent.manage, appointments.manage, followups.manage, billing.manage |

Tenant administrators also hold `clinicos.practitioners.manage` and, by default only they, `clinicos.patients.import` and `clinicos.patients.merge`. A member becomes a practitioner when an administrator adds them (Clinic → Practitioners).

## Demo (Codespaces, synthetic data)
1. `bash scripts/dev-start.sh`; sign in as `synthetic.admin`, become operator, create a tenant from the **General clinic** template and add `synthetic.admin` and `synthetic.user` as administrators.
2. Clinic → Practitioners: add `synthetic.admin`.
3. Clinic → Patients: register an invented patient, then try registering the same details again to see the duplicate warning. Record treatment consent.
4. On the patient: book an appointment; on Appointments: check in, start the encounter.
5. Write the note, save, sign (sign in again when asked), close the encounter; add a follow-up.
6. Bill the patient: add lines, issue, record a part payment and the rest; print the receipt.
7. Clinic overview shows the figures; the audit log shows every access to the record.

## Demo data (P1.9)
Where the deployment allows it (`ClinicOS:DemoData:Enabled`, on in Development, off by default), a clinic with no patients is offered **Fill with demo data** on the Clinic overview (`clinicos.demo.seed`, held by tenant administrators). It creates invented patients (example.com emails, no phone numbers), consents, two allergies and a likely duplicate, practitioners with working hours, an example price list (if none), this week's appointments with today's past slots seen (draft notes left **unsigned**, invoices issued and paid or part-paid) or no-show, an issued estimate and follow-ups — all through the normal services as the signed-in member, so every rule and audit entry applies. With the Dental pack, `specialty.dental.demo.seed` adds findings, treatment plan items and recalls (only while the clinic has no dental records). See `docs/pilot/onboarding-guide.md`.

## Working with patients outside the clinic (December 2026)
| Feature | Rules |
|---|---|
| WhatsApp share | Appointment, invoice, estimate or signed prescription: HealthOS writes a short message (no clinical details) and opens the member's own WhatsApp on the patient's Indian mobile number. Needs the patient's consent to communication and the permission for that record; audited by kind and record, never the text. Documents (PDFs) are attached by the member in WhatsApp. Nothing is sent by HealthOS and no messaging provider is involved |
| UPI payment request | When the clinic sets `clinicos.billing.upiId` (and optionally `clinicos.billing.upiPayeeName`), an unpaid INR invoice shows a UPI QR with the exact balance and the invoice number, and the WhatsApp message carries the same link. HealthOS is not told when a payment is made: the clinic records it as usual. The invoice PDF is unchanged, so the archived original and later copies always match |
| Online booking | With `clinicos.booking.enabled` on, the public page `/book/<clinic code>` lists free times of active practitioners (working hours minus time off, appointments and pending requests) for `clinicos.booking.daysAhead` days. A visitor gives a name, an Indian mobile number and consent to be contacted; honeypot field, at most three open requests per number and sixty per clinic per hour. Nothing is booked until the front desk confirms for a registered patient (normal booking rules) or declines with a reason, on **Online bookings**, which also shows the link and a QR to print |
| Signing on a tablet | For a recorded consent or a decided estimate, the patient (or a parent or guardian) signs on screen. The statement they saw, their name and relation, the time and the member who handed over the device are kept with the PNG and its SHA-256 fingerprint; signatures are permanent and every capture and viewing is audited. The statements are short forms of the consent templates in `docs/pilot/templates/`, to be reviewed by counsel |
| Patient photo | One JPEG/PNG per patient (taken with the camera or uploaded, shrunk to 512 px in the browser), shown on the patient's page; adding, replacing, removing and viewing are audited |
| Reports | Period of local days (up to a year): invoiced, collected, discounts, tax, new patients, appointments, visits, no-show rate, daily charts, payment methods, top treatments, practitioners, appointment outcomes and outstanding balances by age; every table downloads as CSV, plus the accountant's GST export |

## Known limitations
- No patient portal.
- The configurable `general-intake` form and the template's `appointment` workflow are published by onboarding but not yet used by these screens (appointments follow ClinicOS's own state rules).
- Appointment times are stored in UTC; the calendar and working hours use the clinic's time zone (brand profile), other lists the browser's. One time zone per organization (no per-site zones yet); no recurring appointments; no drag-to-reschedule.
- Patient import accepts CSV only (save other formats as CSV first); duplicate checks run row by row, so a 5,000-row file takes a while to check.
- Hindi covers the menus, the clinic overview, appointment lists, the patients page, the calendar and the import page so far; other screens are still English. The Hindi text is a draft for native-speaker review. PDFs stay Latin-only (ADR-0008).
- Site/location-scoped roles are not yet used in access decisions.
- Single currency per organization (`clinicos.billing.currency`: INR or EUR); no insurance claims.
- No FHIR mapping yet (planned with HealthConnect, M8).
- These are technical controls only; no claim of compliance with any health-records, privacy or e-signature regulation.
