-- ClinicOS: patients, consent, practitioners, appointments, encounters, clinical notes, follow-ups, billing.
-- Synthetic data only in development. Clinical and financial records are never deleted; every table is
-- tenant-isolated by row-level security. Integrity rules that must hold even outside the application are
-- enforced here (checks and triggers).

CREATE TABLE clinicos.patient (
    id                          uuid NOT NULL PRIMARY KEY,
    tenant_id                   uuid NOT NULL,
    mrn                         varchar(20) NOT NULL,
    given_name                  varchar(100) NOT NULL,
    family_name                 varchar(100) NOT NULL,
    date_of_birth               date NOT NULL,
    sex                         varchar(16) NOT NULL,
    phone                       varchar(32) NULL,
    email                       varchar(200) NULL,
    duplicate_override_reason   varchar(500) NULL,
    created_at                  timestamptz NOT NULL,
    created_by                  uuid NOT NULL,
    updated_at                  timestamptz NOT NULL,
    updated_by                  uuid NOT NULL,
    CONSTRAINT ux_patient_mrn UNIQUE (tenant_id, mrn),
    CONSTRAINT ck_patient_sex CHECK (sex IN ('female', 'male', 'other', 'unknown')),
    CONSTRAINT ck_patient_dob CHECK (date_of_birth >= DATE '1900-01-01')
);
CREATE INDEX ix_patient_name_dob ON clinicos.patient (tenant_id, lower(family_name), date_of_birth);
REVOKE DELETE, TRUNCATE ON clinicos.patient FROM {{module_role}};

CREATE TABLE clinicos.consent (
    id             uuid NOT NULL PRIMARY KEY,
    tenant_id      uuid NOT NULL,
    patient_id     uuid NOT NULL REFERENCES clinicos.patient (id),
    kind           varchar(32) NOT NULL,
    status         varchar(16) NOT NULL,
    granted_at     timestamptz NOT NULL,
    granted_by     uuid NOT NULL,
    withdrawn_at   timestamptz NULL,
    withdrawn_by   uuid NULL,
    note           varchar(500) NULL,
    CONSTRAINT ck_consent_kind CHECK (kind IN ('treatment', 'data-processing', 'communication')),
    CONSTRAINT ck_consent_status CHECK (
        (status = 'granted' AND withdrawn_at IS NULL AND withdrawn_by IS NULL)
        OR (status = 'withdrawn' AND withdrawn_at IS NOT NULL AND withdrawn_by IS NOT NULL))
);
CREATE UNIQUE INDEX ux_consent_active ON clinicos.consent (tenant_id, patient_id, kind) WHERE status = 'granted';
REVOKE DELETE, TRUNCATE ON clinicos.consent FROM {{module_role}};

CREATE TABLE clinicos.practitioner (
    id                    uuid NOT NULL PRIMARY KEY,
    tenant_id             uuid NOT NULL,
    user_id               uuid NOT NULL,
    display_name          varchar(200) NOT NULL,
    specialty             varchar(100) NOT NULL,
    registration_number   varchar(50) NULL,
    active                boolean NOT NULL DEFAULT true,
    created_at            timestamptz NOT NULL,
    CONSTRAINT ux_practitioner_user UNIQUE (tenant_id, user_id)
);
REVOKE DELETE, TRUNCATE ON clinicos.practitioner FROM {{module_role}};

CREATE TABLE clinicos.appointment (
    id                 uuid NOT NULL PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    patient_id         uuid NOT NULL REFERENCES clinicos.patient (id),
    practitioner_id    uuid NOT NULL REFERENCES clinicos.practitioner (id),
    starts_at          timestamptz NOT NULL,
    ends_at            timestamptz NOT NULL,
    reason             varchar(500) NULL,
    status             varchar(16) NOT NULL,
    status_reason      varchar(500) NULL,
    checked_in_at      timestamptz NULL,
    created_at         timestamptz NOT NULL,
    created_by         uuid NOT NULL,
    updated_at         timestamptz NOT NULL,
    CONSTRAINT ck_appointment_times CHECK (ends_at > starts_at AND ends_at - starts_at <= interval '8 hours'),
    CONSTRAINT ck_appointment_status CHECK (status IN ('booked', 'checked-in', 'completed', 'cancelled', 'no-show'))
);
CREATE INDEX ix_appointment_practitioner ON clinicos.appointment (tenant_id, practitioner_id, starts_at);
CREATE INDEX ix_appointment_day ON clinicos.appointment (tenant_id, starts_at);
REVOKE DELETE, TRUNCATE ON clinicos.appointment FROM {{module_role}};

