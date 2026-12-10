-- The patient's conditions (diagnosis list): what a doctor has recorded the patient as having, active or resolved.
-- A condition is never deleted; its name and who recorded it never change. Status moves between active and resolved;
-- "entered in error" (with a reason) is final. One active entry per condition name per patient.

CREATE TABLE specialty_general.patient_condition (
    id              uuid NOT NULL PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    patient_id      uuid NOT NULL,
    name            varchar(200) NOT NULL,
    since           varchar(40) NULL,
    note            varchar(500) NULL,
    status          varchar(16) NOT NULL DEFAULT 'active',
    recorded_at     timestamptz NOT NULL,
    recorded_by     uuid NOT NULL,
    changed_at      timestamptz NULL,
    changed_by      uuid NULL,
    change_reason   varchar(500) NULL,
    CONSTRAINT ck_condition_status CHECK (status IN ('active', 'resolved', 'entered-in-error')),
    CONSTRAINT ck_condition_error_reason CHECK (status <> 'entered-in-error' OR change_reason IS NOT NULL),
    CONSTRAINT ck_condition_name CHECK (length(btrim(name)) > 0)
);
CREATE UNIQUE INDEX ux_condition_active_name ON specialty_general.patient_condition (tenant_id, patient_id, lower(name)) WHERE status = 'active';
CREATE INDEX ix_condition_patient ON specialty_general.patient_condition (tenant_id, patient_id);
CREATE INDEX ix_condition_active ON specialty_general.patient_condition (tenant_id, lower(name)) WHERE status = 'active';
REVOKE DELETE, TRUNCATE ON specialty_general.patient_condition FROM {{module_role}};

CREATE FUNCTION specialty_general.patient_condition_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.id, NEW.tenant_id, NEW.patient_id, NEW.name, NEW.recorded_at, NEW.recorded_by)
       IS DISTINCT FROM (OLD.id, OLD.tenant_id, OLD.patient_id, OLD.name, OLD.recorded_at, OLD.recorded_by) THEN
        RAISE EXCEPTION 'A recorded condition keeps its name; mark it entered in error and record the right one.' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'entered-in-error' THEN
        RAISE EXCEPTION 'A condition entered in error stays that way.' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;

CREATE TRIGGER tr_patient_condition_guard BEFORE UPDATE ON specialty_general.patient_condition
    FOR EACH ROW EXECUTE FUNCTION specialty_general.patient_condition_guard();

ALTER TABLE specialty_general.patient_condition ENABLE ROW LEVEL SECURITY;
ALTER TABLE specialty_general.patient_condition FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON specialty_general.patient_condition
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
