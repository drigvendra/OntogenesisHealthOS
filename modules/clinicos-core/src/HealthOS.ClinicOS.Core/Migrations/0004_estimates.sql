-- Clinic price list and treatment estimates. An issued estimate is fixed (lines and total); the patient's acceptance is
-- recorded by staff with how it was given; an accepted estimate converts once into a draft invoice.

CREATE TABLE clinicos.price_item (
    id             uuid NOT NULL PRIMARY KEY,
    tenant_id      uuid NOT NULL,
    code           varchar(30) NOT NULL,
    name           varchar(200) NOT NULL,
    category       varchar(60) NULL,
    price_minor    bigint NOT NULL,
    active         boolean NOT NULL DEFAULT true,
    updated_at     timestamptz NOT NULL,
    updated_by     uuid NOT NULL,
    CONSTRAINT ux_price_code UNIQUE (tenant_id, code),
    CONSTRAINT ck_price CHECK (price_minor BETWEEN 0 AND 100000000000),
    CONSTRAINT ck_price_code CHECK (code ~ '^[A-Z0-9][A-Z0-9._-]{0,29}$')
);
REVOKE DELETE, TRUNCATE ON clinicos.price_item FROM {{module_role}};

CREATE TABLE clinicos.estimate (
    id                  uuid NOT NULL PRIMARY KEY,
    tenant_id           uuid NOT NULL,
    number              varchar(20) NOT NULL,
    patient_id          uuid NOT NULL REFERENCES clinicos.patient (id),
    encounter_id        uuid NULL REFERENCES clinicos.encounter (id),
    currency            char(3) NOT NULL,
    status              varchar(16) NOT NULL,
    valid_until         date NOT NULL,
    notes               varchar(1000) NULL,
    total_minor         bigint NOT NULL DEFAULT 0,
    created_at          timestamptz NOT NULL,
    created_by          uuid NOT NULL,
    issued_at           timestamptz NULL,
    issued_by           uuid NULL,
    decided_at          timestamptz NULL,
    decided_by          uuid NULL,
    decision_method     varchar(20) NULL,
    decision_note       varchar(500) NULL,
    invoice_id          uuid NULL REFERENCES clinicos.invoice (id),
    CONSTRAINT ux_estimate_number UNIQUE (tenant_id, number),
    CONSTRAINT ux_estimate_invoice UNIQUE (tenant_id, invoice_id),
    CONSTRAINT ck_estimate_status CHECK (status IN ('draft', 'issued', 'accepted', 'declined')),
    CONSTRAINT ck_estimate_issued CHECK (status = 'draft' OR (issued_at IS NOT NULL AND issued_by IS NOT NULL)),
    CONSTRAINT ck_estimate_decided CHECK ((status IN ('accepted', 'declined')) = (decided_at IS NOT NULL AND decided_by IS NOT NULL AND decision_method IS NOT NULL)),
    CONSTRAINT ck_decision_method CHECK (decision_method IS NULL OR decision_method IN ('in-person', 'phone', 'written', 'other')),
    CONSTRAINT ck_invoice_only_when_accepted CHECK (invoice_id IS NULL OR status = 'accepted')
);
CREATE INDEX ix_estimate_patient ON clinicos.estimate (tenant_id, patient_id, created_at DESC);
REVOKE DELETE, TRUNCATE ON clinicos.estimate FROM {{module_role}};

CREATE TABLE clinicos.estimate_line (
    id                 uuid NOT NULL PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    estimate_id        uuid NOT NULL REFERENCES clinicos.estimate (id),
    position           integer NOT NULL,
    price_item_id      uuid NULL REFERENCES clinicos.price_item (id),
    description        varchar(200) NOT NULL,
    tooth              smallint NULL,
    quantity           integer NOT NULL,
    unit_price_minor   bigint NOT NULL,
    amount_minor       bigint NOT NULL,
    CONSTRAINT ux_estimate_line_position UNIQUE (tenant_id, estimate_id, position),
    CONSTRAINT ck_est_quantity CHECK (quantity BETWEEN 1 AND 10000),
    CONSTRAINT ck_est_price CHECK (unit_price_minor BETWEEN 0 AND 100000000000),
    CONSTRAINT ck_est_amount CHECK (amount_minor = quantity * unit_price_minor)
);
REVOKE TRUNCATE ON clinicos.estimate_line FROM {{module_role}};

-- Lines change only on drafts; an issued estimate keeps its total; decisions are final; conversion happens once.
CREATE FUNCTION clinicos.protect_estimate() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    line_total bigint;
BEGIN
    IF OLD.status <> 'draft' AND (NEW.total_minor <> OLD.total_minor OR NEW.number <> OLD.number OR NEW.patient_id <> OLD.patient_id
        OR NEW.valid_until <> OLD.valid_until OR NEW.currency <> OLD.currency OR NEW.notes IS DISTINCT FROM OLD.notes) THEN
        RAISE EXCEPTION 'issued estimates cannot change' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status IN ('accepted', 'declined') AND (NEW.status <> OLD.status OR NEW.decided_at IS DISTINCT FROM OLD.decided_at) THEN
        RAISE EXCEPTION 'the patient''s decision is final' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.invoice_id IS NOT NULL AND NEW.invoice_id IS DISTINCT FROM OLD.invoice_id THEN
        RAISE EXCEPTION 'an estimate converts to an invoice only once' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'draft' AND NEW.status = 'issued' THEN
        SELECT coalesce(sum(amount_minor), 0) INTO line_total FROM clinicos.estimate_line WHERE estimate_id = NEW.id;
        IF line_total = 0 OR line_total <> NEW.total_minor THEN
            RAISE EXCEPTION 'an issued estimate must have lines and its total must equal them' USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_estimate BEFORE UPDATE ON clinicos.estimate
    FOR EACH ROW EXECUTE FUNCTION clinicos.protect_estimate();

CREATE FUNCTION clinicos.protect_estimate_line() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    parent uuid := COALESCE(NEW.estimate_id, OLD.estimate_id);
BEGIN
    IF (SELECT status FROM clinicos.estimate WHERE id = parent) IS DISTINCT FROM 'draft' THEN
        RAISE EXCEPTION 'lines of an issued estimate cannot change' USING ERRCODE = 'check_violation';
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_estimate_line BEFORE INSERT OR UPDATE OR DELETE ON clinicos.estimate_line
    FOR EACH ROW EXECUTE FUNCTION clinicos.protect_estimate_line();

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['price_item', 'estimate', 'estimate_line']
    LOOP
        EXECUTE format('ALTER TABLE clinicos.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE clinicos.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON clinicos.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
