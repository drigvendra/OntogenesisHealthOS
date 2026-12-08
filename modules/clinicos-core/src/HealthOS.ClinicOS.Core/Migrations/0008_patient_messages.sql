-- Patient reminders (appointments, recalls). Messages are queued per subject (one per appointment or recall) and dispatched
-- through a configured provider; without one they are recorded as not sent. Sending needs the patient's communication consent.

CREATE TABLE clinicos.message_template (
    id           uuid NOT NULL PRIMARY KEY,
    tenant_id    uuid NOT NULL,
    kind         varchar(32) NOT NULL,
    language     varchar(5) NOT NULL,
    body         varchar(600) NOT NULL,
    updated_at   timestamptz NOT NULL,
    updated_by   uuid NOT NULL,
    CONSTRAINT ux_message_template UNIQUE (tenant_id, kind, language),
    CONSTRAINT ck_template_kind CHECK (kind IN ('appointment-reminder', 'recall-reminder')),
    CONSTRAINT ck_template_language CHECK (language IN ('en', 'hi'))
);
REVOKE DELETE, TRUNCATE ON clinicos.message_template FROM {{module_role}};

CREATE TABLE clinicos.patient_message (
    id                    uuid NOT NULL PRIMARY KEY,
    tenant_id             uuid NOT NULL,
    patient_id            uuid NOT NULL REFERENCES clinicos.patient (id),
    kind                  varchar(32) NOT NULL,
    subject_id            uuid NOT NULL,
    scheduled_for         timestamptz NOT NULL,
    event_at              timestamptz NOT NULL,
    status                varchar(16) NOT NULL,
    status_reason         varchar(300) NULL,
    channel               varchar(16) NULL,
    recipient             varchar(32) NULL,
    body                  varchar(1000) NULL,
    provider              varchar(64) NULL,
    provider_message_id   varchar(128) NULL,
    attempts              integer NOT NULL DEFAULT 0,
    created_at            timestamptz NOT NULL,
    processed_at          timestamptz NULL,
    CONSTRAINT ux_message_subject UNIQUE (tenant_id, kind, subject_id),
    CONSTRAINT ck_message_kind CHECK (kind IN ('appointment-reminder', 'recall-reminder')),
    CONSTRAINT ck_message_status CHECK (status IN ('queued', 'sent', 'failed', 'not-sent', 'skipped', 'cancelled')),
    CONSTRAINT ck_message_processed CHECK ((status = 'queued') = (processed_at IS NULL))
);
CREATE INDEX ix_message_due ON clinicos.patient_message (tenant_id, status, scheduled_for);
CREATE INDEX ix_message_patient ON clinicos.patient_message (tenant_id, patient_id, created_at DESC);
REVOKE DELETE, TRUNCATE ON clinicos.patient_message FROM {{module_role}};

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['message_template', 'patient_message']
    LOOP
        EXECUTE format('ALTER TABLE clinicos.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE clinicos.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON clinicos.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
