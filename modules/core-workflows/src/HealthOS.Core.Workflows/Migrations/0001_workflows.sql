-- Running workflows. Each instance is pinned to the definition version it started with.
CREATE TABLE core_workflows.workflow_instance (
    id                  uuid NOT NULL,
    tenant_id           uuid NOT NULL,
    definition_code     varchar(64) NOT NULL,
    definition_version  integer NOT NULL,
    subject_type        varchar(64) NOT NULL,
    subject_id          varchar(128) NOT NULL,
    state               varchar(64) NOT NULL,
    completed           boolean NOT NULL DEFAULT false,
    data                jsonb NOT NULL DEFAULT '{}'::jsonb,
    state_entered_at    timestamptz NOT NULL,
    due_at              timestamptz NULL,
    created_at          timestamptz NOT NULL,
    created_by          uuid NOT NULL,
    PRIMARY KEY (id),
    CONSTRAINT ux_workflow_instance_tenant_id UNIQUE (tenant_id, id)
);
CREATE INDEX ix_workflow_subject ON core_workflows.workflow_instance (tenant_id, subject_type, subject_id);
CREATE INDEX ix_workflow_due ON core_workflows.workflow_instance (tenant_id, due_at) WHERE NOT completed;

-- History of every transition, including electronic signatures. Append-only.
CREATE TABLE core_workflows.workflow_step (
    tenant_id           uuid NOT NULL,
    instance_id         uuid NOT NULL,
    seq                 integer NOT NULL,
    transition_id       varchar(64) NOT NULL,
    from_state          varchar(64) NOT NULL,
    to_state            varchar(64) NOT NULL,
    actor_user_id       uuid NOT NULL,
    occurred_at         timestamptz NOT NULL,
    comment             varchar(2000) NULL,
    signature_meaning   varchar(200) NULL,
    signature_sha256    char(64) NULL,
    PRIMARY KEY (tenant_id, instance_id, seq),
    FOREIGN KEY (tenant_id, instance_id) REFERENCES core_workflows.workflow_instance (tenant_id, id),
    CONSTRAINT ck_signature_complete CHECK ((signature_meaning IS NULL) = (signature_sha256 IS NULL))
);
REVOKE UPDATE, DELETE, TRUNCATE ON core_workflows.workflow_step FROM {{module_role}};
REVOKE DELETE, TRUNCATE ON core_workflows.workflow_instance FROM {{module_role}};

ALTER TABLE core_workflows.workflow_instance ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_workflows.workflow_instance FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON core_workflows.workflow_instance
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);

ALTER TABLE core_workflows.workflow_step ENABLE ROW LEVEL SECURITY;
ALTER TABLE core_workflows.workflow_step FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_only ON core_workflows.workflow_step
    USING (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid)
    WITH CHECK (tenant_id = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
