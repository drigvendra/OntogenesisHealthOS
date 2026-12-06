-- Documents and their immutable versions. File content lives in the object store under
-- tenant/{tenant_id}/documents/{document_id}/v{version}; the database holds metadata and the
-- SHA-256 fingerprint so any later change to stored content is detectable.
CREATE TABLE core_documents.document (
    id               uuid NOT NULL,
    tenant_id        uuid NOT NULL,
    title            varchar(300) NOT NULL,
    classification   varchar(8) NOT NULL DEFAULT 'none' CHECK (classification IN ('none', 'pii', 'phi')),
    current_version  integer NOT NULL CHECK (current_version >= 1),
    retention_hold   boolean NOT NULL DEFAULT false,
    created_at       timestamptz NOT NULL,
    created_by       uuid NOT NULL,
    PRIMARY KEY (id),
    CONSTRAINT ux_document_tenant_id UNIQUE (tenant_id, id)
);
CREATE INDEX ix_document_tenant_created ON core_documents.document (tenant_id, created_at DESC);

CREATE TABLE core_documents.document_version (
    tenant_id     uuid NOT NULL,
    document_id   uuid NOT NULL,
    version       integer NOT NULL CHECK (version >= 1),
    file_name     varchar(255) NOT NULL,
    content_type  varchar(100) NOT NULL,
    size_bytes    bigint NOT NULL CHECK (size_bytes > 0),
    sha256        char(64) NOT NULL,
    object_key    varchar(400) NOT NULL,
    scan_status   varchar(16) NOT NULL CHECK (scan_status IN ('pending', 'clean', 'infected', 'not-scanned')),
    created_at    timestamptz NOT NULL,
    created_by    uuid NOT NULL,
    PRIMARY KEY (tenant_id, document_id, version),
    FOREIGN KEY (tenant_id, document_id) REFERENCES core_documents.document (tenant_id, id)
);

-- Versions are never deleted or rewritten (scan status is the only mutable field).
REVOKE DELETE, TRUNCATE ON core_documents.document_version FROM {{module_role}};
REVOKE DELETE, TRUNCATE ON core_documents.document FROM {{module_role}};

ALTER TABLE core_documents.document ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_documents.document FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON core_documents.document
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE core_documents.document_version ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_documents.document_version FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON core_documents.document_version
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
