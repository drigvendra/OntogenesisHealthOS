import { Badge, Button, Card, EmptyState, IconTile, PageHeader, SelectField, StatCard, TextField, toneSolid, type Tone } from "@healthos/ui-kit";
import { Building, Check, CheckCircle2, ChevronRight, CreditCard, KeyRound, PauseCircle, Plus, ShieldCheck, UserCog } from "lucide-react";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { post, put, type Entitlement, type LicensableFeature, type TenantSummary } from "../api";
import { QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { money } from "./Clinic";
import { EntitlementTable } from "./Licenses";
import { OnboardingWizard } from "./Onboarding";

const TENANTS = "/api/platform/tenants";

interface SubscriptionRow { tenantId: string; planName: string; status: string; monthlyValueMinor: number; openMinor: number }
interface Overview { currency: string; subscriptions: SubscriptionRow[] }
const STATUS_TONE: Record<string, "success" | "warning" | "info" | "neutral"> = { active: "success", "payment-due": "warning", cancelling: "info", ended: "neutral" };

/** Every customer organization in this region as a card: status, plan and what it is worth; create a new one in place. */
export function PlatformTenantsPage() {
  const t = useT();
  const tenants = useApi<TenantSummary[]>(TENANTS);
  const subs = useApi<Overview>("/api/platform/subscriptions");
  const [creating, setCreating] = useState(false);
  const [query, setQuery] = useState("");
  const list = (tenants.data ?? []).filter((x) => `${x.name} ${x.code}`.toLowerCase().includes(query.trim().toLowerCase()));
  const sub = (id: string) => subs.data?.subscriptions.find((x) => x.tenantId === id);
  const all = tenants.data ?? [];

  return (
    <div className="space-y-6">
      <PageHeader icon={<Building />} tone="rose" illustration="hospital" title={t("Tenants")}
        description={t("Customer organizations hosted in this region. Each one's data is isolated in the database; operators cannot see inside a tenant without approved break-glass access.")}
        actions={<Button icon={<Plus />} onClick={() => setCreating(true)}>{t("New tenant")}</Button>} />

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <StatCard icon={<Building />} tone="rose" label={t("Tenants")} value={all.length} />
        <StatCard icon={<CheckCircle2 />} tone="green" label={t("Active")} value={all.filter((x) => x.status === "active").length} />
        <StatCard icon={<PauseCircle />} tone="amber" label={t("Suspended")} value={all.filter((x) => x.status !== "active").length} />
        <StatCard icon={<CreditCard />} tone="indigo" label={t("Subscribed")} value={subs.data?.subscriptions.filter((x) => x.status !== "ended").length ?? "—"} />
      </div>

      {creating ? <NewTenant onDone={() => setCreating(false)} /> : null}

      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 className="text-lg font-semibold">{t("Organizations in this region")}</h2>
        <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t("Search by name or code")} aria-label={t("Search tenants")}
          className="w-full rounded-lg border border-border bg-surface-raised px-3 py-2 text-sm sm:w-72" />
      </div>
      <QueryState error={tenants.error} isPending={tenants.isPending} label={t("tenants")} />
      {tenants.data && all.length === 0 ? (
        <EmptyState illustration="clinic" icon={<Building />} title={t("No tenants yet")} description={t("Create the first customer organization, then onboard it with a ready-made profile.")} />
      ) : null}
      <ul className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
        {list.map((x, i) => {
          const s = sub(x.id);
          const tone = TONES[i % TONES.length]!;
          return (
            <li key={x.id}>
              <Link to={`/platform/tenants/${x.id}`}
                className={`group flex h-full flex-col overflow-hidden rounded-xl border border-border bg-surface-raised shadow-sm transition hover:-translate-y-0.5 hover:shadow-md ${x.status === "active" ? "" : "opacity-80"}`}>
                <div className={`h-1.5 ${toneSolid[tone]}`} aria-hidden="true" />
                <div className="flex items-start gap-3 p-4">
                  <span className={`flex h-12 w-12 shrink-0 items-center justify-center rounded-xl text-base font-bold text-white ${toneSolid[tone]}`} aria-hidden="true">{initials(x.name)}</span>
                  <div className="min-w-0 flex-1">
                    <p className="truncate font-semibold group-hover:text-link">{x.name}</p>
                    <p className="text-xs text-text-muted"><span className="font-mono">{x.code}</span> · {x.regionCell}</p>
                  </div>
                  <Badge tone={x.status === "active" ? "success" : "warning"}>{x.status === "active" ? t("Active") : t("Suspended")}</Badge>
                </div>
                <div className="mt-auto flex items-center justify-between gap-2 border-t border-border px-4 py-3 text-sm">
                  {s ? (
                    <>
                      <span className="flex items-center gap-2"><CreditCard className="h-4 w-4 text-text-muted" aria-hidden="true" />{s.planName}
                        <Badge tone={STATUS_TONE[s.status] ?? "neutral"}>{t(s.status === "payment-due" ? "Payment due" : s.status === "cancelling" ? "Cancelling" : s.status === "ended" ? "Ended" : "Active")}</Badge></span>
                      <span className="font-semibold tabular-nums">{money(s.monthlyValueMinor, subs.data!.currency)}<span className="text-xs font-normal text-text-muted">/{t("month")}</span></span>
                    </>
                  ) : <span className="text-text-muted">{t("No subscription yet")}</span>}
                  <ChevronRight className="h-4 w-4 text-text-muted transition group-hover:translate-x-0.5" aria-hidden="true" />
                </div>
              </Link>
            </li>
          );
        })}
      </ul>
    </div>
  );
}

