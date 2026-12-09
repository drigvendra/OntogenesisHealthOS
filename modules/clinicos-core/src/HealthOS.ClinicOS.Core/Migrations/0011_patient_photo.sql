-- Patient photos (identification at the front desk and in lists): one small JPEG/PNG per patient, kept apart from the patient
-- row so lists never load it. Replacing or removing a photo is audited; the bytes are PHI and stay inside the clinic (RLS).
CREATE TABLE clinicos.patient_photo (
    patient_id      uuid NOT NULL PRIMARY KEY REFERENCES clinicos.patient (id),
    tenant_id       uuid NOT NULL,
    content         bytea NOT NULL,
    content_type    varchar(20) NOT NULL,
    updated_at      timestamptz NOT NULL,
    updated_by      uuid NOT NULL,
    CONSTRAINT ck_patient_photo_type CHECK (content_type IN ('image/jpeg', 'image/png')),
    CONSTRAINT ck_patient_photo_size CHECK (octet_length(content) <= 524288)
);

ALTER TABLE clinicos.patient_photo ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.patient_photo FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.patient_photo
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
