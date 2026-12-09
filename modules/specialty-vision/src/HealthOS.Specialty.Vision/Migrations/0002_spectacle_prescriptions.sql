-- Spectacle prescriptions: signed from an eye examination, with the lens powers copied at signing so the prescription never
-- changes if the examination is later corrected. Final once signed: only voiding (with a reason) and recording the archived
-- original PDF are allowed afterwards, and the database refuses any other change.

CREATE TABLE specialty_vision.spectacle_prescription (
    id                     uuid NOT NULL PRIMARY KEY,
    tenant_id              uuid NOT NULL,
    patient_id             uuid NOT NULL,
    exam_id                uuid NOT NULL REFERENCES specialty_vision.eye_exam (id),
    number                 varchar(30) NOT NULL,
    lens_type              varchar(20) NOT NULL,
    usage                  varchar(20) NOT NULL,
    pd_mm                  numeric(4,1) NULL,
    notes                  varchar(500) NULL,
    right_sphere           numeric(5,2) NULL,
    right_cylinder         numeric(5,2) NULL,
    right_axis             smallint NULL,
    right_add              numeric(4,2) NULL,
    right_acuity           varchar(20) NULL,
    left_sphere            numeric(5,2) NULL,
    left_cylinder          numeric(5,2) NULL,
    left_axis              smallint NULL,
    left_add               numeric(4,2) NULL,
    left_acuity            varchar(20) NULL,
    valid_until            date NOT NULL,
    signed_at              timestamptz NOT NULL,
    signed_by              uuid NOT NULL,
    signature_meaning      varchar(200) NOT NULL,
    content_sha256         char(64) NOT NULL,
    signature_sha256       char(64) NOT NULL,
    status                 varchar(10) NOT NULL DEFAULT 'signed',
    void_reason            varchar(500) NULL,
    voided_at              timestamptz NULL,
    voided_by              uuid NULL,
    core_document_id       uuid NULL,
    document_sha256        char(64) NULL,
    CONSTRAINT ux_spectacle_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_spectacle_lens_type CHECK (lens_type IN ('single-vision', 'bifocal', 'progressive')),
    CONSTRAINT ck_spectacle_usage CHECK (usage IN ('distance', 'near', 'constant')),
    CONSTRAINT ck_spectacle_pd CHECK (pd_mm IS NULL OR (pd_mm BETWEEN 40 AND 80 AND mod(pd_mm * 10, 5) = 0)),
    CONSTRAINT ck_spectacle_status CHECK (status IN ('signed', 'voided')),
    CONSTRAINT ck_spectacle_void CHECK ((status = 'voided') = (void_reason IS NOT NULL AND voided_at IS NOT NULL AND voided_by IS NOT NULL)),
    CONSTRAINT ck_spectacle_some_power CHECK (coalesce(right_sphere, right_cylinder, left_sphere, left_cylinder) IS NOT NULL)
);
CREATE INDEX ix_spectacle_patient ON specialty_vision.spectacle_prescription (tenant_id, patient_id, signed_at DESC);
REVOKE DELETE, TRUNCATE ON specialty_vision.spectacle_prescription FROM {{module_role}};

-- Signed content is final: only the void fields (once) and the archived original (once) may change.
CREATE FUNCTION specialty_vision.spectacle_prescription_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.id, NEW.tenant_id, NEW.patient_id, NEW.exam_id, NEW.number, NEW.lens_type, NEW.usage, NEW.pd_mm, NEW.notes,
        NEW.right_sphere, NEW.right_cylinder, NEW.right_axis, NEW.right_add, NEW.right_acuity,
        NEW.left_sphere, NEW.left_cylinder, NEW.left_axis, NEW.left_add, NEW.left_acuity,
        NEW.valid_until, NEW.signed_at, NEW.signed_by, NEW.signature_meaning, NEW.content_sha256, NEW.signature_sha256)
       IS DISTINCT FROM
       (OLD.id, OLD.tenant_id, OLD.patient_id, OLD.exam_id, OLD.number, OLD.lens_type, OLD.usage, OLD.pd_mm, OLD.notes,
        OLD.right_sphere, OLD.right_cylinder, OLD.right_axis, OLD.right_add, OLD.right_acuity,
        OLD.left_sphere, OLD.left_cylinder, OLD.left_axis, OLD.left_add, OLD.left_acuity,
        OLD.valid_until, OLD.signed_at, OLD.signed_by, OLD.signature_meaning, OLD.content_sha256, OLD.signature_sha256) THEN
        RAISE EXCEPTION 'A signed spectacle prescription cannot be changed; void it and write a new one.' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'voided' AND (NEW.status, NEW.void_reason, NEW.voided_at, NEW.voided_by) IS DISTINCT FROM (OLD.status, OLD.void_reason, OLD.voided_at, OLD.voided_by) THEN
        RAISE EXCEPTION 'A voided spectacle prescription stays void.' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.core_document_id IS NOT NULL AND (NEW.core_document_id, NEW.document_sha256) IS DISTINCT FROM (OLD.core_document_id, OLD.document_sha256) THEN
        RAISE EXCEPTION 'The archived original of a spectacle prescription cannot be replaced.' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER tr_spectacle_prescription_final BEFORE UPDATE ON specialty_vision.spectacle_prescription
    FOR EACH ROW EXECUTE FUNCTION specialty_vision.spectacle_prescription_final();

ALTER TABLE specialty_vision.spectacle_prescription ENABLE ROW LEVEL SECURITY;
ALTER TABLE specialty_vision.spectacle_prescription FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON specialty_vision.spectacle_prescription
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
