-- Periodontal charts: one examination with a row per tooth; each present tooth has six sites (DB, B, MB, DL, L, ML) with
-- probing depth, recession and bleeding on probing. Charts are permanent: a correction is a new examination that references
-- the one it corrects.

CREATE TABLE specialty_dental.perio_exam (
    id                  uuid NOT NULL PRIMARY KEY,
    tenant_id           uuid NOT NULL,
    patient_id          uuid NOT NULL,
    encounter_id        uuid NULL,
    recorded_at         timestamptz NOT NULL,
    recorded_by         uuid NOT NULL,
    note                varchar(1000) NULL,
    corrects_exam_id    uuid NULL REFERENCES specialty_dental.perio_exam (id),
    correction_reason   varchar(500) NULL,
    CONSTRAINT ck_perio_correction CHECK ((corrects_exam_id IS NULL) = (correction_reason IS NULL))
);
CREATE INDEX ix_perio_exam_patient ON specialty_dental.perio_exam (tenant_id, patient_id, recorded_at DESC);
REVOKE UPDATE, DELETE, TRUNCATE ON specialty_dental.perio_exam FROM {{module_role}};

CREATE TABLE specialty_dental.perio_tooth (
    id          uuid NOT NULL PRIMARY KEY,
    tenant_id   uuid NOT NULL,
    exam_id     uuid NOT NULL REFERENCES specialty_dental.perio_exam (id),
    tooth       smallint NOT NULL,
    missing     boolean NOT NULL DEFAULT false,
    sites       jsonb NOT NULL DEFAULT '[]',
    mobility    smallint NULL,
    furcation   smallint NULL,
    CONSTRAINT ux_perio_tooth UNIQUE (tenant_id, exam_id, tooth),
    -- Permanent teeth only: periodontal charting is for the adult dentition.
    CONSTRAINT ck_perio_tooth CHECK (tooth / 10 BETWEEN 1 AND 4 AND tooth % 10 BETWEEN 1 AND 8),
    CONSTRAINT ck_perio_sites CHECK (jsonb_typeof(sites) = 'array' AND
        ((missing AND jsonb_array_length(sites) = 0 AND mobility IS NULL AND furcation IS NULL) OR (NOT missing AND jsonb_array_length(sites) = 6))),
    CONSTRAINT ck_perio_mobility CHECK (mobility IS NULL OR mobility BETWEEN 0 AND 3),
    CONSTRAINT ck_perio_furcation CHECK (furcation IS NULL OR furcation BETWEEN 0 AND 3)
);
REVOKE UPDATE, DELETE, TRUNCATE ON specialty_dental.perio_tooth FROM {{module_role}};

-- Dental laboratory work (crowns, bridges, dentures, appliances): ordered → sent → received → fitted, or cancelled with a
-- reason. Orders are never deleted.
CREATE TABLE specialty_dental.lab_order (
    id                  uuid NOT NULL PRIMARY KEY,
    tenant_id           uuid NOT NULL,
    patient_id          uuid NOT NULL,
    number              varchar(20) NOT NULL,
    treatment_item_id   uuid NULL REFERENCES specialty_dental.treatment_item (id),
    lab_name            varchar(200) NOT NULL,
    work_type           varchar(100) NOT NULL,
    teeth               varchar(100) NOT NULL DEFAULT '',
    shade               varchar(30) NULL,
    material            varchar(100) NULL,
    instructions        varchar(1000) NULL,
    due_on              date NULL,
    status              varchar(12) NOT NULL,
    created_at          timestamptz NOT NULL,
    created_by          uuid NOT NULL,
    sent_at             timestamptz NULL,
    received_at         timestamptz NULL,
    fitted_at           timestamptz NULL,
    cancelled_at        timestamptz NULL,
    cancel_reason       varchar(500) NULL,
    updated_at          timestamptz NOT NULL,
    updated_by          uuid NOT NULL,
    CONSTRAINT ux_lab_order_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_lab_order_status CHECK (status IN ('ordered', 'sent', 'received', 'fitted', 'cancelled')),
    CONSTRAINT ck_lab_order_teeth CHECK (teeth ~ '^([1-8][1-8](,[1-8][1-8])*)?$'),
    CONSTRAINT ck_lab_order_cancel CHECK ((status = 'cancelled') = (cancelled_at IS NOT NULL AND cancel_reason IS NOT NULL))
);
CREATE INDEX ix_lab_order_patient ON specialty_dental.lab_order (tenant_id, patient_id, created_at DESC);
CREATE INDEX ix_lab_order_open ON specialty_dental.lab_order (tenant_id, status, due_on);
REVOKE DELETE, TRUNCATE ON specialty_dental.lab_order FROM {{module_role}};

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['perio_exam', 'perio_tooth', 'lab_order']
    LOOP
        EXECUTE format('ALTER TABLE specialty_dental.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE specialty_dental.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON specialty_dental.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
