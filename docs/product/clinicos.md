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

## Permissions (general-clinic template)
| Role | Permissions |
|---|---|
| Doctor | patients.read, appointments.manage, notes.write, notes.sign (MFA), followups.manage, reports.read |
| Front desk | patients.read, patients.register, consent.manage, appointments.manage, followups.manage, billing.manage |

Tenant administrators also hold `clinicos.practitioners.manage`. A member becomes a practitioner when an administrator adds them (Clinic → Practitioners).

## Demo (Codespaces, synthetic data)
1. `bash scripts/dev-start.sh`; sign in as `synthetic.admin`, become operator, create a tenant from the **General clinic** template and add `synthetic.admin` and `synthetic.user` as administrators.
2. Clinic → Practitioners: add `synthetic.admin`.
3. Clinic → Patients: register an invented patient, then try registering the same details again to see the duplicate warning. Record treatment consent.
4. On the patient: book an appointment; on Appointments: check in, start the encounter.
5. Write the note, save, sign (sign in again when asked), close the encounter; add a follow-up.
6. Bill the patient: add lines, issue, record a part payment and the rest; print the receipt.
7. Clinic overview shows the figures; the audit log shows every access to the record.

## Known limitations
- No merge of duplicate records; no patient portal; no document outputs other than the printable receipt (no PDF generation).
- The configurable `general-intake` form and the template's `appointment` workflow are published by onboarding but not yet used by these screens (appointments follow ClinicOS's own state rules).
- Appointment times are stored in UTC and shown in the browser's time zone; no per-site time zones or working hours yet; no recurring appointments or reminders.
- Site/location-scoped roles are not yet used in access decisions.
- Single currency per organization (`clinicos.billing.currency`: INR or EUR); no taxes, discounts, refunds, credit notes or insurance claims.
- No FHIR mapping yet (planned with HealthConnect, M8).
- These are technical controls only; no claim of compliance with any health-records, privacy or e-signature regulation.
