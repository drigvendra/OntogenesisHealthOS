-- Contact-lens prescriptions share the spectacle prescription's record, signing and finality. Their powers are entered by the
-- prescriber (they differ from spectacle powers) and each eye with a power has a base curve and a diameter.

ALTER TABLE specialty_vision.spectacle_prescription
    ADD COLUMN kind varchar(15) NOT NULL DEFAULT 'spectacles',
    ADD COLUMN right_base_curve numeric(3,1) NULL,
    ADD COLUMN right_diameter numeric(3,1) NULL,
    ADD COLUMN left_base_curve numeric(3,1) NULL,
    ADD COLUMN left_diameter numeric(3,1) NULL,
    ADD COLUMN lens_brand varchar(100) NULL,
    ADD COLUMN replacement varchar(15) NULL;

ALTER TABLE specialty_vision.spectacle_prescription DROP CONSTRAINT ck_spectacle_lens_type;
ALTER TABLE specialty_vision.spectacle_prescription DROP CONSTRAINT ck_spectacle_usage;
ALTER TABLE specialty_vision.spectacle_prescription
    ADD CONSTRAINT ck_prescription_kind CHECK (kind IN ('spectacles', 'contact-lenses')),
    ADD CONSTRAINT ck_spectacle_lens_type CHECK (
        (kind = 'spectacles' AND lens_type IN ('single-vision', 'bifocal', 'progressive'))
        OR (kind = 'contact-lenses' AND lens_type IN ('soft', 'soft-toric', 'rigid'))),
    ADD CONSTRAINT ck_spectacle_usage CHECK (
        (kind = 'spectacles' AND usage IN ('distance', 'near', 'constant'))
        OR (kind = 'contact-lenses' AND usage IN ('daily-wear', 'extended-wear'))),
    ADD CONSTRAINT ck_contact_replacement CHECK (
        (kind = 'spectacles' AND replacement IS NULL)
        OR (kind = 'contact-lenses' AND replacement IN ('daily', 'two-weekly', 'monthly', 'quarterly', 'yearly'))),
    ADD CONSTRAINT ck_contact_fit CHECK (
        (kind = 'spectacles' AND coalesce(right_base_curve, right_diameter, left_base_curve, left_diameter) IS NULL AND lens_brand IS NULL)
        OR (kind = 'contact-lenses'
            AND ((right_sphere IS NULL AND right_cylinder IS NULL) OR (right_base_curve IS NOT NULL AND right_diameter IS NOT NULL))
            AND ((left_sphere IS NULL AND left_cylinder IS NULL) OR (left_base_curve IS NOT NULL AND left_diameter IS NOT NULL)))),
    ADD CONSTRAINT ck_contact_base_curve CHECK (coalesce(right_base_curve, 8) BETWEEN 6.5 AND 10 AND coalesce(left_base_curve, 8) BETWEEN 6.5 AND 10),
    ADD CONSTRAINT ck_contact_diameter CHECK (coalesce(right_diameter, 14) BETWEEN 8 AND 16 AND coalesce(left_diameter, 14) BETWEEN 8 AND 16),
    ADD CONSTRAINT ck_contact_powers CHECK (kind = 'spectacles' OR (
        coalesce(right_sphere, 0) BETWEEN -30 AND 30 AND mod(coalesce(right_sphere, 0) * 100, 25) = 0
        AND coalesce(left_sphere, 0) BETWEEN -30 AND 30 AND mod(coalesce(left_sphere, 0) * 100, 25) = 0
        AND (coalesce(right_cylinder, 0) = 0) = (right_axis IS NULL) AND (coalesce(left_cylinder, 0) = 0) = (left_axis IS NULL)));

-- Finality now covers the contact-lens fields too.
CREATE OR REPLACE FUNCTION specialty_vision.spectacle_prescription_final() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.id, NEW.tenant_id, NEW.patient_id, NEW.exam_id, NEW.number, NEW.kind, NEW.lens_type, NEW.usage, NEW.pd_mm, NEW.notes,
        NEW.right_sphere, NEW.right_cylinder, NEW.right_axis, NEW.right_add, NEW.right_acuity, NEW.right_base_curve, NEW.right_diameter,
        NEW.left_sphere, NEW.left_cylinder, NEW.left_axis, NEW.left_add, NEW.left_acuity, NEW.left_base_curve, NEW.left_diameter,
        NEW.lens_brand, NEW.replacement,
        NEW.valid_until, NEW.signed_at, NEW.signed_by, NEW.signature_meaning, NEW.content_sha256, NEW.signature_sha256)
       IS DISTINCT FROM
       (OLD.id, OLD.tenant_id, OLD.patient_id, OLD.exam_id, OLD.number, OLD.kind, OLD.lens_type, OLD.usage, OLD.pd_mm, OLD.notes,
        OLD.right_sphere, OLD.right_cylinder, OLD.right_axis, OLD.right_add, OLD.right_acuity, OLD.right_base_curve, OLD.right_diameter,
        OLD.left_sphere, OLD.left_cylinder, OLD.left_axis, OLD.left_add, OLD.left_acuity, OLD.left_base_curve, OLD.left_diameter,
        OLD.lens_brand, OLD.replacement,
        OLD.valid_until, OLD.signed_at, OLD.signed_by, OLD.signature_meaning, OLD.content_sha256, OLD.signature_sha256) THEN
        RAISE EXCEPTION 'A signed prescription cannot be changed; void it and write a new one.' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status = 'voided' AND (NEW.status, NEW.void_reason, NEW.voided_at, NEW.voided_by) IS DISTINCT FROM (OLD.status, OLD.void_reason, OLD.voided_at, OLD.voided_by) THEN
        RAISE EXCEPTION 'A voided prescription stays void.' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.core_document_id IS NOT NULL AND (NEW.core_document_id, NEW.document_sha256) IS DISTINCT FROM (OLD.core_document_id, OLD.document_sha256) THEN
        RAISE EXCEPTION 'The archived original of a prescription cannot be replaced.' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
