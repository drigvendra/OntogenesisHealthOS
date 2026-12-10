-- Staged payments: a schedule of due dates and amounts for an issued invoice. Payments stay on the invoice; the schedule only
-- says when each part is expected.
CREATE TABLE clinicos.invoice_instalment (
    id            uuid NOT NULL PRIMARY KEY,
    tenant_id     uuid NOT NULL,
    invoice_id    uuid NOT NULL REFERENCES clinicos.invoice (id),
    position      integer NOT NULL,
    due_on        date NOT NULL,
    amount_minor  bigint NOT NULL,
    label         varchar(60) NULL,
    created_at    timestamptz NOT NULL,
    created_by    uuid NOT NULL,
    CONSTRAINT ck_instalment_amount CHECK (amount_minor > 0),
    CONSTRAINT uq_instalment_position UNIQUE (invoice_id, position)
);

CREATE INDEX ix_instalment_due ON clinicos.invoice_instalment (tenant_id, due_on);

ALTER TABLE clinicos.invoice_instalment ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.invoice_instalment FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.invoice_instalment
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
