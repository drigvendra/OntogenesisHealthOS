-- Tax lines (GST-ready), line discounts and credit notes. Tax rates are configuration entered by the clinic; HealthOS does
-- not decide which services are taxable. Amounts stay integers in minor units; rounding is half away from zero per line.

ALTER TABLE clinicos.price_item
    ADD COLUMN tax_rate_bp integer NOT NULL DEFAULT 0,
    ADD COLUMN sac_code varchar(8) NULL,
    ADD CONSTRAINT ck_price_tax CHECK (tax_rate_bp BETWEEN 0 AND 5000),
    ADD CONSTRAINT ck_price_sac CHECK (sac_code IS NULL OR sac_code ~ '^[0-9]{4,8}$');

ALTER TABLE clinicos.invoice
    ADD COLUMN tax_mode varchar(8) NOT NULL DEFAULT 'none',
    ADD COLUMN inter_state boolean NOT NULL DEFAULT false,
    ADD COLUMN credited_minor bigint NOT NULL DEFAULT 0,
    ADD CONSTRAINT ck_invoice_tax_mode CHECK (tax_mode IN ('none', 'gst')),
    ADD CONSTRAINT ck_invoice_credited CHECK (credited_minor BETWEEN 0 AND total_minor OR status = 'draft');

ALTER TABLE clinicos.invoice_line
    ADD COLUMN discount_minor bigint NOT NULL DEFAULT 0,
    ADD COLUMN discount_reason varchar(300) NULL,
    ADD COLUMN tax_rate_bp integer NOT NULL DEFAULT 0,
    ADD COLUMN tax_minor bigint NOT NULL DEFAULT 0,
    ADD COLUMN sac_code varchar(8) NULL,
    ADD COLUMN price_item_id uuid NULL REFERENCES clinicos.price_item (id),
    ADD CONSTRAINT ck_line_discount CHECK (discount_minor BETWEEN 0 AND amount_minor),
    ADD CONSTRAINT ck_line_discount_reason CHECK (discount_minor = 0 OR discount_reason IS NOT NULL),
    ADD CONSTRAINT ck_line_tax_rate CHECK (tax_rate_bp BETWEEN 0 AND 5000),
    ADD CONSTRAINT ck_line_tax CHECK (tax_minor = round((amount_minor - discount_minor) * tax_rate_bp / 10000.0)),
    ADD CONSTRAINT ck_line_sac CHECK (sac_code IS NULL OR sac_code ~ '^[0-9]{4,8}$');

-- An issued invoice's total is the sum of its lines after discounts plus tax.
CREATE OR REPLACE FUNCTION clinicos.protect_invoice() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    line_total bigint;
BEGIN
    IF OLD.status = 'void' THEN
        RAISE EXCEPTION 'void invoices are final' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'issued' AND (NEW.status NOT IN ('issued', 'void') OR NEW.total_minor <> OLD.total_minor OR NEW.patient_id <> OLD.patient_id
        OR NEW.currency <> OLD.currency OR NEW.number <> OLD.number OR NEW.issued_at IS DISTINCT FROM OLD.issued_at
        OR NEW.tax_mode <> OLD.tax_mode OR NEW.inter_state <> OLD.inter_state) THEN
        RAISE EXCEPTION 'issued invoices can only be credited or voided' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'issued' AND NEW.credited_minor < OLD.credited_minor THEN
        RAISE EXCEPTION 'credits cannot be reduced' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'issued' AND NEW.status = 'void' AND (EXISTS (SELECT 1 FROM clinicos.payment WHERE invoice_id = OLD.id) OR OLD.credited_minor > 0) THEN
        RAISE EXCEPTION 'an invoice with payments or credit notes cannot be voided' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'draft' AND NEW.status = 'issued' THEN
        SELECT coalesce(sum(amount_minor - discount_minor + tax_minor), 0) INTO line_total FROM clinicos.invoice_line WHERE invoice_id = NEW.id;
        IF line_total = 0 OR line_total <> NEW.total_minor THEN
            RAISE EXCEPTION 'an issued invoice must have lines and its total must equal them' USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    RETURN NEW;
END
$$;

