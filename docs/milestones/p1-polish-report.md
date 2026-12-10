# P1 polish report — visual quality, everyday features, go-live hardening

**Date:** 2026-12-10 · **Branch:** `dev` · **Evidence:** GitHub Actions (PostgreSQL 17, Keycloak, Chromium) and local web checks
**Status:** done and stopped for the owner's testing. This follows the P1 test stop (`p1-report.md`), at the owner's request of 2026-12-10 ("implement everything you suggested"). Hosting (P1.8, AWS) is still deferred.

## What was built

### Look and feel
| Item | What a clinic gets |
|---|---|
| Clinic cover photo | A photo of the clinic on Home and on the public booking page (Branding & documents → Cover photo, up to 1 MB). |
| Doctor photos and bios | Photo, qualification and a short introduction for each doctor, shown on the booking page and in the calendar. Each doctor can upload their own signature image, which is printed on their prescriptions and visit summaries. |
| Sign-in page | A redesigned, clinic-focused sign-in page. *A page branded per clinic is not possible before sign-in, because the clinic is only known afterwards (one sign-in for all clinics).* |
| Animations | Counting-up figures, a soft shimmer while loading and a small "pop" on success. All of them are switched off when the device asks for reduced motion. |
| Welcome tour, shortcuts | A five-step tour on the first visit. Keyboard shortcuts: `?` shows the list, `/` jumps to patient search, `g` then a letter opens a page, and Ctrl+K opens search. |
| Friendly error pages | A not-found page. If one page crashes, the menu keeps working and the page offers Try again and Reload. |
| Nicer PDFs | Brand colour strip, accent headings, a tinted panel for key facts, striped tables, and the doctor's signature image. |
| Phone and tablet | On phones the top bar fits one row with search underneath, and tables turn into labelled cards. The slide-out menu closes when you pick a page. Money uses Indian grouping (₹1,03,532) and dates read "10 Dec 2026, 9:00 am". |
| Visual tour | Screenshots of 15 pages at phone, tablet and laptop sizes, in light and dark mode, using invented data (`pnpm --filter @healthos/e2e visual`). The tour fails if any page scrolls sideways or throws an error. The screenshots were reviewed, and the issues they showed were fixed (top bar on phones, tall table rows, mixed money and date formats). |

### Features
| Item | What a clinic gets |
|---|---|
| Owner dashboard | "Business at a glance" on Home: collected today and this month, new patients and visits compared with the same days last month, a month-to-date collections chart, dues, no-show rate, top treatment, busiest doctor and patient rating. |
| Recalls with WhatsApp | Follow-ups due, plus patients not seen for 1–36 months, each with a WhatsApp message. The message never contains clinical details. |
| Treatment plans with staged payments | An instalment plan on an invoice (2–36 parts that add up to the balance). Each part shows paid, part-paid, overdue or due, and there is a list of what is due. |
| Stock | Items with receive, use and count movements. Quantity never goes below zero, and there are low-stock alerts. |
| Expenses and day close | Expenses (voided with a reason, never deleted). Daily cash closing: expected cash = cash in − cash refunds − cash expenses. A difference needs a note, and a closing is final. |
| Patient feedback | A personal WhatsApp link after a visit: one to five stars and a comment, answered once within 30 days. Patients who give 4–5 stars are then offered the clinic's review page (setting `clinicos.feedback.reviewUrl`, https only). Reports show the average, the spread of stars and recent comments. |
| Never lose work | Notes and patient registration keep what was typed in the browser tab (not on the computer after the tab is closed) and offer "restore / discard". You are warned before leaving with unsaved changes. When the sign-in ends, a "Sign in again" box brings you back to the same page. |
| Patient register | Clinic → Patients lists every patient, page by page (10–100 per page), with search as you type, quick filters with counts (upcoming visit, open follow-ups, balance due, not seen for 6+ months, new this month) and sorting. Each row shows last and next visit, follow-ups (overdue in red), balance due, consent and allergies, with Open and Call. Viewing the list is audited. Added after the owner's first test (`b0db620`). |
| General practice pack | For general physicians: vital signs (BP, pulse, temperature °C/°F, breathing, SpO₂, weight, height/BMI, blood sugar with timing) with adult-range flags as a display aid, permanent with corrections; signed medical certificates (sick leave, fitness, own words) with PDF, original/duplicate and voiding; certificate register; diagnosis list (never deleted: resolved or entered in error) with chips in the patient header and a clinic-wide count of patients per condition; trend charts of BP, weight and sugar; demo readings. Module `specialty.general`, switched on by the General clinic template. See `docs/product/specialty-packs.md`. |
| Prescription templates | Clinic → **Prescription templates**: the clinic's own templates listed, created (medicines + advice) and retired (typing the name). In a visit, "Add from a template" now adds its medicines to those already entered (same medicine not repeated, at most 20) instead of replacing them. No medicine or dose content ships with HealthOS. |
| Export all my data | Organization → Export all my data: one ZIP with a CSV per table (clinic, dental, eye, quality, organization), photos, signatures and logos as files, and a README. It needs a multi-factor sign-in, and every export is audited. Link secrets are left out, and spreadsheet formulas are neutralised. |

