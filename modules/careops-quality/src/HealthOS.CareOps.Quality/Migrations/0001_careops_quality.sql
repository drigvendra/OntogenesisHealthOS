-- CareOps Quality: controlled documents, revisions, training, deviations and CAPA.
-- Records are never deleted (regulated records); every table is tenant-isolated by row-level security.

CREATE TABLE careops_quality.controlled_document (
    id                       uuid NOT NULL PRIMARY KEY,
    tenant_id                uuid NOT NULL,
    number                   varchar(20) NOT NULL,
    doc_type                 varchar(20) NOT NULL,
    title                    varchar(200) NOT NULL,
    owner_user_id            uuid NOT NULL,
    review_interval_months   integer NOT NULL,
    status                   varchar(16) NOT NULL DEFAULT 'active',
    core_document_id         uuid NULL,
    obsoleted_at             timestamptz NULL,
    obsoleted_by             uuid NULL,
    obsolete_reason          varchar(1000) NULL,
    created_at               timestamptz NOT NULL,
    created_by               uuid NOT NULL,
    CONSTRAINT ux_document_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_doc_type CHECK (doc_type IN ('sop', 'policy', 'work-instruction', 'form')),
    CONSTRAINT ck_doc_status CHECK (status IN ('active', 'obsolete')),
    CONSTRAINT ck_review_interval CHECK (review_interval_months BETWEEN 1 AND 120),
    CONSTRAINT ck_obsolete_recorded CHECK (
        (status = 'active' AND obsoleted_at IS NULL AND obsoleted_by IS NULL)
        OR (status = 'obsolete' AND obsoleted_at IS NOT NULL AND obsoleted_by IS NOT NULL AND obsolete_reason IS NOT NULL))
);
REVOKE DELETE, TRUNCATE ON careops_quality.controlled_document FROM {{module_role}};

CREATE TABLE careops_quality.document_revision (
    id                          uuid NOT NULL PRIMARY KEY,
    tenant_id                   uuid NOT NULL,
    document_id                 uuid NOT NULL REFERENCES careops_quality.controlled_document (id),
    revision                    integer NOT NULL,
    title                       varchar(200) NOT NULL,
    content                     text NOT NULL,
    change_summary              varchar(1000) NULL,
    status                      varchar(16) NOT NULL,
    workflow_instance_id        uuid NULL,
    content_sha256              char(64) NULL,
    approved_at                 timestamptz NULL,
    approved_by                 uuid NULL,
    approval_signature_sha256   char(64) NULL,
    published_at                timestamptz NULL,
    published_by                uuid NULL,
    effective_from              timestamptz NULL,
    core_document_version       integer NULL,
    created_at                  timestamptz NOT NULL,
    created_by                  uuid NOT NULL,
    updated_at                  timestamptz NOT NULL,
    CONSTRAINT ux_revision UNIQUE (tenant_id, document_id, revision),
    CONSTRAINT ck_revision_status CHECK (status IN ('draft', 'in-review', 'approved', 'published', 'withdrawn')),
    CONSTRAINT ck_content_size CHECK (length(content) <= 200000),
    -- Four-eyes: the author of a revision can never be its approver.
    CONSTRAINT ck_approver_is_not_author CHECK (approved_by IS NULL OR approved_by <> created_by),
    CONSTRAINT ck_approval_recorded CHECK (status NOT IN ('approved', 'published')
        OR (approved_at IS NOT NULL AND approved_by IS NOT NULL AND approval_signature_sha256 IS NOT NULL AND content_sha256 IS NOT NULL)),
    CONSTRAINT ck_publication_recorded CHECK (status <> 'published'
        OR (published_at IS NOT NULL AND published_by IS NOT NULL AND effective_from IS NOT NULL AND core_document_version IS NOT NULL))
);
-- At most one revision per document is being worked on at a time.
CREATE UNIQUE INDEX ux_one_open_revision ON careops_quality.document_revision (tenant_id, document_id)
    WHERE status IN ('draft', 'in-review', 'approved');
REVOKE DELETE, TRUNCATE ON careops_quality.document_revision FROM {{module_role}};

-- Content can change only while a revision is a draft; published and withdrawn revisions are final.
CREATE FUNCTION careops_quality.protect_revision() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.status <> 'draft' AND (NEW.content IS DISTINCT FROM OLD.content OR NEW.title IS DISTINCT FROM OLD.title) THEN
        RAISE EXCEPTION 'revision content can only change while it is a draft' USING ERRCODE = 'check_violation';
    END IF;
    IF OLD.status IN ('published', 'withdrawn') AND (
           NEW.status IS DISTINCT FROM OLD.status OR NEW.effective_from IS DISTINCT FROM OLD.effective_from
        OR NEW.approved_by IS DISTINCT FROM OLD.approved_by OR NEW.approval_signature_sha256 IS DISTINCT FROM OLD.approval_signature_sha256
        OR NEW.published_by IS DISTINCT FROM OLD.published_by OR NEW.core_document_version IS DISTINCT FROM OLD.core_document_version
        OR NEW.content_sha256 IS DISTINCT FROM OLD.content_sha256) THEN
        RAISE EXCEPTION 'published and withdrawn revisions are final' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_revision BEFORE UPDATE ON careops_quality.document_revision
    FOR EACH ROW EXECUTE FUNCTION careops_quality.protect_revision();

