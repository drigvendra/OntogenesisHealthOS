-- Subscriptions: what each organization has chosen (plan, add-on modules, monthly or yearly) and the invoices HealthOS
-- issues to it. Paying an invoice extends the organization's licences (core_licensing, through its contract) to the end
-- of the paid period plus grace days. Commercial records: never deleted; a paid invoice never changes.

CREATE TABLE core_subscriptions.subscription (
    id                    uuid NOT NULL PRIMARY KEY,
    tenant_id             uuid NOT NULL,
    plan_code             varchar(64) NOT NULL,
    period                varchar(10) NOT NULL,
    status                varchar(10) NOT NULL DEFAULT 'active',
    current_period_start  timestamptz NOT NULL,
    current_period_end    timestamptz NOT NULL,
    cancel_at_period_end  boolean NOT NULL DEFAULT false,
    next_plan_code        varchar(64) NULL,
    next_period           varchar(10) NULL,
    created_at            timestamptz NOT NULL,
    created_by            uuid NULL,
    updated_at            timestamptz NOT NULL,
    updated_by            uuid NULL,
    CONSTRAINT ck_subscription_period CHECK (period IN ('monthly', 'yearly')),
    CONSTRAINT ck_subscription_next_period CHECK (next_period IS NULL OR next_period IN ('monthly', 'yearly')),
    CONSTRAINT ck_subscription_status CHECK (status IN ('active', 'ended')),
    CONSTRAINT ck_subscription_window CHECK (current_period_end > current_period_start)
);
CREATE UNIQUE INDEX ux_subscription_tenant ON core_subscriptions.subscription (tenant_id);

CREATE TABLE core_subscriptions.subscription_item (
    id                 uuid NOT NULL PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    subscription_id    uuid NOT NULL REFERENCES core_subscriptions.subscription (id),
    feature            varchar(128) NOT NULL CHECK (feature ~ '^[A-Z][A-Z0-9_]{1,31}:[a-z][a-z0-9.-]{0,95}$'),
    added_at           timestamptz NOT NULL,
    added_by           uuid NULL,
    remove_at_renewal  boolean NOT NULL DEFAULT false,
    ended_at           timestamptz NULL
);
CREATE UNIQUE INDEX ux_subscription_item_active ON core_subscriptions.subscription_item (subscription_id, feature) WHERE ended_at IS NULL;
CREATE INDEX ix_subscription_item_tenant ON core_subscriptions.subscription_item (tenant_id);

CREATE TABLE core_subscriptions.subscription_invoice (
    id                 uuid NOT NULL PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    subscription_id    uuid NOT NULL REFERENCES core_subscriptions.subscription (id),
    number             varchar(32) NOT NULL,
    kind               varchar(10) NOT NULL,
    period_start       timestamptz NOT NULL,
    period_end         timestamptz NOT NULL,
    issued_at          timestamptz NOT NULL,
    due_at             timestamptz NOT NULL,
    currency           char(3) NOT NULL,
    quote              jsonb NOT NULL,
    subtotal_minor     bigint NOT NULL CHECK (subtotal_minor >= 0),
    tax_minor          bigint NOT NULL CHECK (tax_minor >= 0),
    total_minor        bigint NOT NULL,
    features           text[] NOT NULL,
    status             varchar(8) NOT NULL DEFAULT 'open',
    paid_at            timestamptz NULL,
    paid_by            uuid NULL,
    payment_method     varchar(32) NULL,
    payment_reference  varchar(64) NULL,
    CONSTRAINT ck_invoice_kind CHECK (kind IN ('new', 'change', 'renewal')),
    CONSTRAINT ck_invoice_status CHECK (status IN ('open', 'paid', 'void')),
    CONSTRAINT ck_invoice_total CHECK (total_minor = subtotal_minor + tax_minor),
    CONSTRAINT ck_invoice_window CHECK (period_end > period_start),
    CONSTRAINT ck_invoice_paid CHECK ((status = 'paid') = (paid_at IS NOT NULL AND payment_method IS NOT NULL))
);
CREATE UNIQUE INDEX ux_subscription_invoice_number ON core_subscriptions.subscription_invoice (tenant_id, number);
CREATE INDEX ix_subscription_invoice_open ON core_subscriptions.subscription_invoice (tenant_id) WHERE status = 'open';

-- A paid or void invoice is final; an open one may only become paid or void.
CREATE FUNCTION core_subscriptions.invoice_guard() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF OLD.status <> 'open' THEN
        RAISE EXCEPTION 'A paid or void invoice does not change.' USING ERRCODE = 'check_violation';
    END IF;
    IF (NEW.id, NEW.tenant_id, NEW.subscription_id, NEW.number, NEW.kind, NEW.period_start, NEW.period_end, NEW.issued_at, NEW.currency,
        NEW.quote, NEW.subtotal_minor, NEW.tax_minor, NEW.total_minor, NEW.features)
       IS DISTINCT FROM (OLD.id, OLD.tenant_id, OLD.subscription_id, OLD.number, OLD.kind, OLD.period_start, OLD.period_end, OLD.issued_at, OLD.currency,
        OLD.quote, OLD.subtotal_minor, OLD.tax_minor, OLD.total_minor, OLD.features) THEN
        RAISE EXCEPTION 'An issued invoice keeps its amounts; void it and issue a new one.' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER tr_subscription_invoice_guard BEFORE UPDATE ON core_subscriptions.subscription_invoice
    FOR EACH ROW EXECUTE FUNCTION core_subscriptions.invoice_guard();

REVOKE DELETE, TRUNCATE ON core_subscriptions.subscription, core_subscriptions.subscription_item, core_subscriptions.subscription_invoice FROM {{module_role}};

-- Each organization sees only its own rows; the platform overview reads across organizations in platform scope.
ALTER TABLE core_subscriptions.subscription ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_subscriptions.subscription FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_or_platform ON core_subscriptions.subscription
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid OR current_setting('app.platform', true) = 'on')
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE core_subscriptions.subscription_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_subscriptions.subscription_item FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_or_platform ON core_subscriptions.subscription_item
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid OR current_setting('app.platform', true) = 'on')
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE core_subscriptions.subscription_invoice ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_subscriptions.subscription_invoice FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_or_platform ON core_subscriptions.subscription_invoice
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid OR current_setting('app.platform', true) = 'on')
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
