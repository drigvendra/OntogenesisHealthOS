-- Stock keeping (items and every movement), clinic expenses and the daily cash closing.
CREATE TABLE clinicos.stock_item (
    id             uuid NOT NULL PRIMARY KEY,
    tenant_id      uuid NOT NULL,
    name           varchar(120) NOT NULL,
    category       varchar(20) NOT NULL,
    unit           varchar(20) NOT NULL,
    sku            varchar(40) NULL,
    quantity       integer NOT NULL,
    reorder_level  integer NOT NULL,
    cost_minor     bigint NULL,
    active         boolean NOT NULL,
    created_at     timestamptz NOT NULL,
    updated_at     timestamptz NOT NULL,
    CONSTRAINT ck_stock_quantity CHECK (quantity >= 0 AND reorder_level >= 0),
    CONSTRAINT ck_stock_category CHECK (category IN ('consumable', 'medicine', 'frame', 'lens', 'equipment', 'other'))
);

CREATE TABLE clinicos.stock_movement (
    id              uuid NOT NULL PRIMARY KEY,
    tenant_id       uuid NOT NULL,
    item_id         uuid NOT NULL REFERENCES clinicos.stock_item (id),
    kind            varchar(10) NOT NULL,
    quantity        integer NOT NULL,
    quantity_after  integer NOT NULL,
    note            varchar(200) NULL,
    created_at      timestamptz NOT NULL,
    created_by      uuid NOT NULL,
    CONSTRAINT ck_stock_movement_kind CHECK (kind IN ('received', 'used', 'counted')),
    CONSTRAINT ck_stock_movement_after CHECK (quantity_after >= 0)
);

CREATE INDEX ix_stock_movement_item ON clinicos.stock_movement (item_id, created_at);

CREATE TABLE clinicos.expense (
    id            uuid NOT NULL PRIMARY KEY,
    tenant_id     uuid NOT NULL,
    spent_on      date NOT NULL,
    category      varchar(20) NOT NULL,
    description   varchar(200) NOT NULL,
    amount_minor  bigint NOT NULL,
    currency      char(3) NOT NULL,
    method        varchar(20) NOT NULL,
    paid_to       varchar(100) NULL,
    created_at    timestamptz NOT NULL,
    created_by    uuid NOT NULL,
    voided_at     timestamptz NULL,
    voided_by     uuid NULL,
    void_reason   varchar(200) NULL,
    CONSTRAINT ck_expense_amount CHECK (amount_minor > 0)
);

CREATE INDEX ix_expense_day ON clinicos.expense (tenant_id, spent_on);

CREATE TABLE clinicos.day_closing (
    id                    uuid NOT NULL PRIMARY KEY,
    tenant_id             uuid NOT NULL,
    day                   date NOT NULL,
    currency              char(3) NOT NULL,
    collected_minor       bigint NOT NULL,
    cash_collected_minor  bigint NOT NULL,
    cash_expenses_minor   bigint NOT NULL,
    expected_cash_minor   bigint NOT NULL,
    counted_cash_minor    bigint NOT NULL,
    note                  varchar(300) NULL,
    closed_at             timestamptz NOT NULL,
    closed_by             uuid NOT NULL,
    CONSTRAINT uq_day_closing UNIQUE (tenant_id, day)
);

-- A closing is a record: it is never changed or removed.
CREATE FUNCTION clinicos.day_closing_is_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'A day closing cannot be changed or removed';
END;
$$;
CREATE TRIGGER trg_day_closing_final BEFORE UPDATE OR DELETE ON clinicos.day_closing FOR EACH ROW EXECUTE FUNCTION clinicos.day_closing_is_final();

ALTER TABLE clinicos.stock_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.stock_item FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.stock_item
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE clinicos.stock_movement ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.stock_movement FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.stock_movement
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE clinicos.expense ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.expense FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.expense
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE clinicos.day_closing ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.day_closing FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.day_closing
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
