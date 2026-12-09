-- Online booking requests from the clinic's public booking page: a person asks for a free slot; the front desk confirms (which
-- books the appointment for a registered patient) or declines with a reason. Requests are never deleted.
CREATE TABLE clinicos.booking_request (
    id                uuid NOT NULL PRIMARY KEY,
    tenant_id         uuid NOT NULL,
    reference         varchar(12) NOT NULL,
    practitioner_id   uuid NOT NULL REFERENCES clinicos.practitioner (id),
    starts_at         timestamptz NOT NULL,
    minutes           integer NOT NULL,
    name              varchar(100) NOT NULL,
    phone             varchar(20) NOT NULL,
    reason            varchar(200) NULL,
    status            varchar(10) NOT NULL DEFAULT 'pending',
    created_at        timestamptz NOT NULL,
    decided_at        timestamptz NULL,
    decided_by        uuid NULL,
    decline_reason    varchar(300) NULL,
    patient_id        uuid NULL REFERENCES clinicos.patient (id),
    appointment_id    uuid NULL REFERENCES clinicos.appointment (id),
    CONSTRAINT ux_booking_reference UNIQUE (tenant_id, reference),
    CONSTRAINT ck_booking_status CHECK (status IN ('pending', 'confirmed', 'declined')),
    CONSTRAINT ck_booking_minutes CHECK (minutes BETWEEN 5 AND 240),
    CONSTRAINT ck_booking_decided CHECK ((status = 'pending') = (decided_at IS NULL)),
    CONSTRAINT ck_booking_confirmed CHECK ((status = 'confirmed') = (appointment_id IS NOT NULL))
);
CREATE INDEX ix_booking_pending ON clinicos.booking_request (tenant_id, status, starts_at);
CREATE INDEX ix_booking_phone ON clinicos.booking_request (tenant_id, phone, created_at);
REVOKE DELETE, TRUNCATE ON clinicos.booking_request FROM {{module_role}};

ALTER TABLE clinicos.booking_request ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.booking_request FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.booking_request
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
