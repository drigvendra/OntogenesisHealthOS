-- General practice pack: vital signs and medical certificates. Patients and encounters belong to ClinicOS (referenced by id only).
-- Vital signs are permanent: a correction is a new set that references the one it corrects. A signed certificate is final:
-- only voiding (with a reason, once) and recording the archived original PDF (once) are allowed, and nothing is deleted.

CREATE TABLE specialty_general.vital_signs (
    id                  uuid NOT NULL PRIMARY KEY,
    tenant_id           uuid NOT NULL,
    patient_id          uuid NOT NULL,
    encounter_id        uuid NULL,
    taken_at            timestamptz NOT NULL,
    recorded_at         timestamptz NOT NULL,
    recorded_by         uuid NOT NULL,
    systolic            smallint NULL,
    diastolic           smallint NULL,
    pulse               smallint NULL,
    temperature         numeric(4,1) NULL,
    temperature_unit    char(1) NULL,
    respiratory_rate    smallint NULL,
    spo2                smallint NULL,
    weight_kg           numeric(5,1) NULL,
    height_cm           numeric(4,1) NULL,
    blood_sugar_mg_dl   smallint NULL,
    sugar_timing        varchar(10) NULL,
    note                varchar(500) NULL,
    corrects_id         uuid NULL REFERENCES specialty_general.vital_signs (id),
    correction_reason   varchar(500) NULL,
    CONSTRAINT ck_vitals_bp CHECK ((systolic IS NULL) = (diastolic IS NULL)
        AND (systolic IS NULL OR (systolic BETWEEN 50 AND 300 AND diastolic BETWEEN 20 AND 200 AND diastolic < systolic))),
    CONSTRAINT ck_vitals_pulse CHECK (pulse IS NULL OR pulse BETWEEN 20 AND 250),
    CONSTRAINT ck_vitals_temperature CHECK ((temperature IS NULL) = (temperature_unit IS NULL)
        AND (temperature IS NULL OR (temperature_unit = 'C' AND temperature BETWEEN 30 AND 45) OR (temperature_unit = 'F' AND temperature BETWEEN 86 AND 113))),
    CONSTRAINT ck_vitals_respiratory_rate CHECK (respiratory_rate IS NULL OR respiratory_rate BETWEEN 4 AND 80),
    CONSTRAINT ck_vitals_spo2 CHECK (spo2 IS NULL OR spo2 BETWEEN 50 AND 100),
    CONSTRAINT ck_vitals_weight CHECK (weight_kg IS NULL OR weight_kg BETWEEN 0.5 AND 400),
    CONSTRAINT ck_vitals_height CHECK (height_cm IS NULL OR height_cm BETWEEN 30 AND 250),
    CONSTRAINT ck_vitals_sugar CHECK ((blood_sugar_mg_dl IS NULL) = (sugar_timing IS NULL)
        AND (blood_sugar_mg_dl IS NULL OR (blood_sugar_mg_dl BETWEEN 20 AND 800 AND sugar_timing IN ('fasting', 'random', 'post-meal')))),
    CONSTRAINT ck_vitals_something CHECK (coalesce(systolic, pulse, respiratory_rate, spo2, blood_sugar_mg_dl) IS NOT NULL
        OR coalesce(temperature, weight_kg, height_cm) IS NOT NULL),
    CONSTRAINT ck_vitals_correction CHECK ((corrects_id IS NULL) = (correction_reason IS NULL))
);
CREATE INDEX ix_vitals_patient ON specialty_general.vital_signs (tenant_id, patient_id, taken_at DESC);
REVOKE UPDATE, DELETE, TRUNCATE ON specialty_general.vital_signs FROM {{module_role}};

ALTER TABLE specialty_general.vital_signs ENABLE ROW LEVEL SECURITY;
ALTER TABLE specialty_general.vital_signs FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON specialty_general.vital_signs
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

