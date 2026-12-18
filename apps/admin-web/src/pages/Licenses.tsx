import { IconTile, PageHeader, StatCard, toneSolid } from "@healthos/ui-kit";
import { CalendarClock, CheckCircle2, CreditCard, Hourglass, KeyRound, Lock } from "lucide-react";
import { Link } from "react-router";
import type { Entitlement, ModuleStatus } from "../api";
import { QueryState, useApi } from "../common";
import { currentLocale, useT } from "../i18n";
import { moduleLook } from "./Modules";

const DAY = 86_400_000;
const formatDate = (iso: string) => new Date(iso).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "numeric" });
const daysLeft = (e: Entitlement) => (e.validTo ? Math.ceil((new Date(e.validTo).getTime() - Date.now()) / DAY) : null);

/** Licences as cards with a validity bar: how much of the period is used and how many days are left. */
export function EntitlementTable({ rows, names = {} }: { rows: Entitlement[]; names?: Record<string, { name: string; moduleId: string }> }) {
  const t = useT();
  if (rows.length === 0) {
    return (
      <div className="rounded-2xl border-2 border-dashed border-border p-8 text-center">
        <IconTile tone="amber" size="lg"><KeyRound /></IconTile>
        <p className="mt-3 font-semibold">{t("No licensed features")}</p>
        <p className="text-sm text-text-muted">{t("Licences start with a subscription or a trial.")}</p>
      </div>
    );
  }
  return (
    <ul className="grid gap-4 md:grid-cols-2 xl:grid-cols-3" aria-label={t("Entitlements")}>
      {rows.map((e) => {
        const known = names[e.feature];
        const [icon, tone] = moduleLook(known?.moduleId ?? e.feature.toLowerCase());
        const left = daysLeft(e);
        const start = new Date(e.validFrom).getTime();
        const end = e.validTo ? new Date(e.validTo).getTime() : null;
        const used = end ? Math.min(100, Math.max(0, ((Date.now() - start) / (end - start)) * 100)) : 0;
        const soon = left !== null && left <= 14 && e.state === "Active";
        const bar = e.state !== "Active" ? "bg-amber-600" : soon ? "bg-amber-600" : toneSolid[tone];
        return (
          <li key={e.feature} className="flex flex-col rounded-xl border border-border bg-surface-raised p-4 shadow-sm">
            <div className="flex items-start gap-3">
              <IconTile tone={tone} solid={e.state === "Active"}>{icon}</IconTile>
              <div className="min-w-0 flex-1">
                <p className="font-semibold">{known?.name ?? e.feature}</p>
                <p className="font-mono text-xs text-text-muted">{e.feature}</p>
              </div>
              <span className={`inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-xs font-medium ${e.state === "Active" ? "bg-success-50 text-success-text" : "bg-warning-50 text-warning-text"}`}>
                {e.state === "Active" ? <CheckCircle2 className="h-3 w-3" aria-hidden="true" /> : <Lock className="h-3 w-3" aria-hidden="true" />}
                {e.state === "Active" ? t("Active") : e.state === "ReadOnly" ? t("Expired — read-only") : e.state}
              </span>
            </div>
            <div className="mt-4">
              <div className="h-2 overflow-hidden rounded-full bg-surface-sunken" role="img"
                aria-label={end ? t("{p}% of the licence period used", { p: Math.round(used) }) : t("Open-ended")}>
                <div className={`h-full rounded-full ${bar}`} style={{ width: end ? `${used}%` : "100%", opacity: end ? 1 : 0.35 }} />
              </div>
              <div className="mt-1.5 flex justify-between text-xs text-text-muted">
                <span>{formatDate(e.validFrom)}</span>
                <span>{e.validTo ? formatDate(e.validTo) : t("Open-ended")}</span>
              </div>
            </div>
            <p className={`mt-3 flex items-center gap-1.5 text-sm ${soon || e.state !== "Active" ? "font-medium text-warning-text" : ""}`}>
              <Hourglass className="h-4 w-4" aria-hidden="true" />
              {left === null ? t("No end date") : left > 0 ? t("{n} day(s) left", { n: left }) : t("Ended {n} day(s) ago", { n: -left })}
            </p>
            <p className="mt-1 text-xs text-text-muted">{t("Source: {s} · grace {g} day(s)", { s: e.source, g: e.graceDays })}</p>
          </li>
        );
      })}
    </ul>
  );
}

export function LicensesPage() {
  const t = useT();
  const ents = useApi<Entitlement[]>("/api/core/licensing/entitlements");
  const modules = useApi<ModuleStatus[]>("/api/core/modules");
  const names = Object.fromEntries((modules.data ?? []).filter((m) => m.licenseFeature).map((m) => [m.licenseFeature!, { name: m.displayName, moduleId: m.id }]));
  const rows = ents.data ?? [];
  const soon = rows.filter((e) => e.state === "Active" && (daysLeft(e) ?? 999) <= 14).length;
  return (
    <div className="space-y-6">
      <PageHeader icon={<KeyRound />} tone="amber" title={t("Licenses")}
        description={t("Products and packs your organization may use, and until when. When a licence ends, its records stay readable and exportable.")}
        actions={<Link to="/organization/billing" className="inline-flex items-center gap-2 rounded-lg border border-border bg-surface-raised px-3 py-2 text-sm font-medium hover:bg-surface-sunken"><CreditCard className="h-4 w-4" aria-hidden="true" />{t("Plan & billing")}</Link>} />
      {ents.data ? (
        <div className="grid gap-4 sm:grid-cols-3">
          <StatCard icon={<CheckCircle2 />} tone="green" label={t("Active")} value={rows.filter((e) => e.state === "Active").length} />
          <StatCard icon={<CalendarClock />} tone="amber" label={t("Ending within 14 days")} value={soon} />
          <StatCard icon={<Lock />} tone="slate" label={t("Read-only")} value={rows.filter((e) => e.state === "ReadOnly").length} />
        </div>
      ) : null}
      <QueryState error={ents.error} isPending={ents.isPending} label={t("licenses")} />
      {ents.data ? <EntitlementTable rows={rows} names={names} /> : null}
    </div>
  );
}
