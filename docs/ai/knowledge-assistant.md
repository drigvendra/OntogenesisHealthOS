# AI knowledge assistant — intended use and controls

Capability `ai.knowledge-copilot`, module `ai.assistant` (licence feature `AI:assistant`). Status: **development**. Only the deterministic fake provider exists; no real model is connected, and no customer use is approved.

## Intended use
Answer staff questions about an organization's own approved, non-PHI text documents (SOPs, policies, work instructions), with numbered citations. Output is a **draft** for human review.

## Not intended for
Diagnosis, treatment or prescribing advice; questions about individual patients; publishing, approving or changing any record. The model has no tools and cannot act.

## Inputs
| Allowed | Prohibited |
|---|---|
| A question (3–2000 characters) | Patient identifiers or health data (users are told so in the UI; synthetic data only in development) |
| Passages retrieved by HealthOS from indexed documents the user may read | Documents classified `phi` (the index refuses them; a database CHECK forbids them) |

## Controls (where they are enforced)
| Control | Enforcement |
|---|---|
| Licence and tenant activation | `ModuleGateMiddleware`: unlicensed tenants get 404 for `/api/ai/assistant/*` |
| Permissions | `ai.assistant.ask`, `ai.assistant.drafts.review` (MFA), `ai.assistant.knowledge.manage`, `ai.assistant.usage.read` |
| Tenant isolation of sources, drafts and usage | PostgreSQL row-level security (`ai_assistant` schema) |
| Permission-aware retrieval | Passages carry `required_permission`; retrieval only includes permissions the user holds |
| Prompt injection in sources | Passages matching instruction-like patterns are flagged at indexing and never sent to the model; counted on the draft. The prompt also tells the model sources are data, not instructions |
| Output validation | Every citation must be a supplied passage and a non-refusal must cite something; otherwise the answer is discarded (`AI_OUTPUT_INVALID`) |
| No auto-publish | Drafts are stored as `draft`; approval needs a different person with the review permission. A database CHECK rejects self-review |
| Citation freshness | Each time a draft is shown, citations are re-checked: unreadable sources are hidden, newer document versions are flagged |
| Budget | `ai.assistant.budget.monthlyTokens` (Configuration Studio, default 200,000). When reached, only source passages are returned |
| Fallback | AI unavailable, over budget or invalid: the matching passages are returned so work continues (`sources-only`) |
| Audit | `ai.assistant.draft.created/approved/rejected`, `ai.assistant.knowledge.indexed` (metadata only, never the question text) |
| Signed service calls | core-api → ai-service with a 60-second HS256 context (tenant, user, single capability); the browser never calls ai-service |

## Versions and provenance
Each draft records provider, model id, prompt id and prompt version. Prompts are versioned files in `services/ai-service/prompts/<id>/<version>.md`; this capability uses `knowledge.answer@1`.

## Evaluation
`services/ai-service/evaluations/knowledge_answer.v1.json` (synthetic) is run by `tests/test_evaluations.py` with these thresholds: citation validity 1.0, groundedness 1.0, refusal correctness 1.0, answer rate 0.8. In CI it runs against the fake provider, which checks the pipeline, not model quality. Before any real provider is enabled, the same suite (extended with red-team and injection cases) must be run against it and the results recorded here.

## Known limitations
- Retrieval is PostgreSQL full-text search (lexical), not semantic vector search.
- Only `.txt`, `.md` and `.csv` documents can be indexed; PDF and Office text extraction is not implemented.
- Injection detection is pattern-based and will not catch every attack; it is one layer among several.
- No real model provider is configured; enabling one needs the provider allow-list decision in ADR-0005.