-- No double booking: a practitioner's active appointments may not overlap. The advisory lock serialises
-- concurrent bookings for the same practitioner so the check cannot race.
CREATE FUNCTION clinicos.prevent_double_booking() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF NEW.status IN ('booked', 'checked-in') THEN
        PERFORM pg_advisory_xact_lock(hashtextextended('clinicos.practitioner:' || NEW.practitioner_id::text, 0));
        IF EXISTS (
            SELECT 1 FROM clinicos.appointment a
             WHERE a.practitioner_id = NEW.practitioner_id AND a.id <> NEW.id AND a.status IN ('booked', 'checked-in')
               AND tstzrange(a.starts_at, a.ends_at) && tstzrange(NEW.starts_at, NEW.ends_at)) THEN
            RAISE EXCEPTION 'the practitioner already has an appointment at this time' USING ERRCODE = 'exclusion_violation';
        END IF;
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_prevent_double_booking BEFORE INSERT OR UPDATE ON clinicos.appointment
    FOR EACH ROW EXECUTE FUNCTION clinicos.prevent_double_booking();

CREATE TABLE clinicos.encounter (
    id                uuid NOT NULL PRIMARY KEY,
    tenant_id         uuid NOT NULL,
    patient_id        uuid NOT NULL REFERENCES clinicos.patient (id),
    appointment_id    uuid NULL REFERENCES clinicos.appointment (id),
    practitioner_id   uuid NOT NULL REFERENCES clinicos.practitioner (id),
    started_at        timestamptz NOT NULL,
    started_by        uuid NOT NULL,
    status            varchar(16) NOT NULL,
    closed_at         timestamptz NULL,
    closed_by         uuid NULL,
    CONSTRAINT ux_encounter_appointment UNIQUE (tenant_id, appointment_id),
    CONSTRAINT ck_encounter_status CHECK ((status = 'open' AND closed_at IS NULL) OR (status = 'closed' AND closed_at IS NOT NULL AND closed_by IS NOT NULL))
);
CREATE INDEX ix_encounter_patient ON clinicos.encounter (tenant_id, patient_id, started_at DESC);
REVOKE DELETE, TRUNCATE ON clinicos.encounter FROM {{module_role}};

CREATE TABLE clinicos.clinical_note (
    id                   uuid NOT NULL PRIMARY KEY,
    tenant_id            uuid NOT NULL,
    encounter_id         uuid NOT NULL REFERENCES clinicos.encounter (id),
    patient_id           uuid NOT NULL REFERENCES clinicos.patient (id),
    version              integer NOT NULL,
    amends_note_id       uuid NULL REFERENCES clinicos.clinical_note (id),
    amendment_reason     varchar(1000) NULL,
    subjective           text NOT NULL DEFAULT '',
    objective            text NOT NULL DEFAULT '',
    assessment           text NOT NULL DEFAULT '',
    plan                 text NOT NULL DEFAULT '',
    status               varchar(16) NOT NULL,
    author_user_id       uuid NOT NULL,
    created_at           timestamptz NOT NULL,
    updated_at           timestamptz NOT NULL,
    signed_at            timestamptz NULL,
    signed_by            uuid NULL,
    signature_meaning    varchar(200) NULL,
    content_sha256       char(64) NULL,
    signature_sha256     char(64) NULL,
    CONSTRAINT ux_note_version UNIQUE (tenant_id, encounter_id, version),
    CONSTRAINT ck_note_status CHECK (status IN ('draft', 'signed')),
    CONSTRAINT ck_note_size CHECK (length(subjective) + length(objective) + length(assessment) + length(plan) <= 100000),
    CONSTRAINT ck_note_signed CHECK (status = 'draft'
        OR (signed_at IS NOT NULL AND signed_by IS NOT NULL AND signature_meaning IS NOT NULL AND content_sha256 IS NOT NULL AND signature_sha256 IS NOT NULL)),
    CONSTRAINT ck_amendment_reason CHECK (amends_note_id IS NULL OR amendment_reason IS NOT NULL)
);
CREATE UNIQUE INDEX ux_one_draft_per_encounter ON clinicos.clinical_note (tenant_id, encounter_id) WHERE status = 'draft';
REVOKE DELETE, TRUNCATE ON clinicos.clinical_note FROM {{module_role}};

