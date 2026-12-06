# Dental and Vision specialty packs — how they work

Packs `specialty.dental` (licence `DENTAL:pack`, bundle `dental-clinic`) and `specialty.vision` (licence `VISION:pack`, bundle `eye-clinic`). Each depends only on ClinicOS and Core, keeps its data in its own schema (`specialty_dental`, `specialty_vision`) and reaches patients and encounters through the ClinicOS contract `IClinicRecords` (no cross-schema joins). Status: **development — synthetic data only**.

## Switching packs on and off
A pack is active for a clinic when the clinic holds its licence and the module is enabled (Administration → Modules, or the onboarding templates **Dental clinic** / **Eye clinic**). No code changes are involved. When a pack is disabled:
- its API answers 404 and its pages and navigation disappear;
- ClinicOS keeps working (patients, appointments, notes, billing);
- its records are kept, and reappear unchanged when the pack is enabled again.

## Dental pack
| Feature | Rules |
|---|---|
| Odontogram | FDI two-digit notation (11–48 permanent, 51–85 primary; also a database CHECK); surfaces M, O, D, B, L; each tooth shows its latest finding |
| Findings | Validated against the clinic's published **dental-finding** form (options, required-when rules) — publish a new form version in Configuration to change them; falls back to a built-in form if none is published. Findings are permanent (database trigger); a mistake is marked "entered in error" with a reason and the tooth falls back to its previous state |
| Treatment plan | Items move through the clinic's published **treatment-plan** workflow (proposed → accepted → in progress → completed / declined); completion needs `clinicos.notes.sign`. Items are managed by the pack, so the generic Workflows page cannot move them |
| Recalls | Created directly or from a finding's "recall in (months)"; default interval `specialty.dental.recall.defaultMonths`; due list on Clinic → Dental recalls |

## Vision pack
| Feature | Rules |
|---|---|
| Laterality | Every measurement belongs to the **right** or **left** eye, one row per eye per exam ("both" is refused for measurements, also by a database CHECK); right eye (OD) is always shown first |
| Examination | Per eye: visual acuity (Snellen fraction such as 6/6 or 20/20, or CF/HM/LP/NLP), IOP 0–80 mmHg, and other fields from the clinic's published **eye-exam** form (e.g. IOP method required when IOP is recorded, pupil dilated) |
| Refraction | Sphere ±30 D and cylinder ±10 D in 0.25 D steps, axis 1–180° required with a cylinder and refused without one, add 0–4 D (service and database CHECKs) |
| IOP reference | Values above `specialty.vision.iop.upperReference` (default 21 mmHg) are highlighted as above the reference range — a display aid, not a diagnosis |
| Corrections | Exams are permanent (UPDATE/DELETE revoked); a correction is a new exam referencing the original with a reason; the original is shown as corrected |
| Procedures and follow-ups | A procedure records the eye (right, left or both); follow-up visits are scheduled from `specialty.vision.followUp.scheduleDays` (default 1, 7 and 30 days) and move through the clinic's published **procedure-follow-up** workflow; reviewing needs the findings, closing needs `clinicos.notes.sign`; due list on Clinic → Eye follow-ups |

Both packs require the patient's recorded consent to treatment before clinical data is recorded, audit every action against the patient (identifiers only), and never write anything with AI.

## Demo (Codespaces, synthetic data)
1. Create two tenants: one from **Dental clinic**, one from **Eye clinic**; add yourself as administrator of both.
2. In the dental clinic: register a patient, record treatment consent, open *Dental chart*, click a tooth, record a finding with a recall; plan a filling and move it through its stages.
3. In the eye clinic: open *Eye record*, record both eyes (try a cylinder without an axis to see the rule), record a procedure and review its first follow-up.
4. Administration → Modules in the dental clinic: disable the Dental pack — the chart link disappears and ClinicOS still works; enable it again — the chart is unchanged.

## Known limitations
- No graphical tooth surfaces (the chart shows surfaces as letters), no periodontal charting, no dental imaging.
- No visual-field, OCT or imaging data; no prescription (spectacle/contact lens) printouts.
- Configuration of the finding and exam forms covers options and rules; new structured columns (e.g. extra refraction fields) need a pack release.
- Technical controls only; no clinical-safety certification or medical-device claim.
