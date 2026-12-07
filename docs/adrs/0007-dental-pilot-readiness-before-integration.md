# ADR-0007: Dental clinic pilot readiness before HealthConnect (M8)

- **Status:** Accepted (owner approved 2026-12-07; first pilot country: India)
- **Date:** 2026-12-07
- **Changes:** milestone order in the master specification §9 (M8 is deferred, not removed)

## Context
- M0–M7 deliver Core, CareOps Quality, ClinicOS and the Dental and Vision packs, verified in CI with synthetic data.
- The first realistic customers are small dental clinics. Their day-to-day needs (reminders, printed documents, tax-aware billing, X-ray attachments, importing existing patients) are not yet covered, and no environment exists where a pilot clinic could use the product.
- M8 (HealthConnect: hospital-system integration, FHIR endpoints, durable sync) matters for hospitals and multi-system customers, not for a single small clinic.

## Decision
1. Insert a **Pilot readiness (dental) milestone, "P1"**, between M7 and M8, as planned in `docs/milestones/pilot-readiness-plan.md`.
2. M8–M12 keep their scope and order after P1. Production-readiness items pulled into P1 (deployment, backups, monitoring) are the minimum for a supervised pilot and do **not** replace M12.
3. All hard rules still apply. In particular, **no real patient data** is used until the owner gives written authorization and the legal items in the plan are settled; until then a pilot runs on synthetic data (a "dry-run pilot").
4. External services (SMS/WhatsApp, email, hosting) are integrated behind interfaces. Until the owner chooses a provider and supplies credentials, only a development outbox exists and is labelled as such — never described as sending real messages.

## Consequences
- The spec's milestone gate rule applies to P1 as to any milestone: a report in `docs/milestones/` and owner approval.
- M8 starts later; nothing built so far depends on it.
