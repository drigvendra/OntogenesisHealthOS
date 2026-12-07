-- Invoice lines keep the order in which they were entered (identifiers created in the same millisecond are not ordered).
ALTER TABLE clinicos.invoice_line ADD COLUMN position integer NOT NULL DEFAULT 0;
CREATE INDEX ix_invoice_line_order ON clinicos.invoice_line (tenant_id, invoice_id, position);
