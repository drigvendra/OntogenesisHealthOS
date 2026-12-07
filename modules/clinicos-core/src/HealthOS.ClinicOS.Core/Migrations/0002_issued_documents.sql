-- Originals of printed documents (invoice, receipt, visit summary). The PDF itself is stored immutably in core.documents;
-- this table records which file is the original so later prints are marked as duplicate copies.
CREATE TABLE clinicos.issued_document (
    id                      uuid NOT NULL PRIMARY KEY,
    tenant_id               uuid NOT NULL,
    kind                    varchar(32) NOT NULL,
    subject_id              uuid NOT NULL,
    patient_id              uuid NOT NULL,
    core_document_id        uuid NOT NULL,
    sha256                  char(64) NOT NULL,
    issued_at               timestamptz NOT NULL,
    issued_by               uuid NOT NULL,
    CONSTRAINT ux_issued_document UNIQUE (tenant_id, kind, subject_id),
    CONSTRAINT ck_issued_kind CHECK (kind IN ('invoice', 'receipt', 'visit-summary', 'prescription', 'estimate'))
);
REVOKE UPDATE, DELETE, TRUNCATE ON clinicos.issued_document FROM {{module_role}};
ALTER TABLE clinicos.issued_document ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.issued_document FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.issued_document
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