CREATE TABLE specialty_general.medical_certificate (
    id                  uuid NOT NULL PRIMARY KEY,
    tenant_id           uuid NOT NULL,
    patient_id          uuid NOT NULL,
    encounter_id        uuid NULL,
    number              varchar(30) NOT NULL,
    kind                varchar(12) NOT NULL,
    examined_on         date NOT NULL,
    from_date           date NULL,
    to_date             date NULL,
    condition           varchar(300) NULL,
    purpose             varchar(200) NULL,
    body                varchar(2000) NULL,
    remarks             varchar(500) NULL,
    signed_at           timestamptz NOT NULL,
    signed_by           uuid NOT NULL,
    signature_meaning   varchar(200) NOT NULL,
    content_sha256      char(64) NOT NULL,
    signature_sha256    char(64) NOT NULL,
    status              varchar(10) NOT NULL DEFAULT 'signed',
    void_reason         varchar(500) NULL,
    voided_at           timestamptz NULL,
    voided_by           uuid NULL,
    core_document_id    uuid NULL,
    document_sha256     char(64) NULL,
    CONSTRAINT ux_certificate_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_certificate_kind CHECK (
        (kind = 'sick-leave' AND from_date IS NOT NULL AND to_date IS NOT NULL AND to_date >= from_date AND to_date - from_date < 90 AND body IS NULL)
        OR (kind = 'fitness' AND from_date IS NOT NULL AND to_date IS NULL AND body IS NULL)
        OR (kind = 'general' AND body IS NOT NULL AND from_date IS NULL AND to_date IS NULL)),
    CONSTRAINT ck_certificate_status CHECK (status IN ('signed', 'voided')),
    CONSTRAINT ck_certificate_void CHECK ((status = 'voided') = (void_reason IS NOT NULL AND voided_at IS NOT NULL AND voided_by IS NOT NULL))
);
CREATE INDEX ix_certificate_patient ON specialty_general.medical_certificate (tenant_id, patient_id, signed_at DESC);
CREATE INDEX ix_certificate_signed ON specialty_general.medical_certificate (tenant_id, signed_at DESC);
REVOKE DELETE, TRUNCATE ON specialty_general.medical_certificate FROM {{module_role}};

CREATE FUNCTION specialty_general.medical_certificate_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.id, NEW.tenant_id, NEW.patient_id, NEW.encounter_id, NEW.number, NEW.kind, NEW.examined_on, NEW.from_date, NEW.to_date, NEW.condition,
        NEW.purpose, NEW.body, NEW.remarks, NEW.signed_at, NEW.signed_by, NEW.signature_meaning, NEW.content_sha256, NEW.signature_sha256)
       IS DISTINCT FROM
       (OLD.id, OLD.tenant_id, OLD.patient_id, OLD.encounter_id, OLD.number, OLD.kind, OLD.examined_on, OLD.from_date, OLD.to_date, OLD.condition,
        OLD.purpose, OLD.body, OLD.remarks, OLD.signed_at, OLD.signed_by, OLD.signature_meaning, OLD.content_sha256, OLD.signature_sha256) THEN
        RAISE EXCEPTION 'A signed medical certificate cannot be changed; void it and issue a new one.' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'voided' AND (NEW.status, NEW.void_reason, NEW.voided_at, NEW.voided_by) IS DISTINCT FROM (OLD.status, OLD.void_reason, OLD.voided_at, OLD.voided_by) THEN
        RAISE EXCEPTION 'A voided medical certificate stays void.' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.core_document_id IS NOT NULL AND (NEW.core_document_id, NEW.document_sha256) IS DISTINCT FROM (OLD.core_document_id, OLD.document_sha256) THEN
        RAISE EXCEPTION 'The archived original of a medical certificate cannot be replaced.' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER tr_medical_certificate_final BEFORE UPDATE ON specialty_general.medical_certificate
    FOR EACH ROW EXECUTE FUNCTION specialty_general.medical_certificate_final();

ALTER TABLE specialty_general.medical_certificate ENABLE ROW LEVEL SECURITY;
ALTER TABLE specialty_general.medical_certificate FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON specialty_general.medical_certificate
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
