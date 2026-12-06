-- Passages the assistant may retrieve. Derived from documents (re-indexing replaces a document's rows).
-- Retrieval is lexical full-text search for now; vector search can be added without changing the API.
CREATE TABLE ai_assistant.knowledge_chunk (
    id                    uuid NOT NULL PRIMARY KEY,
    tenant_id             uuid NOT NULL,
    document_id           uuid NOT NULL,
    document_version      integer NOT NULL,
    title                 varchar(200) NOT NULL,
    chunk_index           integer NOT NULL,
    content               varchar(4000) NOT NULL,
    classification        varchar(16) NOT NULL,
    required_permission   varchar(128) NOT NULL,
    injection_suspected   boolean NOT NULL DEFAULT false,
    indexed_at            timestamptz NOT NULL,
    indexed_by            uuid NOT NULL,
    search                tsvector GENERATED ALWAYS AS (to_tsvector('simple', title || ' ' || content)) STORED,
    CONSTRAINT ux_chunk UNIQUE (tenant_id, document_id, document_version, chunk_index),
    CONSTRAINT ck_no_phi CHECK (classification <> 'phi')
);
CREATE INDEX ix_chunk_search ON ai_assistant.knowledge_chunk USING gin (search);
CREATE INDEX ix_chunk_document ON ai_assistant.knowledge_chunk (tenant_id, document_id);

-- AI output. Always created as 'draft'; only a different, authorised person can approve or reject it.
CREATE TABLE ai_assistant.ai_draft (
    id                uuid NOT NULL PRIMARY KEY,
    tenant_id         uuid NOT NULL,
    capability        varchar(64) NOT NULL,
    prompt_id         varchar(100) NOT NULL,
    prompt_version    varchar(10) NOT NULL,
    provider          varchar(64) NOT NULL,
    model_id          varchar(100) NOT NULL,
    question          varchar(2000) NOT NULL,
    output            text NOT NULL,
    refused           boolean NOT NULL,
    citations         jsonb NOT NULL,
    excluded_sources  integer NOT NULL DEFAULT 0,
    status            varchar(16) NOT NULL,
    created_at        timestamptz NOT NULL,
    created_by        uuid NOT NULL,
    reviewed_at       timestamptz NULL,
    reviewed_by       uuid NULL,
    review_note       varchar(1000) NULL,
    CONSTRAINT ck_draft_status CHECK (status IN ('draft', 'approved', 'rejected')),
    CONSTRAINT ck_review_by_human_other_than_requester CHECK (
        (status = 'draft' AND reviewed_by IS NULL AND reviewed_at IS NULL)
        OR (status <> 'draft' AND reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL AND reviewed_by <> created_by))
);
CREATE INDEX ix_draft_status ON ai_assistant.ai_draft (tenant_id, status, created_at DESC);
REVOKE DELETE, TRUNCATE ON ai_assistant.ai_draft FROM {{module_role}};

-- Every AI request, including refusals, fallbacks and budget denials. Append-only.
CREATE TABLE ai_assistant.ai_usage (
    id               uuid NOT NULL PRIMARY KEY,
    tenant_id        uuid NOT NULL,
    user_id          uuid NOT NULL,
    capability       varchar(64) NOT NULL,
    provider         varchar(64) NULL,
    model_id         varchar(100) NULL,
    input_tokens     integer NOT NULL DEFAULT 0,
    output_tokens    integer NOT NULL DEFAULT 0,
    outcome          varchar(16) NOT NULL,
    occurred_at      timestamptz NOT NULL,
    CONSTRAINT ck_usage_outcome CHECK (outcome IN ('answered', 'refused', 'unavailable', 'over-budget', 'invalid-output'))
);
CREATE INDEX ix_usage_month ON ai_assistant.ai_usage (tenant_id, occurred_at);
REVOKE UPDATE, DELETE, TRUNCATE ON ai_assistant.ai_usage FROM {{module_role}};

ALTER TABLE ai_assistant.knowledge_chunk ENABLE ROW LEVEL SECURITY;
ALTER TABLE ai_assistant.knowledge_chunk FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON ai_assistant.knowledge_chunk
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE ai_assistant.ai_draft ENABLE ROW LEVEL SECURITY;
ALTER TABLE ai_assistant.ai_draft FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON ai_assistant.ai_draft
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE ai_assistant.ai_usage ENABLE ROW LEVEL SECURITY;
ALTER TABLE ai_assistant.ai_usage FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON ai_assistant.ai_usage
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
