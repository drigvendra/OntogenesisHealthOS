-- Patient merge: a duplicate record is linked to the surviving record instead of being changed or deleted. Nothing is
-- moved: signed notes, issued invoices and prescriptions keep the patient they were made for. The survivor's views include
-- the merged records; the merged record accepts no new entries. Undoing a merge clears the link (history is kept).

ALTER TABLE clinicos.patient ADD COLUMN merged_into_id uuid NULL REFERENCES clinicos.patient (id);
ALTER TABLE clinicos.patient ADD CONSTRAINT ck_patient_not_merged_into_self CHECK (merged_into_id IS NULL OR merged_into_id <> id);
CREATE INDEX ix_patient_merged_into ON clinicos.patient (tenant_id, merged_into_id) WHERE merged_into_id IS NOT NULL;

CREATE TABLE clinicos.patient_merge (
    id            uuid NOT NULL PRIMARY KEY,
    tenant_id     uuid NOT NULL,
    survivor_id   uuid NOT NULL REFERENCES clinicos.patient (id),
    merged_id     uuid NOT NULL REFERENCES clinicos.patient (id),
    reason        varchar(500) NOT NULL,
    merged_at     timestamptz NOT NULL,
    merged_by     uuid NOT NULL,
    undone_at     timestamptz NULL,
    undone_by     uuid NULL,
    undo_reason   varchar(500) NULL,
    CONSTRAINT ck_merge_distinct CHECK (survivor_id <> merged_id),
    CONSTRAINT ck_merge_undo CHECK ((undone_at IS NULL) = (undone_by IS NULL) AND (undone_at IS NULL) = (undo_reason IS NULL))
);
CREATE UNIQUE INDEX ux_patient_merge_active ON clinicos.patient_merge (tenant_id, merged_id) WHERE undone_at IS NULL;
CREATE INDEX ix_patient_merge_survivor ON clinicos.patient_merge (tenant_id, survivor_id, merged_at DESC);
REVOKE DELETE, TRUNCATE ON clinicos.patient_merge FROM {{module_role}};

-- A merge record is history: only the undo columns may be filled, once.
CREATE FUNCTION clinicos.protect_patient_merge() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.undone_at IS NOT NULL OR NEW.survivor_id <> OLD.survivor_id OR NEW.merged_id <> OLD.merged_id OR NEW.reason <> OLD.reason
       OR NEW.merged_at <> OLD.merged_at OR NEW.merged_by <> OLD.merged_by OR NEW.tenant_id <> OLD.tenant_id THEN
        RAISE EXCEPTION 'a patient merge record cannot be changed (only undone once)' USING ERRCODE = '42501';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_patient_merge BEFORE UPDATE ON clinicos.patient_merge
    FOR EACH ROW EXECUTE FUNCTION clinicos.protect_patient_merge();

-- Safety net behind the application checks: nothing new is recorded against a merged record.
CREATE FUNCTION clinicos.refuse_merged_patient() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM clinicos.patient p WHERE p.id = NEW.patient_id AND p.merged_into_id IS NOT NULL) THEN
        RAISE EXCEPTION 'this patient record was merged into another record' USING ERRCODE = '23514';
    END IF;
    RETURN NEW;
END
$$;

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['consent', 'appointment', 'encounter', 'follow_up', 'invoice', 'allergy', 'prescription', 'estimate']
    LOOP
        EXECUTE format('CREATE TRIGGER trg_refuse_merged_patient BEFORE INSERT ON clinicos.%I FOR EACH ROW EXECUTE FUNCTION clinicos.refuse_merged_patient()', t);
    END LOOP;

    ALTER TABLE clinicos.patient_merge ENABLE ROW LEVEL SECURITY;
    ALTER TABLE clinicos.patient_merge FORCE ROW LEVEL SECURITY;
    CREATE POLICY tenant_only ON clinicos.patient_merge
        USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
        WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
END
$$;
