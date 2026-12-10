-- Patient feedback after a visit: a personal link (random token) answered once with one to five stars and an optional comment.
CREATE TABLE clinicos.feedback_request (
    id               uuid NOT NULL PRIMARY KEY,
    tenant_id        uuid NOT NULL,
    token            varchar(40) NOT NULL,
    patient_id       uuid NOT NULL REFERENCES clinicos.patient (id),
    practitioner_id  uuid NULL REFERENCES clinicos.practitioner (id),
    created_at       timestamptz NOT NULL,
    created_by       uuid NOT NULL,
    rating           smallint NULL,
    comment          varchar(500) NULL,
    responded_at     timestamptz NULL,
    CONSTRAINT uq_feedback_token UNIQUE (token),
    CONSTRAINT ck_feedback_rating CHECK (rating IS NULL OR rating BETWEEN 1 AND 5),
    CONSTRAINT ck_feedback_answer CHECK ((rating IS NULL) = (responded_at IS NULL))
);

CREATE INDEX ix_feedback_responded ON clinicos.feedback_request (tenant_id, responded_at);

ALTER TABLE clinicos.feedback_request ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.feedback_request FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.feedback_request
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
