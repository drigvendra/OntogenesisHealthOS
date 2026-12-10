-- Indexes found by the speed test with two years of a busy clinic's records (VolumeApiTests): the invoice list and the
-- outstanding-dues figures add up payments and credit notes per invoice, and a patient's record lists their invoices and
-- appointments. Without these, each of those lookups read the whole table.
CREATE INDEX ix_payment_invoice ON clinicos.payment (tenant_id, invoice_id);
CREATE INDEX ix_payment_received ON clinicos.payment (tenant_id, received_at);
CREATE INDEX ix_credit_note_invoice ON clinicos.credit_note (tenant_id, invoice_id);
CREATE INDEX ix_invoice_created ON clinicos.invoice (tenant_id, created_at DESC);
CREATE INDEX ix_invoice_patient ON clinicos.invoice (tenant_id, patient_id);
CREATE INDEX ix_invoice_status ON clinicos.invoice (tenant_id, status, created_at DESC);
CREATE INDEX ix_appointment_patient ON clinicos.appointment (tenant_id, patient_id, starts_at DESC);
