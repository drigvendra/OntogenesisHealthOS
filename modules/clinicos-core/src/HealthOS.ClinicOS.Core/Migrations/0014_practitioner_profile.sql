-- A doctor's public profile (photo, introduction, qualifications) and their handwritten signature image for printed documents.
-- Kept apart from the practitioner row so lists never load the images.
CREATE TABLE clinicos.practitioner_profile (
    practitioner_id         uuid NOT NULL PRIMARY KEY REFERENCES clinicos.practitioner (id),
    tenant_id               uuid NOT NULL,
    bio                     varchar(600) NULL,
    qualification           varchar(200) NULL,
    photo                   bytea NULL,
    photo_content_type      varchar(20) NULL,
    signature               bytea NULL,
    signature_content_type  varchar(20) NULL,
    updated_at              timestamptz NOT NULL,
    updated_by              uuid NOT NULL,
    CONSTRAINT ck_practitioner_photo CHECK ((photo IS NULL) = (photo_content_type IS NULL) AND (photo IS NULL OR octet_length(photo) <= 524288)),
    CONSTRAINT ck_practitioner_signature CHECK ((signature IS NULL) = (signature_content_type IS NULL) AND (signature IS NULL OR octet_length(signature) <= 131072)),
    CONSTRAINT ck_practitioner_image_types CHECK (coalesce(photo_content_type, 'image/png') IN ('image/png', 'image/jpeg')
                                                  AND coalesce(signature_content_type, 'image/png') IN ('image/png', 'image/jpeg'))
);

ALTER TABLE clinicos.practitioner_profile ENABLE ROW LEVEL SECURITY;
ALTER TABLE clinicos.practitioner_profile FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON clinicos.practitioner_profile
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
