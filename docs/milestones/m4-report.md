# M4 Report — Shared document, workflow, notification and AI services

**Date:** 2026-12-06 · **Branch:** `dev` → `main` when green · **Evidence:** GitHub Actions (PostgreSQL 17, Keycloak, Mailpit, ai-service, Chromium)

## Gate (spec §9): "AI draft cannot auto-publish; citations resolve; permissions enforced; service outage fallback works"

| Gate item | Evidence | Result |
|---|---|---|
| AI draft cannot auto-publish | Every answer is stored with status `draft`; there is no code path from ai-service to approval. Approval needs a *different* person with `ai.assistant.drafts.review` and MFA; the requester gets 409, a member without the permission 403, a reviewer without MFA 403. A database CHECK rejects a self-reviewed draft even through direct SQL (`AiAssistantApiTests.Ai_draft_cannot_publish_itself_and_needs_another_authorised_reviewer`) | ✅ CI |
| Citations resolve | Citations carry document id + version; the document opens; citations are re-checked on display (hidden if no longer readable, flagged when a newer version exists) (`Citations_resolve_to_readable_documents_and_show_when_superseded`). ai-service rejects answers citing unknown sources; the gateway re-validates | ✅ CI |
| Permissions enforced | Tenant isolation by RLS on sources, drafts and usage; retrieval limited to permissions the user holds; cross-tenant question gets no sources; other tenants' drafts 404; unlicensed tenant gets 404 for all AI endpoints (`Retrieval_is_tenant_and_permission_aware_and_unlicensed_tenants_have_no_ai`) | ✅ CI |
| Service outage fallback | AI unavailable → `sources-only` with matching passages, no draft, usage recorded; invalid output (unknown citation) likewise; monthly budget reached → sources only and the model is not called (`Outage_and_invalid_output_fall_back…`, `Monthly_budget_switches_to_sources_only`) | ✅ CI |
| Prompt injection in sources | Instruction-like passages are flagged at indexing and never sent to the model; PHI documents are refused (`Prompt_injection_passages_are_never_sent_to_the_model_and_phi_is_never_indexed`) | ✅ CI |
| Signed service calls | Real HTTP client sends a 60-second HS256 context (tenant, user, one capability) and snake_case contract; failures map to the fallback (`Service_client_sends_a_signed_short_lived_context…`); ai-service rejects bad/expired/unsigned contexts (pytest) | ✅ CI |

## Delivered
| Slice | What |
|---|---|
| A — `core.documents` | Versioned documents, SHA-256 fingerprints, extension + content-type checks, malware-scan hook (reports "not-scanned"), integrity verification, immutable storage, audit; admin-web Documents page |
| B — `core.workflows` | Executes published workflow definitions pinned to their version; per-step permission, guard conditions, four-eyes, electronic signatures (MFA sign-in within 5 minutes + stated meaning + SHA-256 over signed facts; `/bff/login?reauth=true`), SLA due dates, append-only history, audit; admin-web Workflows pages |
| C — `core.notifications` | Recipient-private in-app notifications (RLS on tenant and user), email outbox with retries (Mailpit in development; subject + link only), workflow next-step / completion notifications, SLA monitor escalating overdue items once; bell + Notifications page |
| D — `ai.assistant` + ai-service | Licensed AI add-on: knowledge index from text documents, permission-aware full-text retrieval, versioned prompt `knowledge.answer@1`, deterministic fake provider, drafts + review queue, citation re-verification, token budget, fallback, usage records, metadata-only audit; evaluation harness with thresholds; admin-web AI assistant page; intended-use document `docs/ai/knowledge-assistant.md` |

## Tests
CI run 47633392011, commit 0ff2a91 — all jobs green.
- .NET: **171 / 171 passed, 0 skipped** (unit, architecture, host, integration). New in M4: `DocumentsApiTests`, `WorkflowsApiTests` (5), `NotificationsApiTests` (4), `AiAssistantApiTests` (7), EF-model/schema checks for the four new schemas.
- ai-service: ruff, mypy (strict), pytest **24 passed** incl. the evaluation suite `knowledge_answer.v1` (citation validity 1.0, groundedness 1.0, refusal correctness 1.0, answer rate ≥ 0.8 — against the fake provider, i.e. a pipeline check, not model quality), pip-audit.
- Web: **14 tests** incl. axe accessibility checks on Documents, Workflows (sign-in-again flow), Notifications and AI assistant (draft label, citations, outage fallback).
- Bundles: 5 / 5 (careops ships `ai.assistant` + `careops.quality`; clinic and medtech bundles do not contain the AI add-on).
- e2e via `scripts/dev-start.sh`: Playwright **3 / 3** (CSRF, password login, password + one-time code = MFA); ai-service starts and rejects unsigned requests; database setup re-run idempotent; operator script works.
- Security: gitleaks, CycloneDX SBOM — passed.

## Bugs found by tests and fixed
1. Onboarding gate failed once a platform module had a UI route — navigation items now carry the module kind; product lists exclude platform modules.
2. Starting a workflow returned no available steps (user not passed in).
3. Starting a workflow notified every holder of the submit permission about a fresh draft — no notification on start.
4. `dev-start.sh` wrote the AI service pid file to the wrong directory (background `cd`), aborting the script.
5. A hard-coded test signing key was flagged by the secret scan — now generated per run.

## Known gaps
- **No real AI model is connected.** The fake provider is extractive and labelled; choosing a provider (region, DPA, retention, PHI flags) is an owner/legal decision (ADR-0005).
- Retrieval is lexical full-text search, not vector search; only `.txt/.md/.csv` can be indexed (no PDF/Office text extraction).
- Malware scanning is a hook only ("not-scanned"); object storage is the local file system (S3-compatible store not built).
- Injection detection is pattern-based (one layer of several).
- Electronic signatures are technical controls only; no claim of compliance with any e-signature regulation.
- Notification emails are plain text; no per-user notification preferences yet.
- Site-scoped roles still not used in decisions; UI translations not done.
