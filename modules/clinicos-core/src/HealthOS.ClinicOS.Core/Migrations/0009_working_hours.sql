-- Practitioner working hours (weekly sessions in clinic local time; gaps between sessions are breaks) and time off.
-- Booking outside them is refused unless the booker confirms it (walk-ins, emergencies); that confirmation is audited.

CREATE TABLE clinicos.practitioner_session (
    id               uuid NOT NULL PRIMARY KEY,
    tenant_id        uuid NOT NULL,
    practitioner_id  uuid NOT NULL REFERENCES clinicos.practitioner (id),
    weekday          smallint NOT NULL,
    starts           time NOT NULL,
    ends             time NOT NULL,
    CONSTRAINT ck_session_weekday CHECK (weekday BETWEEN 1 AND 7),
    CONSTRAINT ck_session_times CHECK (ends > starts)
);
CREATE INDEX ix_session_practitioner ON clinicos.practitioner_session (tenant_id, practitioner_id, weekday);

CREATE TABLE clinicos.practitioner_time_off (
    id               uuid NOT NULL PRIMARY KEY,
    tenant_id        uuid NOT NULL,
    practitioner_id  uuid NOT NULL REFERENCES clinicos.practitioner (id),
    starts_on        date NOT NULL,
    ends_on          date NOT NULL,
    reason           varchar(200) NULL,
    created_at       timestamptz NOT NULL,
    created_by       uuid NOT NULL,
    CONSTRAINT ck_time_off_dates CHECK (ends_on >= starts_on)
);
CREATE INDEX ix_time_off_practitioner ON clinicos.practitioner_time_off (tenant_id, practitioner_id, starts_on);

-- Sessions of one practitioner on one weekday must not overlap.
CREATE FUNCTION clinicos.check_session_overlap() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF EXISTS (SELECT 1 FROM clinicos.practitioner_session s
               WHERE s.tenant_id = NEW.tenant_id AND s.practitioner_id = NEW.practitioner_id AND s.weekday = NEW.weekday
                 AND s.id <> NEW.id AND s.starts < NEW.ends AND NEW.starts < s.ends) THEN
        RAISE EXCEPTION 'working sessions overlap' USING ERRCODE = '23P01';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_session_overlap BEFORE INSERT OR UPDATE ON clinicos.practitioner_session
    FOR EACH ROW EXECUTE FUNCTION clinicos.check_session_overlap();

ALTER TABLE clinicos.appointment ADD COLUMN outside_hours_reason varchar(300) NULL;

DO $$
DECLARE
    t text;
BEGIN
    FOREACH t IN ARRAY ARRAY['practitioner_session', 'practitioner_time_off']
    LOOP
        EXECUTE format('ALTER TABLE clinicos.%I ENABLE ROW LEVEL SECURITY', t);
        EXECUTE format('ALTER TABLE clinicos.%I FORCE ROW LEVEL SECURITY', t);
        EXECUTE format($p$CREATE POLICY tenant_only ON clinicos.%I
            USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
            WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)$p$, t);
    END LOOP;
END
$$;
