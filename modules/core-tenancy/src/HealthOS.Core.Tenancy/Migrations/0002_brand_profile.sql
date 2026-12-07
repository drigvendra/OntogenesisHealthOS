-- The organization's identity on printed documents (invoices, receipts, prescriptions, SOPs): one per tenant.
-- The logo is stored inline (PNG/JPEG, at most 256 KB) so documents never depend on another module.
CREATE TABLE core_tenancy.brand_profile (
    tenant_id            uuid NOT NULL PRIMARY KEY REFERENCES core_tenancy.tenant (id),
    display_name         varchar(200) NOT NULL,
    legal_name           varchar(200) NULL,
    address_line1        varchar(200) NULL,
    address_line2        varchar(200) NULL,
    city                 varchar(100) NULL,
    state                varchar(100) NULL,
    postal_code          varchar(20) NULL,
    country_code         char(2) NOT NULL,
    phone                varchar(32) NULL,
    email                varchar(200) NULL,
    website              varchar(200) NULL,
    tax_id               varchar(30) NULL,
    registration_number  varchar(60) NULL,
    brand_color          char(7) NULL,
    document_footer      varchar(300) NULL,
    time_zone            varchar(64) NOT NULL,
    logo                 bytea NULL,
    logo_content_type    varchar(20) NULL,
    updated_at           timestamptz NOT NULL,
    updated_by           uuid NOT NULL,
    CONSTRAINT ck_brand_color CHECK (brand_color IS NULL OR brand_color ~ '^#[0-9A-Fa-f]{6}$'),
    CONSTRAINT ck_logo CHECK ((logo IS NULL) = (logo_content_type IS NULL) AND (logo IS NULL OR octet_length(logo) <= 262144)),
    CONSTRAINT ck_logo_type CHECK (logo_content_type IS NULL OR logo_content_type IN ('image/png', 'image/jpeg'))
);

ALTER TABLE core_tenancy.brand_profile ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_tenancy.brand_profile FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON core_tenancy.brand_profile
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