const TONES: Tone[] = ["rose", "indigo", "teal", "amber", "violet", "blue", "green"];
const initials = (name: string) => name.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("") || "?";

function NewTenant({ onDone }: { onDone: () => void }) {
  const t = useT();
  const [name, setName] = useState("");
  const [code, setCode] = useState("");
  const [touched, setTouched] = useState(false);
  const s = useSubmit([TENANTS], t("Tenant created"));
  const tenantCode = touched ? code : name.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 32);
  return (
    <form className="flex flex-wrap items-end gap-3 rounded-2xl border-2 border-brand-600/40 bg-surface-raised p-4 shadow-sm"
      onSubmit={(e) => void s.run(e, () => post(TENANTS, { code: tenantCode, name })).then((ok) => ok && onDone())}>
      <IconTile tone="rose" solid size="lg"><Building /></IconTile>
      <div className="min-w-56 flex-1"><TextField label={t("Tenant name")} value={name} onChange={(e) => setName(e.target.value)} error={s.field("name")} placeholder={t("e.g. Sunrise Clinic")} required /></div>
      <div className="min-w-48"><TextField label={t("Tenant code")} value={tenantCode} onChange={(e) => { setTouched(true); setCode(e.target.value); }} error={s.field("code")} hint={t("Used in its web addresses")} required /></div>
      <Button type="submit" icon={<Check />} disabled={s.busy}>{t("Create tenant")}</Button>
      <Button variant="ghost" onClick={onDone}>{t("Cancel")}</Button>
      <div className="basis-full"><SubmitError error={s.error} /></div>
    </form>
  );
}

export function PlatformTenantPage() {
  const { tenantId } = useParams();
  const tenants = useApi<TenantSummary[]>(TENANTS);
  const tenant = tenants.data?.find((t) => t.id === tenantId);
  const entPath = `${TENANTS}/${tenantId}/entitlements`;
  const ents = useApi<Entitlement[]>(entPath);
  const status = useSubmit([TENANTS]);
  const t = useT();
  const features = useApi<LicensableFeature[]>("/api/platform/licensing/features");
  const names = Object.fromEntries((features.data ?? []).map((f) => [f.feature, { name: f.displayName, moduleId: f.moduleId }]));

  if (!tenant) {
    return tenants.isPending || tenants.error
      ? <QueryState error={tenants.error} isPending={tenants.isPending} label="tenant" />
      : <p>Tenant not found.</p>;
  }

  const suspended = tenant.status !== "active";
  return (
    <div className="space-y-6">
      <PageHeader icon={<Building />} tone="rose" title={tenant.name}
        description={t("Tenant code {code} · data region {cell}", { code: tenant.code, cell: tenant.regionCell })}
        actions={<TenantStatus suspended={suspended} busy={status.busy} onToggle={() => void status.run(null, () => post(`${TENANTS}/${tenant.id}/${suspended ? "activate" : "suspend"}`, {}))} />} />
      {suspended ? <p className="rounded-xl border border-warning-700/30 bg-warning-50 p-3 text-sm text-warning-text">{t("Suspended: members cannot access this tenant. Its data is kept.")}</p> : null}
      <SubmitError error={status.error} />
      <OnboardingWizard tenantId={tenant.id} />
      <AppointAdmin tenantId={tenant.id} />
      <Card title={t("Entitlements")} icon={<KeyRound />} tone="amber" description={t("Licences for products and packs. Expired licences make data read-only; nothing is deleted.")}>
        <QueryState error={ents.error} isPending={ents.isPending} label={t("entitlements")} />
        {ents.data ? <EntitlementTable rows={ents.data} names={names} /> : null}
        <GrantEntitlement path={entPath} />
      </Card>
    </div>
  );
}

