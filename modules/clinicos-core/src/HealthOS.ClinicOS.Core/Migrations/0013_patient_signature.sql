-- Signatures captured on a tablet or phone (finger or stylus) for a consent or a treatment estimate decision. Permanent: no
-- update or delete; each image is fingerprinted (SHA-256) so a later copy can be checked against the original.
CREATE TABLE clinicos.patient_signature (
    id              uuid NOT NULL PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    patient_id      uuid NOT NULL REFERENCES clinicos.patient (id),
    subject_kind    varchar(12) NOT NULL,
    subject_id      uuid NOT NULL,
    signer_name     varchar(100) NOT NULL,
    signer_relation varchar(30) NOT NULL,
    statement       varchar(1000) NOT NULL,
    image           bytea NOT NULL,
    image_sha256    char(64) NOT NULL,
    signed_at       timestamptz NOT NULL,
    captured_by     uuid NOT NULL,
    CONSTRAINT ck_signature_kind CHECK (subject_kind IN ('consent', 'estimate')),
    CONSTRAINT ck_signature_relation CHECK (signer_relation IN ('patient', 'parent', 'guardian', 'other')),
    CONSTRAINT ck_signature_size CHECK (octet_length(image) <= 204800)
);
CREATE INDEX ix_signature_subject ON clinicos.patient_signature (tenant_id, subject_kind, subject_id);
REVOKE UPDATE, DELETE, TRUNCATE ON clinicos.patient_signature FROM {{module_role}};

ALTER TABLE clinicos.patient_signature ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.patient_signature FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.patient_signature
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