CREATE TABLE careops_quality.training_assignment (
    id                        uuid NOT NULL PRIMARY KEY,
    tenant_id                 uuid NOT NULL,
    document_id               uuid NOT NULL REFERENCES careops_quality.controlled_document (id),
    revision_id               uuid NOT NULL REFERENCES careops_quality.document_revision (id),
    user_id                   uuid NOT NULL,
    assigned_at               timestamptz NOT NULL,
    assigned_by               uuid NOT NULL,
    due_at                    timestamptz NOT NULL,
    acknowledged_at           timestamptz NULL,
    acknowledgement_sha256    char(64) NULL,
    CONSTRAINT ux_training_once UNIQUE (tenant_id, revision_id, user_id),
    CONSTRAINT ck_acknowledgement_complete CHECK ((acknowledged_at IS NULL) = (acknowledgement_sha256 IS NULL))
);
CREATE INDEX ix_training_user ON careops_quality.training_assignment (tenant_id, user_id);
REVOKE DELETE, TRUNCATE ON careops_quality.training_assignment FROM {{module_role}};

-- An acknowledgement, once given, cannot be changed or withdrawn.
CREATE FUNCTION careops_quality.protect_acknowledgement() RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.acknowledged_at IS NOT NULL AND (
           NEW.acknowledged_at IS DISTINCT FROM OLD.acknowledged_at OR NEW.acknowledgement_sha256 IS DISTINCT FROM OLD.acknowledgement_sha256
        OR NEW.user_id IS DISTINCT FROM OLD.user_id OR NEW.revision_id IS DISTINCT FROM OLD.revision_id) THEN
        RAISE EXCEPTION 'training acknowledgements are final' USING ERRCODE = 'check_violation';
    END IF;
    RETURN NEW;
END
$$;
CREATE TRIGGER trg_protect_acknowledgement BEFORE UPDATE ON careops_quality.training_assignment
    FOR EACH ROW EXECUTE FUNCTION careops_quality.protect_acknowledgement();

CREATE TABLE careops_quality.deviation (
    id                     uuid NOT NULL PRIMARY KEY,
    tenant_id              uuid NOT NULL,
    number                 varchar(20) NOT NULL,
    title                  varchar(200) NOT NULL,
    category               varchar(32) NOT NULL,
    impact                 varchar(16) NOT NULL,
    description            varchar(4000) NOT NULL,
    immediate_action       varchar(4000) NULL,
    occurred_at            timestamptz NOT NULL,
    reported_at            timestamptz NOT NULL,
    reported_by            uuid NOT NULL,
    related_document_id    uuid NULL REFERENCES careops_quality.controlled_document (id),
    root_cause             varchar(4000) NULL,
    workflow_instance_id   uuid NOT NULL,
    state                  varchar(64) NOT NULL,
    state_label            varchar(100) NOT NULL,
    closed                 boolean NOT NULL DEFAULT false,
    closed_at              timestamptz NULL,
    CONSTRAINT ux_deviation_number UNIQUE (tenant_id, number),
    CONSTRAINT ck_deviation_category CHECK (category IN ('process', 'equipment', 'material', 'documentation', 'other')),
    CONSTRAINT ck_deviation_impact CHECK (impact IN ('minor', 'major', 'critical')),
    CONSTRAINT ck_immediate_action_for_major CHECK (impact = 'minor' OR immediate_action IS NOT NULL),
    CONSTRAINT ck_closed_at CHECK (closed = (closed_at IS NOT NULL))
);
CREATE INDEX ix_deviation_open ON careops_quality.deviation (tenant_id, closed, reported_at DESC);
REVOKE DELETE, TRUNCATE ON careops_quality.deviation FROM {{module_role}};

CREATE TABLE careops_quality.capa_action (
    id                 uuid NOT NULL PRIMARY KEY,
    tenant_id          uuid NOT NULL,
    deviation_id       uuid NOT NULL REFERENCES careops_quality.deviation (id),
    kind               varchar(16) NOT NULL,
    description        varchar(2000) NOT NULL,
    owner_user_id      uuid NOT NULL,
    due_at             timestamptz NOT NULL,
    completed_at       timestamptz NULL,
    completed_by       uuid NULL,
    completion_note    varchar(2000) NULL,
    created_at         timestamptz NOT NULL,
    created_by         uuid NOT NULL,
    CONSTRAINT ck_capa_kind CHECK (kind IN ('corrective', 'preventive')),
    CONSTRAINT ck_capa_completion CHECK (
        (completed_at IS NULL AND completed_by IS NULL AND completion_note IS NULL)
        OR (completed_at IS NOT NULL AND completed_by IS NOT NULL AND completion_note IS NOT NULL))
);
CREATE INDEX ix_capa_deviation ON careops_quality.capa_action (tenant_id, deviation_id);
REVOKE DELETE, TRUNCATE ON careops_quality.capa_action FROM {{module_role}};

ALTER TABLE careops_quality.controlled_document ENABLE ROW LEVEL SECURITY;
ALTER TABLE careops_quality.controlled_document FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON careops_quality.controlled_document
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE careops_quality.document_revision ENABLE ROW LEVEL SECURITY;
ALTER TABLE careops_quality.document_revision FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON careops_quality.document_revision
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE careops_quality.training_assignment ENABLE ROW LEVEL SECURITY;
ALTER TABLE careops_quality.training_assignment FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON careops_quality.training_assignment
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE careops_quality.deviation ENABLE ROW LEVEL SECURITY;
ALTER TABLE careops_quality.deviation FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON careops_quality.deviation
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE careops_quality.capa_action ENABLE ROW LEVEL SECURITY;
ALTER TABLE careops_quality.capa_action FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON careops_quality.capa_action
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
