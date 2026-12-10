# Dental, Vision and General practice packs — how they work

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

### Periodontal charts and lab work (Dental pack 0.3.0)
| Feature | Rules |
|---|---|
| Periodontal chart | Permanent teeth (11–48), six sites per tooth in the order DB, B, MB, DL, L, ML: probing depth 0–15 mm, recession −5 to 15 mm, bleeding on probing (needs a depth); mobility 0–3; furcation 0–3 on molars and upper first premolars only; a tooth can be charted as missing. Only the teeth filled in are saved. Charts are permanent (UPDATE/DELETE revoked); a correction is a new chart with a reason, and the original is shown as corrected. Counts (bleeding %, sites 4–5 mm and ≥ 6 mm, mean depth) are a display aid to compare visits — no diagnosis, classification or staging is made |
| Lab work | An order names the laboratory (suggested from the setting `specialty.dental.labs`), the work (crown, bridge, denture, …), teeth, shade, material, instructions, the date needed and optionally the planned treatment it is for. It moves ordered → sent → received → fitted, one step at a time, or is cancelled with a reason; each step is timed and audited and orders are never deleted. Numbered LAB-NNNNNN per clinic. The **lab slip** PDF identifies the patient by record number, age and sex only. Open work, soonest due first, is listed on Clinic → Dental recalls |

