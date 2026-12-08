-- Dental images (X-rays, intra-/extra-oral photos, DICOM files). The file itself lives immutably in core.documents
-- (classified PHI); this table links it to the patient, optionally a tooth, and records what it is. Never deleted.
CREATE TABLE specialty_dental.image (
    id                    uuid NOT NULL PRIMARY KEY,
    tenant_id             uuid NOT NULL,
    patient_id            uuid NOT NULL,
    encounter_id          uuid NULL,
    core_document_id      uuid NOT NULL,
    kind                  varchar(24) NOT NULL,
    tooth                 smallint NULL,
    taken_on              date NOT NULL,
    note                  varchar(300) NULL,
    file_name             varchar(200) NOT NULL,
    content_type          varchar(100) NOT NULL,
    size_bytes            bigint NOT NULL,
    uploaded_at           timestamptz NOT NULL,
    uploaded_by           uuid NOT NULL,
    entered_in_error_at   timestamptz NULL,
    entered_in_error_by   uuid NULL,
    error_reason          varchar(300) NULL,
    CONSTRAINT ck_image_kind CHECK (kind IN ('xray-iopa', 'xray-bitewing', 'xray-opg', 'xray-cbct', 'photo-intraoral', 'photo-extraoral', 'other')),
    CONSTRAINT ck_image_tooth CHECK (tooth IS NULL
        OR (tooth / 10 BETWEEN 1 AND 4 AND tooth % 10 BETWEEN 1 AND 8)
        OR (tooth / 10 BETWEEN 5 AND 8 AND tooth % 10 BETWEEN 1 AND 5)),
    CONSTRAINT ck_image_error CHECK (
        (entered_in_error_at IS NULL AND entered_in_error_by IS NULL AND error_reason IS NULL)
        OR (entered_in_error_at IS NOT NULL AND entered_in_error_by IS NOT NULL AND error_reason IS NOT NULL))
);
CREATE INDEX ix_image_patient ON specialty_dental.image (tenant_id, patient_id, taken_on DESC);
REVOKE DELETE, TRUNCATE ON specialty_dental.image FROM {{module_role}};

ALTER TABLE specialty_dental.image ENABLE ROW LEVEL SECURITY;
ALTER TABLE specialty_dental.image FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON specialty_dental.image
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
