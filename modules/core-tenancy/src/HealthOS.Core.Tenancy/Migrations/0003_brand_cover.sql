-- The clinic's cover photo (reception, building or team) for the home page banner and the public booking page.
ALTER TABLE core_tenancy.brand_profile
    ADD COLUMN cover bytea NULL,
    ADD COLUMN cover_content_type varchar(20) NULL,
    ADD CONSTRAINT ck_cover CHECK ((cover IS NULL) = (cover_content_type IS NULL) AND (cover IS NULL OR octet_length(cover) <= 1048576)),
    ADD CONSTRAINT ck_cover_type CHECK (cover_content_type IS NULL OR cover_content_type IN ('image/png', 'image/jpeg'));