## Vision pack
| Feature | Rules |
|---|---|
| Laterality | Every measurement belongs to the **right** or **left** eye, one row per eye per exam ("both" is refused for measurements, also by a database CHECK); right eye (OD) is always shown first |
| Examination | Per eye: visual acuity (Snellen fraction such as 6/6 or 20/20, or CF/HM/LP/NLP), IOP 0–80 mmHg, and other fields from the clinic's published **eye-exam** form (e.g. IOP method required when IOP is recorded, pupil dilated) |
| Refraction | Sphere ±30 D and cylinder ±10 D in 0.25 D steps, axis 1–180° required with a cylinder and refused without one, add 0–4 D (service and database CHECKs) |
| IOP reference | Values above `specialty.vision.iop.upperReference` (default 21 mmHg) are highlighted as above the reference range — a display aid, not a diagnosis |
| Corrections | Exams are permanent (UPDATE/DELETE revoked); a correction is a new exam referencing the original with a reason; the original is shown as corrected |
| Procedures and follow-ups | A procedure records the eye (right, left or both); follow-up visits are scheduled from `specialty.vision.followUp.scheduleDays` (default 1, 7 and 30 days) and move through the clinic's published **procedure-follow-up** workflow; reviewing needs the findings, closing needs `clinicos.notes.sign`; due list on Clinic → Eye follow-ups |
| Spectacle prescriptions (P1.11) | Written from an examination with sphere or cylinder by a member with `specialty.vision.spectacles.sign` (ophthalmologist and optometrist roles in the eye-clinic template): lens type (single vision, bifocal, progressive — the last two need an Add for each eye), use (distance, near, constant), optional pupillary distance (40–80 mm, 0.5 mm steps) and notes. Signing needs a multi-factor sign-in within 5 minutes and a stated meaning. The powers are **copied** from the exam at signing, so correcting the exam later never changes a prescription already given; a corrected exam cannot be prescribed from. Numbered SP-YYYY-NNNN per clinic; valid for `specialty.vision.spectacles.validMonths` (default 12). Final in the database (a trigger refuses changes; DELETE revoked); a mistake is voided with a reason. PDF with the clinic letterhead, prescriber name and registration number (from the practitioner profile, if any); the first print is archived in core.documents as the original, later prints say DUPLICATE COPY. No lens power is suggested or calculated |
| Contact-lens prescriptions (P1.13) | Same record, signing, finality, voiding and PDF as spectacles, numbered CL-YYYY-NNNN. Lens type (soft, soft toric, rigid gas-permeable), wear (daily or extended), replacement (daily to yearly), optional brand. Powers are **entered by the prescriber** (the form starts from the examination's values, because contact-lens powers usually differ) and each eye with a power needs a base curve (6.5–10.0 mm) and diameter (8.0–16.0 mm); the same refraction step rules apply. The PDF adds care advice |
| Demo data (P1.11) | In an empty eye clinic where demo data is allowed, **Fill with demo data** adds eye prices, six examinations with refraction and two procedures with their follow-ups. No prescription is signed |

## General practice pack (`specialty.general`)
In the **clinicos** and **full** bundles, switched on by the **General clinic** template (doctor: record and sign; front desk: record vitals). Clinic → **Vitals & certificates**, a **Vitals & certificates** button on the patient record, and a **Vital signs** card on the record showing the latest readings.

| Feature | Rules |
|---|---|
| Vital signs | Blood pressure (both numbers, 50–300 / 20–200 mmHg, lower below upper), pulse 20–250, temperature in °C (30–45) or °F (86–113) kept in the unit measured, breathing rate 4–80, SpO₂ 50–100 %, weight 0.5–400 kg, height 30–250 cm, blood sugar 20–800 mg/dL with its timing (fasting, random, after a meal), note. At least one reading; the time taken may be up to 7 days back. Service and database CHECKs |
| BMI | Weight / height² when both are in the same set |
| Flags | For adults (18+): BP ≥ 140/90 or < 90/60, pulse < 50 or > 100, temperature ≥ 38 °C / 100.4 °F or < 35 °C / 95 °F, breathing < 12 or > 20, SpO₂ < 95 %, fasting sugar ≥ 126 or other sugar ≥ 200 mg/dL; sugar < 70 mg/dL at any age. Shown with a warning icon and screen-reader text, never by colour alone — a display aid, not a diagnosis |
| Corrections | Readings are permanent (UPDATE/DELETE revoked); a correction is a new set naming the old one, with a reason; each set can be corrected once |
| Medical certificates | Sick leave (unfit from–to, at most 90 days), fitness (fit from a date, to resume normal duties or for a stated purpose) or in the doctor's own words; optional condition and remarks; examination date up to 30 days back. Signed by a member with `specialty.general.certificates.sign` with a multi-factor sign-in within 5 minutes and a stated meaning; numbered MC-YYYY-NNNN per clinic; final in the database (trigger; DELETE revoked); voided with a reason. PDF with letterhead, the doctor's name, registration number and signature image (from the practitioner profile); the first print is archived as the original, later prints say DUPLICATE COPY. The clinic's certificate register lists everything signed in a chosen period |
| Diagnosis list | Each patient's conditions (name, since when, note), written by a member with `specialty.general.conditions.write` (doctor role in the General clinic template); name suggestions while typing, any name accepted; no codes yet. A condition is on the active list once (case and spaces ignored). Never deleted (DELETE revoked): marked resolved (and active again), or entered in error with a reason, which is final; name, patient and who recorded it cannot change (database trigger). Active conditions show as chips in the patient header |
| Conditions in your clinic | On the Vitals & certificates page: how many patients have each active condition; choosing one lists those patients with their latest BP, sugar and weight, least recently measured first (for calling them back) |
| Trends | On the patient's Vitals & certificates page: line charts of BP (upper and lower), weight and blood sugar once there are two readings; corrected readings are left out; dashed lines at the adult flag limits; the readings table is the text alternative |
| Demo data | Four demo patients get three sets of readings each over three months (so trends show). Nothing is signed |

Not built yet (next): lab orders and results, vaccination records.

All packs require the patient's recorded consent to treatment before clinical data is recorded, audit every action against the patient (identifiers only), and never write anything with AI.

## Demo (Codespaces, synthetic data)
1. Create two tenants: one from **Dental clinic**, one from **Eye clinic**; add yourself as administrator of both.
2. In the dental clinic: register a patient, record treatment consent, open *Dental chart*, click a tooth, record a finding with a recall; plan a filling and move it through its stages.
3. In the eye clinic: open *Eye record*, record both eyes (try a cylinder without an axis to see the rule), write and sign a spectacle prescription and download its PDF (the second download says DUPLICATE COPY), record a procedure and review its first follow-up.
4. Administration → Modules in the dental clinic: disable the Dental pack — the chart link disappears and ClinicOS still works; enable it again — the chart is unchanged.

## Known limitations
- No graphical tooth surfaces (the chart shows surfaces as letters); no orthodontic or implant-specific records; no exchange with laboratories other than the printed slip.
- No visual-field, OCT or imaging data; no contact-lens trial-fitting records (only the final prescription); no optical shop (frames, lens orders, stock).
- Configuration of the finding and exam forms covers options and rules; new structured columns (e.g. extra refraction fields) need a pack release.
- Technical controls only; no clinical-safety certification or medical-device claim.