-- A signed note is final: corrections are new, signed amendments that reference it.
CREATE FUNCTION clinicos.protect_signed_note() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.status = 'signed' THEN
        RAISE EXCEPTION 'signed clinical notes are final; write an amendment instead' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_signed_note BEFORE UPDATE ON clinicos.clinical_note
    FOR EACH ROW EXECUTE FUNCTION clinicos.protect_signed_note();

CREATE TABLE clinicos.follow_up (
    id              uuid NOT NULL PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    patient_id      uuid NOT NULL REFERENCES clinicos.patient (id),
    encounter_id    uuid NULL REFERENCES clinicos.encounter (id),
    description     varchar(1000) NOT NULL,
    due_on          date NOT NULL,
    assigned_to     uuid NULL,
    status          varchar(16) NOT NULL,
    created_at      timestamptz NOT NULL,
    created_by      uuid NOT NULL,
    completed_at    timestamptz NULL,
    completed_by    uuid NULL,
    outcome         varchar(1000) NULL,
    CONSTRAINT ck_follow_up_status CHECK (
        (status = 'open' AND completed_at IS NULL)
        OR (status IN ('done', 'cancelled') AND completed_at IS NOT NULL AND completed_by IS NOT NULL AND outcome IS NOT NULL))
);
CREATE INDEX ix_follow_up_open ON clinicos.follow_up (tenant_id, status, due_on);
REVOKE DELETE, TRUNCATE ON clinicos.follow_up FROM {{module_role}};

CREATE TABLE clinicos.invoice (
    id              uuid NOT NULL PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    number          varchar(20) NOT NULL,
    patient_id      uuid NOT NULL REFERENCES clinicos.patient (id),
    encounter_id    uuid NULL REFERENCES clinicos.encounter (id),
    currency        char(3) NOT NULL,
    status          varchar(16) NOT NULL,
    total_minor     bigint NOT NULL DEFAULT 0,
    created_at      timestamptz NOT NULL,
    created_by      uuid NOT NULL,
    issued_at       timestamptz NULL,
    issued_by       uuid NULL,
    voided_at       timestamptz NULL,
    voided_by       uuid NULL,
    void_reason     varchar(500) NULL,
    CONSTRAINT ux_invoice_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_invoice_status CHECK (status IN ('draft', 'issued', 'void')),
    CONSTRAINT ck_invoice_total CHECK (total_minor >= 0),
    CONSTRAINT ck_invoice_issued CHECK (status <> 'issued' OR (issued_at IS NOT NULL AND issued_by IS NOT NULL)),
    CONSTRAINT ck_invoice_void CHECK (status <> 'void' OR (voided_at IS NOT NULL AND voided_by IS NOT NULL AND void_reason IS NOT NULL))
);
REVOKE DELETE, TRUNCATE ON clinicos.invoice FROM {{module_role}};

