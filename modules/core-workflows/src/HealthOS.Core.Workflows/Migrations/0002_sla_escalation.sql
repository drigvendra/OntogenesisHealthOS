-- When the people responsible were told that the item is overdue in its current state (reset on every transition).
ALTER TABLE core_workflows.workflow_instance ADD COLUMN overdue_notified_at timestamptz NULL;
