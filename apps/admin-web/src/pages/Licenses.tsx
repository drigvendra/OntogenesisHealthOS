import { Badge, Card, DataTable, EmptyState, PageHeader } from "@healthos/ui-kit";
import { KeyRound } from "lucide-react";
import type { Entitlement } from "../api";
import { formatDate, QueryState, useApi } from "../common";

export function EntitlementTable({ rows }: { rows: Entitlement[] }) {
  return (
    <DataTable caption="Entitlements" rows={rows} rowKey={(e) => e.feature} empty={<EmptyState illustration="empty" icon={<KeyRound />} title="No licensed features" description="Licences are granted by Ontogenesis when a product is purchased or a trial starts." />}
      columns={[
        { header: "Feature", cell: (e) => e.feature },
        { header: "Status", cell: (e) => <Badge tone={e.state === "Active" ? "success" : "warning"}>{e.state === "ReadOnly" ? "Expired — read-only" : e.state}</Badge> },
        { header: "Valid from", cell: (e) => formatDate(e.validFrom) },
        { header: "Valid to", cell: (e) => (e.validTo ? formatDate(e.validTo) : "Open-ended") },
        { header: "Grace (days)", cell: (e) => e.graceDays },
        { header: "Source", cell: (e) => e.source },
      ]} />
  );
}

export function LicensesPage() {
  const ents = useApi<Entitlement[]>("/api/core/licensing/entitlements");
  return (
    <div className="space-y-6">
      <PageHeader icon={<KeyRound />} tone="amber" title="Licenses" description="Products and packs your organization may use, and until when." />
      <Card title="Licensed features" icon={<KeyRound />} tone="amber">
        <QueryState error={ents.error} isPending={ents.isPending} label="licenses" />
        {ents.data ? <EntitlementTable rows={ents.data} /> : null}
        <p className="mt-4 text-sm text-text-muted">
          When a license expires, its data stays available read-only for the retention period. Contact Ontogenesis to renew.
        </p>
      </Card>
    </div>
  );
}
