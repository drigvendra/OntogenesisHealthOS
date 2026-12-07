-- Allergies, prescriptions and prescription templates. Prescriptions are written and signed by the encounter's
-- practitioner only (no drug database, no suggestions). A signed prescription is final; it can only be voided.

CREATE TABLE clinicos.allergy (
    id                 uuid NOT NULL PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    patient_id         uuid NOT NULL REFERENCES clinicos.patient (id),
    substance          varchar(100) NOT NULL,
    reaction           varchar(200) NULL,
    severity           varchar(16) NOT NULL,
    status             varchar(20) NOT NULL,
    recorded_at        timestamptz NOT NULL,
    recorded_by        uuid NOT NULL,
    error_at           timestamptz NULL,
    error_by           uuid NULL,
    error_reason       varchar(300) NULL,
    CONSTRAINT ck_allergy_severity CHECK (severity IN ('mild', 'moderate', 'severe', 'unknown')),
    CONSTRAINT ck_allergy_status CHECK (
        (status = 'active' AND error_at IS NULL AND error_by IS NULL AND error_reason IS NULL)
        OR (status = 'entered-in-error' AND error_at IS NOT NULL AND error_by IS NOT NULL AND error_reason IS NOT NULL))
);
CREATE INDEX ix_allergy_patient ON clinicos.allergy (tenant_id, patient_id);
REVOKE DELETE, TRUNCATE ON clinicos.allergy FROM {{module_role}};

CREATE TABLE clinicos.prescription (
    id                   uuid NOT NULL PRIMARY KEY,
    tenant_id            uuid NOT NULL,
    number               varchar(20) NOT NULL,
    encounter_id         uuid NOT NULL REFERENCES clinicos.encounter (id),
    patient_id           uuid NOT NULL REFERENCES clinicos.patient (id),
    practitioner_id      uuid NOT NULL REFERENCES clinicos.practitioner (id),
    advice               varchar(2000) NULL,
    status               varchar(16) NOT NULL,
    created_at           timestamptz NOT NULL,
    created_by           uuid NOT NULL,
    updated_at           timestamptz NOT NULL,
    signed_at            timestamptz NULL,
    signed_by            uuid NULL,
    signature_meaning    varchar(200) NULL,
    allergies_reviewed   boolean NOT NULL DEFAULT false,
    content_sha256       char(64) NULL,
    signature_sha256     char(64) NULL,
    voided_at            timestamptz NULL,
    voided_by            uuid NULL,
    void_reason          varchar(500) NULL,
    CONSTRAINT ux_prescription_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_prescription_status CHECK (status IN ('draft', 'signed', 'voided')),
    CONSTRAINT ck_prescription_signed CHECK (status = 'draft'
        OR (signed_at IS NOT NULL AND signed_by IS NOT NULL AND signature_meaning IS NOT NULL AND content_sha256 IS NOT NULL AND signature_sha256 IS NOT NULL)),
    CONSTRAINT ck_prescription_void CHECK ((status = 'voided') = (voided_at IS NOT NULL AND voided_by IS NOT NULL AND void_reason IS NOT NULL))
);
CREATE UNIQUE INDEX ux_one_draft_prescription ON clinicos.prescription (tenant_id, encounter_id) WHERE status = 'draft';
CREATE INDEX ix_prescription_patient ON clinicos.prescription (tenant_id, patient_id, created_at DESC);
REVOKE DELETE, TRUNCATE ON clinicos.prescription FROM {{module_role}};

CREATE TABLE clinicos.prescription_item (
    id                uuid NOT NULL PRIMARY KEY,
    tenant_id         uuid NOT NULL,
    prescription_id   uuid NOT NULL REFERENCES clinicos.prescription (id),
    position          integer NOT NULL,
    medicine          varchar(200) NOT NULL,
    dose              varchar(60) NOT NULL,
    frequency         varchar(40) NOT NULL,
    timing            varchar(40) NULL,
    duration          varchar(40) NOT NULL,
    quantity          varchar(40) NULL,
    instructions      varchar(300) NULL,
    CONSTRAINT ux_item_position UNIQUE (tenant_id, prescription_id, position)
);
REVOKE TRUNCATE ON clinicos.prescription_item FROM {{module_role}};

-- Signed prescriptions are final: the only change allowed is voiding (once, with a reason). Items follow their prescription.
CREATE FUNCTION clinicos.protect_prescription() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.status = 'voided' THEN
        RAISE EXCEPTION 'voided prescriptions are final' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'signed' AND (NEW.status <> 'voided'
        OR NEW.advice IS DISTINCT FROM OLD.advice OR NEW.signed_at IS DISTINCT FROM OLD.signed_at OR NEW.signed_by IS DISTINCT FROM OLD.signed_by
        OR NEW.signature_sha256 IS DISTINCT FROM OLD.signature_sha256 OR NEW.content_sha256 IS DISTINCT FROM OLD.content_sha256 OR NEW.number IS DISTINCT FROM OLD.number) THEN
        RAISE EXCEPTION 'signed prescriptions are final; void it and write a new one' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_prescription BEFORE UPDATE ON clinicos.prescription
    FOR EACH ROW EXECUTE FUNCTION clinicos.protect_prescription();

CREATE FUNCTION clinicos.protect_prescription_item() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    parent uuid := COALESCE(NEW.prescription_id, OLD.prescription_id);
BEGIN
    IF (SELECT status FROM clinicos.prescription WHERE id = parent) IS DISTINCT FROM 'draft' THEN
        RAISE EXCEPTION 'items of a signed prescription cannot change' USING ERRCODE = 'check_violation';
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_prescription_item BEFORE INSERT OR UPDATE OR DELETE ON clinicos.prescription_item
    FOR EACH ROW EXECUTE FUNCTION clinicos.protect_prescription_item();

CREATE TABLE clinicos.prescription_template (
    id           uuid NOT NULL PRIMARY KEY,
    tenant_id    uuid NOT NULL,
    name         varchar(100) NOT NULL,
    items        jsonb NOT NULL,
    advice       varchar(2000) NULL,
    active       boolean NOT NULL DEFAULT true,
    created_at   timestamptz NOT NULL,
    created_by   uuid NOT NULL,
    updated_at   timestamptz NOT NULL
);
CREATE UNIQUE INDEX ux_template_name ON clinicos.prescription_template (tenant_id, lower(name)) WHERE active;
REVOKE DELETE, TRUNCATE ON clinicos.prescription_template FROM {{module_role}};

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['allergy', 'prescription', 'prescription_item', 'prescription_template']
    LOOP
        EXECUTE format('ALTER TABLE clinicos.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE clinicos.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON clinicos.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
