-- Lines may be removed from a draft invoice (before it is issued); once issued, lines are fixed. Updates stay revoked.
GRANT DELETE ON clinicos.invoice_line TO {{module_role}};

CREATE OR REPLACE FUNCTION clinicos.check_invoice_line() RETURNS trigger
LANGUAGE plpgsql
AS $$
DECLARE
    parent uuid := COALESCE(NEW.invoice_id, OLD.invoice_id);
BEGIN
    IF (SELECT status FROM clinicos.invoice WHERE id = parent) IS DISTINCT FROM 'draft' THEN
        RAISE EXCEPTION 'lines can only be added to or removed from a draft invoice' USING ERRCODE = 'check_violation';
    END IF;
    IF TG_OP = 'DELETE' THEN
        RETURN OLD;
    END IF;
    RETURN NEW;
END
$$;
DROP TRIGGER trg_check_invoice_line ON clinicos.invoice_line;
CREATE TRIGGER trg_check_invoice_line BEFORE INSERT OR DELETE ON clinicos.invoice_line
    FOR EACH ROW EXECUTE FUNCTION clinicos.check_invoice_line();
