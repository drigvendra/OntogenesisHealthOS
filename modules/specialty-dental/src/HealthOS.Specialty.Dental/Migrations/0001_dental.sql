-- Dental pack: tooth-level findings (odontogram), treatment plan items and recalls. Patients and encounters belong to
-- ClinicOS and are referenced by id only (no cross-schema foreign keys). Records are never deleted.

CREATE TABLE specialty_dental.tooth_finding (
    id                   uuid NOT NULL PRIMARY KEY,
    tenant_id            uuid NOT NULL,
    patient_id           uuid NOT NULL,
    encounter_id         uuid NULL,
    tooth                smallint NOT NULL,
    surfaces             varchar(10) NOT NULL DEFAULT '',
    condition            varchar(50) NOT NULL,
    note                 varchar(500) NULL,
    details              jsonb NOT NULL DEFAULT '{}',
    form_version         integer NULL,
    recorded_at          timestamptz NOT NULL,
    recorded_by          uuid NOT NULL,
    entered_in_error_at  timestamptz NULL,
    entered_in_error_by  uuid NULL,
    error_reason         varchar(500) NULL,
    -- FDI two-digit notation: permanent teeth 11-18, 21-28, 31-38, 41-48; primary teeth 51-55, 61-65, 71-75, 81-85.
    CONSTRAINT ck_fdi_tooth CHECK (
        (tooth / 10 BETWEEN 1 AND 4 AND tooth % 10 BETWEEN 1 AND 8)
        OR (tooth / 10 BETWEEN 5 AND 8 AND tooth % 10 BETWEEN 1 AND 5)),
    CONSTRAINT ck_surfaces CHECK (surfaces ~ '^M?O?D?B?L?$'),
    CONSTRAINT ck_error_recorded CHECK (
        (entered_in_error_at IS NULL AND entered_in_error_by IS NULL AND error_reason IS NULL)
        OR (entered_in_error_at IS NOT NULL AND entered_in_error_by IS NOT NULL AND error_reason IS NOT NULL))
);
CREATE INDEX ix_finding_patient ON specialty_dental.tooth_finding (tenant_id, patient_id, tooth, recorded_at DESC);
REVOKE DELETE, TRUNCATE ON specialty_dental.tooth_finding FROM {{module_role}};

-- Findings are permanent; the only change allowed is marking one as entered in error (once).
CREATE FUNCTION specialty_dental.protect_finding() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.entered_in_error_at IS NOT NULL
       OR NEW.tooth IS DISTINCT FROM OLD.tooth OR NEW.surfaces IS DISTINCT FROM OLD.surfaces OR NEW.condition IS DISTINCT FROM OLD.condition
       OR NEW.note IS DISTINCT FROM OLD.note OR NEW.details IS DISTINCT FROM OLD.details OR NEW.patient_id IS DISTINCT FROM OLD.patient_id
       OR NEW.recorded_at IS DISTINCT FROM OLD.recorded_at OR NEW.recorded_by IS DISTINCT FROM OLD.recorded_by THEN
        RAISE EXCEPTION 'dental findings are permanent; mark one as entered in error and record a new one' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_finding BEFORE UPDATE ON specialty_dental.tooth_finding
    FOR EACH ROW EXECUTE FUNCTION specialty_dental.protect_finding();

CREATE TABLE specialty_dental.treatment_item (
    id                     uuid NOT NULL PRIMARY KEY,
    tenant_id              uuid NOT NULL,
    patient_id             uuid NOT NULL,
    tooth                  smallint NULL,
    surfaces               varchar(10) NOT NULL DEFAULT '',
    procedure              varchar(100) NOT NULL,
    note                   varchar(500) NULL,
    workflow_instance_id   uuid NOT NULL,
    stage                  varchar(64) NOT NULL,
    stage_label            varchar(100) NOT NULL,
    finished               boolean NOT NULL DEFAULT false,
    created_at             timestamptz NOT NULL,
    created_by             uuid NOT NULL,
    updated_at             timestamptz NOT NULL,
    CONSTRAINT ck_item_tooth CHECK (tooth IS NULL
        OR (tooth / 10 BETWEEN 1 AND 4 AND tooth % 10 BETWEEN 1 AND 8)
        OR (tooth / 10 BETWEEN 5 AND 8 AND tooth % 10 BETWEEN 1 AND 5)),
    CONSTRAINT ck_item_surfaces CHECK (surfaces ~ '^M?O?D?B?L?$')
);
CREATE INDEX ix_item_patient ON specialty_dental.treatment_item (tenant_id, patient_id);
REVOKE DELETE, TRUNCATE ON specialty_dental.treatment_item FROM {{module_role}};

CREATE TABLE specialty_dental.recall (
    id             uuid NOT NULL PRIMARY KEY,
    tenant_id      uuid NOT NULL,
    patient_id     uuid NOT NULL,
    due_on         date NOT NULL,
    reason         varchar(300) NOT NULL,
    status         varchar(16) NOT NULL,
    created_at     timestamptz NOT NULL,
    created_by     uuid NOT NULL,
    closed_at      timestamptz NULL,
    closed_by      uuid NULL,
    CONSTRAINT ck_recall_status CHECK ((status = 'open' AND closed_at IS NULL) OR (status IN ('done', 'cancelled') AND closed_at IS NOT NULL AND closed_by IS NOT NULL))
);
CREATE INDEX ix_recall_due ON specialty_dental.recall (tenant_id, status, due_on);
REVOKE DELETE, TRUNCATE ON specialty_dental.recall FROM {{module_role}};

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['tooth_finding', 'treatment_item', 'recall']
    LOOP
        EXECUTE format('ALTER TABLE specialty_dental.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE specialty_dental.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON specialty_dental.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