function TenantStatus({ suspended, busy, onToggle }: { suspended: boolean; busy: boolean; onToggle: () => void }) {
  const t = useT();
  const [asking, setAsking] = useState(false);
  return (
    <div className="flex flex-wrap items-center gap-2">
      <Badge tone={suspended ? "warning" : "success"}>{suspended ? t("Suspended") : t("Active")}</Badge>
      {suspended ? <Button variant="secondary" icon={<ShieldCheck />} disabled={busy} onClick={onToggle}>{t("Reactivate tenant")}</Button>
        : asking ? (
          <>
            <span className="text-sm">{t("Suspend? Members lose access at once.")}</span>
            <Button variant="danger" disabled={busy} onClick={() => { onToggle(); setAsking(false); }}>{t("Suspend tenant")}</Button>
            <Button variant="ghost" onClick={() => setAsking(false)}>{t("Cancel")}</Button>
          </>
        ) : <Button variant="secondary" icon={<PauseCircle />} onClick={() => setAsking(true)}>{t("Suspend tenant")}</Button>}
    </div>
  );
}

function AppointAdmin({ tenantId }: { tenantId: string }) {
  const [email, setEmail] = useState("");
  const [done, setDone] = useState(false);
  const s = useSubmit([]);
  return (
    <Card title="Tenant administrator" icon={<UserCog />} description="Appoints a person to administer this tenant. They must have signed in once.">
      <form className="flex flex-wrap items-end gap-3"
        onSubmit={(e) => void s.run(e, () => post(`${TENANTS}/${tenantId}/admins`, { email })).then((ok) => { setDone(ok); if (ok) setEmail(""); })}>
        <TextField label="Appoint administrator (email)" type="email" value={email} onChange={(e) => setEmail(e.target.value)} error={s.field("email")}
          hint="The person must have signed in once." required />
        <Button type="submit" disabled={s.busy}>Appoint</Button>
        <SubmitError error={s.error} />
        {done ? <p role="status" className="text-sm">Administrator appointed.</p> : null}
      </form>
    </Card>
  );
}

function GrantEntitlement({ path }: { path: string }) {
  const features = useApi<LicensableFeature[]>("/api/platform/licensing/features");
  const [feature, setFeature] = useState("");
  const [validTo, setValidTo] = useState("");
  const s = useSubmit([path]);

  if (features.data && features.data.length === 0) {
    return <p className="mt-4 text-sm text-text-muted">No licensable product modules are installed in this deployment yet.</p>;
  }

  return (
    <form className="mt-4 flex flex-wrap items-end gap-3"
      onSubmit={(e) => void s.run(e, () => put(path, { feature: feature || features.data?.[0]?.feature, validTo: validTo ? new Date(validTo).toISOString() : null }))}>
      <SelectField label="Feature" value={feature} onChange={(e) => setFeature(e.target.value)} error={s.field("feature")}>
        {features.data?.map((f) => <option key={f.feature} value={f.feature}>{f.displayName} ({f.feature})</option>)}
      </SelectField>
      <TextField label="Valid until (optional)" type="date" value={validTo} onChange={(e) => setValidTo(e.target.value)} error={s.field("validTo")} />
      <Button type="submit" disabled={s.busy}>Grant / update</Button>
      <SubmitError error={s.error} />
    </form>
  );
}
