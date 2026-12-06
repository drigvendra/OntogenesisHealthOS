# CareOps Quality — how it works

Module `careops.quality` (licence feature `CAREOPS:quality`, bundle `careops`). Runs on Core alone: it has no dependency on ClinicOS, HospitalOS or any patient record. Status: **development** — synthetic data only.

## What it does
| Area | Flow |
|---|---|
| Controlled documents | Draft (numbered `SOP-0001`, `POL-…`, `WI-…`, `FRM-…`) → submit for review → approve with an electronic signature (another person) or send back → publish with an effective date → revise → make obsolete |
| Training | Publishing assigns read-and-understood training to holders of a chosen permission; each person reads and acknowledges; managers assign more and follow progress |
| Deviations & CAPA | Report → investigate (root cause) → define CAPA → complete actions with evidence → effectiveness check → close with a signature (another person) |
| Reports | Quality overview (documents, periodic reviews, training completion, open deviations, overdue CAPA) and a training-matrix CSV export |
| Knowledge assistant | Published revisions are stored in `core.documents`; with the AI add-on licensed, "Use as AI source" lets the assistant cite them (drafts only, see `docs/ai/knowledge-assistant.md`) |

## Workflows it relies on
CareOps routes approvals through the core workflow engine using two published definitions, both created by the **pharma-qa** onboarding template and editable in Configuration Studio:

- `sop-approval` — the state `draft` is editable; the terminal state `approved` means approved; any other terminal state means withdrawn; every other state counts as "in review". The step into `approved` **must** require an electronic signature, otherwise CareOps refuses to approve.
- `deviation-capa` — CareOps checks its own rules before a step: entering `capa` needs a recorded root cause; entering `effectiveness-check` or `closed` needs at least one CAPA action and all of them completed with evidence.

If a definition is not published, CareOps says so (`WORKFLOW_NOT_CONFIGURED`) instead of failing silently. Workflow items started by CareOps are *managed*: the generic Workflows page shows them but steps are taken only in CareOps, so these rules cannot be bypassed.

## Controls and where they are enforced
| Control | Enforcement |
|---|---|
| Licence, tenant isolation | Module gate (404 without licence); row-level security on all five `careops_quality` tables |
| Permissions | `careops.documents.read/author/approve/publish`, `careops.training.read/manage`, `careops.deviations.report/manage`, `careops.reports.read`; approve and publish need MFA |
| Four-eyes approval | Workflow engine (different person from the submitter) **and** CareOps (never the revision's author) **and** a database CHECK (`approved_by <> created_by`) |
| Electronic signatures | Workflow engine: MFA sign-in within 5 minutes, stated meaning, SHA-256 over the signed facts; recorded on the revision |
| Content integrity | Content is fingerprinted (SHA-256) on submission; publishing refuses content that differs from what was approved; a database trigger blocks content changes outside the draft state and any change to published or withdrawn revisions |
| Readers see only published content | Drafts and review history are visible only to authors, approvers and publishers |
| Training acknowledgements | Own assignments only; fixed statement; fingerprinted; a database trigger makes them final; superseded revisions cannot be acknowledged |
| No deletion | DELETE/TRUNCATE revoked on every CareOps table |
| Audit | `careops.document.*`, `careops.revision.*`, `careops.training.*`, `careops.deviation.*`, `careops.capa.*` (numbers and fingerprints, never document text) |
| Notifications | Next-step, approval, training and CAPA notifications contain the document/deviation number only (they are also emailed) |
| CSV export | Cells starting with `= + - @` are neutralised against spreadsheet formula injection |

## Demo (Codespaces, synthetic data)
1. `bash scripts/dev-start.sh`, sign in as `synthetic.admin` (MFA) and become operator (`bash scripts/grant-operator.sh …`).
2. Platform → Tenants → create a tenant → *Onboarding* with template **Pharma quality team**; add `synthetic.admin` and `synthetic.user` as administrators.
3. As `synthetic.user`: Quality → Controlled documents → create an SOP, write it, *Submit for review*.
4. As `synthetic.admin` (sign in again when asked): open the SOP → *Approve…* → sign → *Publish revision*.
5. As `synthetic.user`: Quality → Training → *Read & acknowledge*.
6. Report a deviation, record the root cause, add and complete a CAPA action, check effectiveness and close it with a signature as the other user.
7. Quality overview shows the counts; download the training matrix.

## Known limitations
- No DOCX/PDF export and no AI-assisted drafting yet (spec §1.2); content is plain text with simple headings and lists.
- No change control or audit-programme workflows yet; deviation fields are fixed (the `deviation-report` form is not yet rendered dynamically).
- Training audiences are chosen by permission; there is no per-role/per-site training matrix or quiz.
- Publishing writes to two module stores in sequence; if the second write fails the stored file version remains and publishing can be retried (it adds another version).
- These are technical controls only; no claim of compliance with GxP, ISO 13485, 21 CFR Part 11 or any other regulation is made.
