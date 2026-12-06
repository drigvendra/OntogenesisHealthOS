-- Items started by a module (e.g. CareOps SOP approval) are moved only through that module, which
-- enforces its own business rules before calling the engine. subject_link points the UI and
-- notifications at the module's page for the subject.
ALTER TABLE core_workflows.workflow_instance
    ADD COLUMN managed_by varchar(64) NULL,
    ADD COLUMN subject_link varchar(300) NULL,
    ADD CONSTRAINT ck_subject_link_relative CHECK (subject_link IS NULL OR subject_link LIKE '/%');
