# Clinic onboarding guide (pilot)

For: the HealthOS operator setting up a pilot clinic, and the clinic's administrator taking it over.
Time needed: about an hour with the clinic administrator, plus however long importing their patient list takes.

> **Before real patients:** the pilot environment must be in place (P1.8), the legal checklist in
> `docs/milestones/pilot-readiness-plan.md` must be complete, and the owner must authorise real data in writing.
> Until then, use only demo data or invented patients.

## 1. Operator: create the clinic

1. Sign in as a platform operator (the first operator is appointed with `scripts/grant-operator.ps1`).
2. **Platform → Tenants → Create and onboard a tenant**: give a short tenant code and the clinic's name.
3. In **Onboarding**, choose the template (**Dental clinic** for a dental practice; **ClinicOS** for a general clinic) and
   the country **India**, preview, then apply. This enables the modules, creates the roles and publishes the forms and
   workflows the template contains (for dental: the tooth-finding form and the treatment-plan workflow).
4. Ask the clinic administrator to sign in once (so their account exists), then **Appoint administrator (email)**.

## 2. Clinic administrator: set up the clinic

The **Home** page shows a setup checklist built from the clinic's active modules (for a dental clinic: letterhead,
colleagues and roles, practitioners and working hours, prices, patients, and the dental definitions). Each step ticks
itself off when the work is actually done; nobody ticks it by hand. Until the required steps are done, the **Clinic
overview** shows the next one. Work through these in order; each is a page in the left-hand menu.

| Step | Where | What to do |
|---|---|---|
| Letterhead | **Branding & documents** | Name on documents, address, state, phone, GSTIN if registered, clinic registration number, logo and colour. Check the **Time zone** (Asia/Kolkata by default): appointments and working hours use it. |
| Staff | **Members & roles** | Each person signs in once, then is added by email and given a role: *Dentist*, *Dental assistant* or *Front desk* (dental template). Administrators already hold every clinic permission. |
| Practitioners | **Clinic → Practitioners** | Add each dentist or doctor (they must be members with a role that writes clinical notes), then set their **Working hours** and any time off. |
| Prices | **Clinic → Price list** | Enter treatments and fees. With GST switched on (**Configuration → clinicos.billing.taxMode = gst**), add the tax rate and SAC code per item; confirm them with the clinic's accountant. |
| Settings | **Configuration** | Currency, paper size (A4/A5), default appointment length, estimate validity, reminder timing and language. |
| Payments by UPI | **Configuration** | `clinicos.billing.upiId` (e.g. clinicname@okaxis) and optionally `clinicos.billing.upiPayeeName`: unpaid invoices then show a UPI QR with the exact amount. |
| Online booking | **Configuration**, then **Clinic → Online bookings** | Switch on `clinicos.booking.enabled` (and `clinicos.booking.daysAhead`); copy the booking link or print its QR for the reception desk, website and Google profile. Check each practitioner's working hours first: free times come from them. |
| Look | **Branding & documents** | Logo and colour theme: they appear on documents and throughout the app for everyone in the clinic. |
| Reminders | **Clinic → Reminders** | Check the message wording. Reminders are only queued until a messaging provider is connected (an owner decision); nothing is sent to patients yet. |
| Patients | **Clinic → Patients → Import from a spreadsheet** | Export the old system's patient list as CSV, **Check file**, fix the rows it reports, then import. Possible duplicates are left out unless you give a reason. |

## 3. Practise first: demo data

On a clinic with no patients, where the deployment allows it (`ClinicOS:DemoData:Enabled`, on in development and the
demo environment, **off by default**), the **Clinic overview** offers **Fill with demo data**. It adds, as the person
who clicks it:

- invented patients (example.com email addresses, no phone numbers) with consents and two allergies;
- a likely duplicate patient, to practise merging;
- practitioners from the members who can write notes, with Monday–Saturday working hours;
- an example price list (only if the clinic has none);
- today's and the coming days' appointments, with the morning's visits checked in, notes left as **unsigned drafts**,
  and consultation invoices issued and paid or part-paid;
- an issued treatment estimate and three follow-ups;
- with the Dental pack: tooth findings, planned treatments and six-monthly recalls.

Use a separate demo tenant for training. Demo data cannot be added once a clinic has patients, so it never mixes with
real records; it is recorded in the audit log like any other change.

## 4. Hand-over checklist

- [ ] Letterhead and time zone checked on an invoice and a receipt PDF (**Download PDF** on an invoice).
- [ ] Every staff member can sign in, with multi-factor authentication for anyone who signs notes or prescriptions.
- [ ] Each practitioner has working hours; the **Calendar** shows them.
- [ ] The price list is complete; tax settings confirmed by the clinic's accountant.
- [ ] Patient list imported and spot-checked (10 records against the old system).
- [ ] Staff have done one practice day on the demo tenant (see the quick guides).
- [ ] The clinic knows how to send feedback and report a problem (`docs/pilot/feedback.md`).