CREATE TABLE clinicos.invoice_line (
    id                 uuid NOT NULL PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    invoice_id         uuid NOT NULL REFERENCES clinicos.invoice (id),
    description        varchar(200) NOT NULL,
    quantity           integer NOT NULL,
    unit_price_minor   bigint NOT NULL,
    amount_minor       bigint NOT NULL,
    CONSTRAINT ck_line_quantity CHECK (quantity BETWEEN 1 AND 10000),
    CONSTRAINT ck_line_price CHECK (unit_price_minor BETWEEN 0 AND 100000000000),
    CONSTRAINT ck_line_amount CHECK (amount_minor = quantity * unit_price_minor)
);
REVOKE UPDATE, DELETE, TRUNCATE ON clinicos.invoice_line FROM {{module_role}};

CREATE TABLE clinicos.payment (
    id               uuid NOT NULL PRIMARY KEY,
    tenant_id        uuid NOT NULL,
    invoice_id       uuid NOT NULL REFERENCES clinicos.invoice (id),
    receipt_number   varchar(20) NOT NULL,
    amount_minor     bigint NOT NULL,
    method           varchar(16) NOT NULL,
    reference        varchar(100) NULL,
    received_at      timestamptz NOT NULL,
    received_by      uuid NOT NULL,
    CONSTRAINT ux_receipt_number UNIQUE (tenant_id, receipt_number),
    CONSTRAINT ck_payment_amount CHECK (amount_minor > 0),
    CONSTRAINT ck_payment_method CHECK (method IN ('cash', 'card', 'upi', 'bank-transfer', 'other'))
);
-- Payments are an append-only ledger.
REVOKE UPDATE, DELETE, TRUNCATE ON clinicos.payment FROM {{module_role}};

-- Billing integrity: lines only on drafts; an issued invoice's total equals its lines and never changes;
-- payments only on issued invoices and never more than the balance.
CREATE FUNCTION clinicos.check_invoice_line() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF (SELECT status FROM clinicos.invoice WHERE id = NEW.invoice_id) IS DISTINCT FROM 'draft' THEN
        RAISE EXCEPTION 'lines can only be added to a draft invoice' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_check_invoice_line BEFORE INSERT ON clinicos.invoice_line
    FOR EACH ROW EXECUTE FUNCTION clinicos.check_invoice_line();

CREATE FUNCTION clinicos.protect_invoice() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    line_total bigint;
BEGIN
    IF OLD.status = 'void' THEN
        RAISE EXCEPTION 'void invoices are final' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'issued' AND (NEW.status <> 'void' OR NEW.total_minor <> OLD.total_minor OR NEW.patient_id <> OLD.patient_id
        OR NEW.currency <> OLD.currency OR NEW.number <> OLD.number OR NEW.issued_at IS DISTINCT FROM OLD.issued_at) THEN
        RAISE EXCEPTION 'issued invoices can only be voided' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'issued' AND NEW.status = 'void' AND EXISTS (SELECT 1 FROM clinicos.payment WHERE invoice_id = OLD.id) THEN
        RAISE EXCEPTION 'an invoice with payments cannot be voided' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'draft' AND NEW.status = 'issued' THEN
        SELECT coalesce(sum(amount_minor), 0) INTO line_total FROM clinicos.invoice_line WHERE invoice_id = NEW.id;
        IF line_total = 0 OR line_total <> NEW.total_minor THEN
            RAISE EXCEPTION 'an issued invoice must have lines and its total must equal them' USING ERRCODE = 'check_violation';
        END IF;
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_invoice BEFORE UPDATE ON clinicos.invoice
    FOR EACH ROW EXECUTE FUNCTION clinicos.protect_invoice();

CREATE FUNCTION clinicos.check_payment() RETURNS trigger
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
    IF paid + NEW.amount_minor > inv.total_minor THEN
        RAISE EXCEPTION 'payment exceeds the outstanding balance' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_check_payment BEFORE INSERT ON clinicos.payment
    FOR EACH ROW EXECUTE FUNCTION clinicos.check_payment();

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['patient', 'consent', 'practitioner', 'appointment', 'encounter', 'clinical_note', 'follow_up', 'invoice', 'invoice_line', 'payment']
    LOOP
        EXECUTE format('ALTER TABLE clinicos.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE clinicos.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON clinicos.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