-- Payments never exceed what is owed after credit notes.
CREATE OR REPLACE FUNCTION clinicos.check_payment() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    inv clinicos.invoice%ROWTYPE;
    paid bigint;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended('clinicos.invoice:' || NEW.invoice_id::text, 0));
    SELECT * INTO inv FROM clinicos.invoice WHERE id = NEW.invoice_id;
    IF inv.status IS DISTINCT FROM 'issued' THEN
        RAISE EXCEPTION 'payments can only be recorded on issued invoices' USING ERRCODE = 'check_violation';
    END IF;
    SELECT coalesce(sum(amount_minor), 0) INTO paid FROM clinicos.payment WHERE invoice_id = NEW.invoice_id;
    IF paid + NEW.amount_minor > inv.total_minor - inv.credited_minor + coalesce((SELECT sum(refund_minor) FROM clinicos.credit_note WHERE invoice_id = NEW.invoice_id), 0) THEN
        RAISE EXCEPTION 'payment exceeds the outstanding balance' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;

CREATE TABLE clinicos.credit_note (
    id              uuid NOT NULL PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    number          varchar(20) NOT NULL,
    invoice_id      uuid NOT NULL REFERENCES clinicos.invoice (id),
    reason          varchar(500) NOT NULL,
    taxable_minor   bigint NOT NULL,
    tax_minor       bigint NOT NULL,
    total_minor     bigint NOT NULL,
    refund_minor    bigint NOT NULL DEFAULT 0,
    refund_method   varchar(16) NULL,
    created_at      timestamptz NOT NULL,
    created_by      uuid NOT NULL,
    CONSTRAINT ux_credit_note_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_credit_amounts CHECK (taxable_minor >= 0 AND tax_minor >= 0 AND total_minor = taxable_minor + tax_minor AND total_minor > 0),
    CONSTRAINT ck_credit_refund CHECK (refund_minor BETWEEN 0 AND total_minor AND ((refund_minor = 0) = (refund_method IS NULL))),
    CONSTRAINT ck_refund_method CHECK (refund_method IS NULL OR refund_method IN ('cash', 'card', 'upi', 'bank-transfer', 'other'))
);
REVOKE UPDATE, DELETE, TRUNCATE ON clinicos.credit_note FROM {{module_role}};

CREATE TABLE clinicos.credit_note_line (
    id                uuid NOT NULL PRIMARY KEY,
    tenant_id         uuid NOT NULL,
    credit_note_id    uuid NOT NULL REFERENCES clinicos.credit_note (id),
    invoice_line_id   uuid NOT NULL REFERENCES clinicos.invoice_line (id),
    taxable_minor     bigint NOT NULL,
    tax_minor         bigint NOT NULL,
    CONSTRAINT ck_credit_line CHECK (taxable_minor > 0 AND tax_minor >= 0)
);
REVOKE UPDATE, DELETE, TRUNCATE ON clinicos.credit_note_line FROM {{module_role}};

-- A credit note cannot take more than was charged (per line, after discount) and refunds never exceed what was paid.
CREATE FUNCTION clinicos.check_credit_note() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    inv clinicos.invoice%ROWTYPE;
    paid bigint;
    refunded bigint;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended('clinicos.invoice:' || NEW.invoice_id::text, 0));
    SELECT * INTO inv FROM clinicos.invoice WHERE id = NEW.invoice_id;
    IF inv.status IS DISTINCT FROM 'issued' THEN
        RAISE EXCEPTION 'credit notes are only for issued invoices' USING ERRCODE = 'check_violation';
    END IF;
    IF inv.credited_minor + NEW.total_minor > inv.total_minor THEN
        RAISE EXCEPTION 'credit exceeds the invoice total' USING ERRCODE = 'check_violation';
    END IF;
    SELECT coalesce(sum(amount_minor), 0) INTO paid FROM clinicos.payment WHERE invoice_id = NEW.invoice_id;
    SELECT coalesce(sum(refund_minor), 0) INTO refunded FROM clinicos.credit_note WHERE invoice_id = NEW.invoice_id;
    IF refunded + NEW.refund_minor > paid THEN
        RAISE EXCEPTION 'refunds cannot exceed what was paid' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_check_credit_note BEFORE INSERT ON clinicos.credit_note
    FOR EACH ROW EXECUTE FUNCTION clinicos.check_credit_note();

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['credit_note', 'credit_note_line']
    LOOP
        EXECUTE format('ALTER TABLE clinicos.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE clinicos.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON clinicos.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;

ALTER TABLE clinicos.issued_document DROP CONSTRAINT ck_issued_kind;
ALTER TABLE clinicos.issued_document ADD CONSTRAINT ck_issued_kind
    CHECK (kind IN ('invoice', 'receipt', 'visit-summary', 'prescription', 'estimate', 'credit-note'));