### Go-live hardening
| Item | Result |
|---|---|
| Rate limits | Public page views 120/min and public submissions 10/min per address. Sign-in starts 20/min per address. The signed-in API allows 1,200/min per user. Over the limit, the answer is 429 with Retry-After and a plain message. Limits are configurable under `RateLimits`. |
| Security review | The session cookie is HttpOnly, uses the `__Host-` prefix, is Secure in production, is SameSite=Lax and expires after 30 minutes of inactivity. Public endpoints show only the clinic's own public details. The feedback token is random, unique-indexed and single-use. The export needs MFA. |
| New permissions reach existing administrators | At start-up, every clinic's administrator role gets permissions added by newer versions (for example stock, export). This only adds, never removes, is audited, and can be switched off with `Identity:SyncAdminRolesAtStartup`. |
| Speed with a busy clinic's data | `VolumeApiTests` seeds 20,000 patients, 100,000 appointments and 60,000 invoices and payments, then times the everyday screens and the full export against budgets. Timings appear in the CI job summary (see below). |
| Browser tests | The CI end-to-end job (real Keycloak sign-in) still runs. The new visual tour covers 15 pages × 3 sizes × 2 themes against a mocked API. |

## Commands run in this environment
- `dotnet build HealthOS.slnx` succeeds with 0 warnings and 0 errors. **.NET tests cannot run on the owner's PC** (Smart App Control blocks the test binaries, and `dotnet test` reports "Zero tests ran"), so they run in CI.
- Web: `pnpm -r typecheck` is clean, and `npx vitest run` passed **64 / 64** locally (new tests cover the feedback page, kept drafts, session expiry, the not-found page, the welcome tour, keyboard shortcuts and the export page).
- Visual tour: `npx playwright test -c playwright.visual.config.ts` passed **6 / 6** locally (light and dark × phone, tablet and laptop; no sideways overflow, no page errors).

## CI evidence
- **All CI jobs green on `8b9130a`** (.NET 225 / 225 passed, 0 skipped; web; ai-service; security; five bundles; end-to-end browser sign-in). `main` was fast-forwarded to `8b9130a`. Green again on `b99bdad` (a CI-only change that publishes the timings).
- The speed test **found a real problem on its first run**: a screen took over 100 s, most likely the unpaid-invoices list or the dues totals (they add up payments and credit notes per invoice, and payments had no index by invoice). Migration `0018_volume_indexes.sql` fixed it.
- Along the way, CI also showed a flaky older test (online booking took the slot on the one-hour edge). It is fixed.

### Speed with a busy clinic's data (CI run on `b99bdad`)
20,000 patients, 100,000 appointments, 60,000 invoices and payments in one clinic. Each figure is the median of 3 requests after a warm-up, on a shared GitHub runner.

| Screen | Time | Budget |
|---|---:|---:|
| Find a patient by name | 151 ms | 800 ms |
| Find a patient by phone | 148 ms | 800 ms |
| Open a patient's record | 195 ms | 800 ms |
| Today's appointments | 74 ms | 800 ms |
| Calendar week | 109 ms | 1,000 ms |
| Clinic overview (30 days) | 358 ms | 1,500 ms |
| Reports: this month | 528 ms | 2,000 ms |
| Reports: a full year | 887 ms | 5,000 ms |
| Unpaid invoices | 81 ms | 2,000 ms |
| Day close sheet | 125 ms | 1,000 ms |
| Patients not seen for 6 months | 107 ms | 3,000 ms |
| Export all data (13 MB ZIP) | 2.6 s | 120 s |
| Patient register, first page with all counts (run on `b0db620`) | 605 ms | 1,500 ms |
| Patient register, search (`b0db620`) | 807 ms | 1,500 ms |
| Patient register, balance due filter (`b0db620`) | 1,106 ms | 1,500 ms |

The seeded data has no clinical notes, encounters or images, so the export and the lapsed-patients figure will be larger for a real clinic.

## Needs an owner decision (not built)
- **AI provider:** only the deterministic fake exists (ADR-0005).
- **SMS / WhatsApp provider with DLT registration:** messages open WhatsApp on the staff member's own phone (`wa.me` links). Nothing is sent automatically.
- **GST e-invoicing / Tally export format.**

## Known gaps
- Export leaves out the audit log and uploaded documents, which can be downloaded from their own pages.
- Rate limits count by client address. Behind the AWS load balancer, forwarded headers must be trusted when hosting is set up (P1.8); otherwise all visitors share one address.
- Kept drafts cover the clinical note and patient registration. Other forms keep the ordinary behaviour.
- Hindi strings added in this round are drafts, like the rest. A native-speaker review is still needed.
- Hosting, backups, restore drill, TLS and the ZAP scan wait for P1.8.
- No regulatory compliance or certification is claimed.

## How to test (owner)
1. In Branding & documents, add a cover photo. In Practitioners, add a doctor's photo, qualification, bio and signature. Open the public booking link.
2. On a patient with a visit, click **Ask for feedback**, open the link on a phone and rate 5 stars. With the review URL set under Configuration, you are offered the review page. See Reports → Patient feedback.
3. Try Recalls, an instalment plan on an invoice, Stock, Expenses and **Close the day** under Billing.
4. Type a note, reload the page, and see it restored. Press `?` for shortcuts.
5. Organization → Export all my data, then open the ZIP in Excel.
6. Open the app on a phone.
7. Clinic → Patients: try the filters, search, sorting and paging. Press Back after opening a patient; the list keeps its place.
8. In a General clinic: open a patient → **Vitals & certificates**, record BP 150/96 (flagged), correct it, then issue a sick-leave certificate and download the PDF twice (original, then DUPLICATE COPY).
9. Same patient: add **Hypertension** to Conditions (adding it again is refused), mark it resolved and active again; record two more BP readings and see the Trends chart. On **Vitals & certificates**, choose Hypertension to list those patients.
10. **Prescription templates** → New template; then in a visit add it to a prescription that already has a medicine and check both remain.
