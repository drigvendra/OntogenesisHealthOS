# Pilot support runbook

For: whoever supports the pilot clinic (the owner or a named support person). Keep this next to the deployment recipe
from P1.8; sections marked **(P1.8)** depend on it and are filled in when the pilot environment exists.

## Principles
- **No patient data leaves the system for support.** Ask for the MRN, invoice or appointment number and the time, never
  names, screenshots of records or exports. If a clinic sends patient details by email or chat, delete them and tell
  them so.
- **Support does not edit the database.** Corrections go through the application (amendments, credit notes, entered in
  error, merge/undo), so the audit trail stays complete. A data fix that truly needs SQL is a change: write it up, get
  the owner's approval, run it as a reviewed script, and record it in the incident log.
- **Looking at a clinic's records** needs break-glass access: a platform operator requests it with a reason and a time
  limit, a *second* operator approves it, access is read-only, and the clinic sees the grant in its own audit log.

## Severity

| Level | Examples | Response |
|---|---|---|
| 1 — clinic cannot work | Nobody can sign in; the site is down; data from another clinic visible | Immediately; owner informed at once. Possible data exposure → incident procedure below |
| 2 — a key task is blocked | Cannot issue invoices, sign notes or book | Same working day |
| 3 — inconvenience | Wrong wording, slow page, a workaround exists | Next feedback review |
| 4 — idea | Feature request | Product backlog |

## First checks
1. **Is it up?** `GET /health/live` (process running) and `GET /health/ready` (database reachable) on the API.
2. **Is it one user or everyone?** One user: their role, membership status, and multi-factor sign-in (signing needs a
   recent second-factor sign-in, so "cannot sign" is usually *sign in again*).
3. **What does the app say?** Every refusal has a plain message (for example *outside working hours*, *consent to treatment
   is not recorded*, *patient record was merged*). Most "bugs" are a rule doing its job; explain the rule.
4. **What happened?** The clinic administrator can search **Audit log** by person, record and time; **Verify chain**
   confirms the log has not been altered. Logs and traces carry identifiers, not patient details.

## Common requests

| Request | Answer |
|---|---|
| "Delete this patient" | Records are not deleted. If it is a duplicate, merge it into the right record (undo is possible). |
| "Change a signed note" | The author starts an amendment with a reason. |
| "Change an issued invoice" | Issue a credit note (with refund if money was returned), then a new invoice. |
| "A member left" | The administrator suspends their membership in **Members & roles**. Their past records keep their name. |
| "Reminders are not arriving" | Expected until a messaging provider is connected (an owner decision); they are queued in **Reminders → Outbox**. |
| "Booking says outside working hours" | Set the practitioner's hours under **Practitioners → Working hours**, or give a reason to book anyway. |
| "Import rejected rows" | The preview lists each row's problem; fix them in the spreadsheet and check the file again. |

## Incident procedure (possible personal-data breach)
1. Contain: suspend the affected access (membership, operator grant, or take the site offline).
2. Record: what, when, which clinic(s), how many records, from the audit log. Do not copy patient data into the record.
3. Inform the owner immediately. The owner, with counsel, decides on notifying the clinic, the Data Protection Board of
   India and the people affected within the time limits that apply. **Get those limits confirmed by counsel before the pilot
   starts.**
4. Fix the cause, add a test that would have caught it, and write a short post-incident note.

## Operations (P1.8)
- Deployment and rollback: *to be written with the P1.8 deployment recipe.*
- Backups and restore drill: *to be written in P1.8; until then there is no backup of record, which is one reason real
  data is not allowed.*
- Monitoring and alerts: *to be written in P1.8.*
- Malware scanning of uploads: *connected in P1.8; until then, uploads are not scanned.*

## Contacts
Fill in before go-live: owner, support person, the clinic's administrator, counsel, hosting provider support.
