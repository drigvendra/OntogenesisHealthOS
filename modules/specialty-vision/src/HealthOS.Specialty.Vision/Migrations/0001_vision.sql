-- Vision pack: laterality-aware eye examinations (one row per eye), procedures and their follow-up visits.
-- Patients and encounters belong to ClinicOS (referenced by id only). Examinations and procedures are permanent:
-- a correction is a new examination that references the one it corrects.

CREATE TABLE specialty_vision.eye_exam (
    id                  uuid NOT NULL PRIMARY KEY,
    tenant_id           uuid NOT NULL,
    patient_id          uuid NOT NULL,
    encounter_id        uuid NULL,
    examined_at         timestamptz NOT NULL,
    examined_by         uuid NOT NULL,
    form_version        integer NULL,
    corrects_exam_id    uuid NULL REFERENCES specialty_vision.eye_exam (id),
    correction_reason   varchar(500) NULL,
    CONSTRAINT ck_correction_reason CHECK ((corrects_exam_id IS NULL) = (correction_reason IS NULL))
);
CREATE INDEX ix_exam_patient ON specialty_vision.eye_exam (tenant_id, patient_id, examined_at DESC);
REVOKE UPDATE, DELETE, TRUNCATE ON specialty_vision.eye_exam FROM {{module_role}};

CREATE TABLE specialty_vision.eye_measurement (
    id               uuid NOT NULL PRIMARY KEY,
    tenant_id        uuid NOT NULL,
    exam_id          uuid NOT NULL REFERENCES specialty_vision.eye_exam (id),
    eye              varchar(5) NOT NULL,
    visual_acuity    varchar(20) NULL,
    iop_mmhg         numeric(4,1) NULL,
    sphere           numeric(5,2) NULL,
    cylinder         numeric(5,2) NULL,
    axis             smallint NULL,
    add_power        numeric(4,2) NULL,
    details          jsonb NOT NULL DEFAULT '{}',
    CONSTRAINT ux_measurement_eye UNIQUE (tenant_id, exam_id, eye),
    -- Laterality is always explicit: one row per eye, never "both".
    CONSTRAINT ck_eye CHECK (eye IN ('right', 'left')),
    CONSTRAINT ck_iop CHECK (iop_mmhg IS NULL OR iop_mmhg BETWEEN 0 AND 80),
    CONSTRAINT ck_sphere CHECK (sphere IS NULL OR (sphere BETWEEN -30 AND 30 AND mod(sphere * 100, 25) = 0)),
    CONSTRAINT ck_cylinder CHECK (cylinder IS NULL OR (cylinder BETWEEN -10 AND 10 AND mod(cylinder * 100, 25) = 0)),
    CONSTRAINT ck_axis CHECK (axis IS NULL OR axis BETWEEN 1 AND 180),
    CONSTRAINT ck_axis_with_cylinder CHECK ((coalesce(cylinder, 0) = 0) = (axis IS NULL)),
    CONSTRAINT ck_add CHECK (add_power IS NULL OR (add_power BETWEEN 0 AND 4 AND mod(add_power * 100, 25) = 0))
);
REVOKE UPDATE, DELETE, TRUNCATE ON specialty_vision.eye_measurement FROM {{module_role}};

CREATE TABLE specialty_vision.eye_procedure (
    id              uuid NOT NULL PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    patient_id      uuid NOT NULL,
    encounter_id    uuid NULL,
    eye             varchar(5) NOT NULL,
    name            varchar(100) NOT NULL,
    note            varchar(1000) NULL,
    performed_at    timestamptz NOT NULL,
    performed_by    uuid NOT NULL,
    CONSTRAINT ck_procedure_eye CHECK (eye IN ('right', 'left', 'both'))
);
CREATE INDEX ix_procedure_patient ON specialty_vision.eye_procedure (tenant_id, patient_id, performed_at DESC);
REVOKE UPDATE, DELETE, TRUNCATE ON specialty_vision.eye_procedure FROM {{module_role}};

CREATE TABLE specialty_vision.procedure_follow_up (
    id                     uuid NOT NULL PRIMARY KEY,
    tenant_id              uuid NOT NULL,
    procedure_id           uuid NOT NULL REFERENCES specialty_vision.eye_procedure (id),
    patient_id             uuid NOT NULL,
    due_on                 date NOT NULL,
    workflow_instance_id   uuid NOT NULL,
    state                  varchar(64) NOT NULL,
    state_label            varchar(100) NOT NULL,
    closed                 boolean NOT NULL DEFAULT false,
    review_note            varchar(2000) NULL,
    reviewed_at            timestamptz NULL,
    reviewed_by            uuid NULL
);
CREATE INDEX ix_follow_up_due ON specialty_vision.procedure_follow_up (tenant_id, closed, due_on);
REVOKE DELETE, TRUNCATE ON specialty_vision.procedure_follow_up FROM {{module_role}};

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['eye_exam', 'eye_measurement', 'eye_procedure', 'procedure_follow_up']
    LOOP
        EXECUTE format('ALTER TABLE specialty_vision.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE specialty_vision.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON specialty_vision.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
