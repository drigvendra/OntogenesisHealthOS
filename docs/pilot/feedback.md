# Pilot feedback channel

How the pilot clinic tells us what works and what does not, without patient data ever leaving the system.

## Clinic side
- Staff tell the **clinic administrator** (a notebook at the front desk works well), or message the support person
  directly on the channel agreed at go-live (phone, email or chat; the owner decides which).
- What to say: the screen, what you did, what happened, what you expected, and the exact message shown.
- What never to send: patient names, dates of birth, phone numbers, photos or screenshots of records, exported files.
  Say "the patient with MRN P-000123" only if the support person needs to find the record.
- Urgent (the clinic cannot work): phone the support person straight away.

## Support side
1. Log each item as a GitHub issue with the **Pilot feedback** form (`.github/ISSUE_TEMPLATE/pilot-feedback.yml`). The
   form asks for kind, severity, role (not name), screen and steps, and a confirmation that no patient-identifying
   information is included.
2. Severity 1–2: handle following `support-runbook.md`. Severity 3–4: review weekly.
3. Weekly 30-minute review with the clinic administrator for the first month: open items, what was fixed, what is
   next. Record decisions in the issue.
4. At the end of the pilot, summarise the feedback for the P1 gate report (counts by kind and severity, top themes).

## Measures to watch during the pilot
- Time to register a patient and book (front desk), time from check-in to signed note (dentist).
- Unsigned notes older than 24 hours (shown on the **Clinic overview**).
- Invoices issued per visit and outstanding balance (**Clinic overview** and **Billing**).
- Number of support requests per week, by severity.
