-- In-app notifications. A notification is visible only to its recipient; anyone in the tenant may send one.
CREATE TABLE core_notifications.notification (
    id                  uuid NOT NULL,
    tenant_id           uuid NOT NULL,
    recipient_user_id   uuid NOT NULL,
    category            varchar(64) NOT NULL,
    title               varchar(200) NOT NULL,
    link                varchar(400) NULL,
    created_at          timestamptz NOT NULL,
    read_at             timestamptz NULL,
    PRIMARY KEY (id),
    CONSTRAINT ux_notification_tenant_id UNIQUE (tenant_id, id)
);
CREATE INDEX ix_notification_recipient ON core_notifications.notification (tenant_id, recipient_user_id, created_at DESC);
REVOKE DELETE, TRUNCATE ON core_notifications.notification FROM {{module_role}};

ALTER TABLE core_notifications.notification ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_notifications.notification FORCE ROW LEVEL SECURITY;
CREATE POLICY send_in_tenant ON core_notifications.notification FOR INSERT
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
CREATE POLICY own_read ON core_notifications.notification FOR SELECT
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid
           AND recipient_user_id = NULLIF(current_setting('app.user_id', true), '')::uuid);
CREATE POLICY own_mark_read ON core_notifications.notification FOR UPDATE
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid
           AND recipient_user_id = NULLIF(current_setting('app.user_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid
                AND recipient_user_id = NULLIF(current_setting('app.user_id', true), '')::uuid);

-- Emails waiting to be sent. Holds only an address, a subject and a link (no record content), so the
-- platform-scoped dispatcher may process all tenants' rows.
CREATE TABLE core_notifications.email_outbox (
    id                  uuid NOT NULL,
    tenant_id           uuid NOT NULL,
    to_address          varchar(320) NOT NULL,
    subject             varchar(200) NOT NULL,
    link                varchar(400) NULL,
    status              varchar(16) NOT NULL,
    attempts            integer NOT NULL DEFAULT 0,
    next_attempt_at     timestamptz NOT NULL,
    last_error          varchar(500) NULL,
    created_at          timestamptz NOT NULL,
    sent_at             timestamptz NULL,
    PRIMARY KEY (id),
    CONSTRAINT ck_email_status CHECK (status IN ('pending', 'sent', 'failed'))
);
CREATE INDEX ix_email_outbox_pending ON core_notifications.email_outbox (next_attempt_at) WHERE status = 'pending';
REVOKE DELETE, TRUNCATE ON core_notifications.email_outbox FROM {{module_role}};

ALTER TABLE core_notifications.email_outbox ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_notifications.email_outbox FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_or_platform ON core_notifications.email_outbox
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid
           OR current_setting('app.platform', true) = 'on')
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid
                OR current_setting('app.platform', true) = 'on');
