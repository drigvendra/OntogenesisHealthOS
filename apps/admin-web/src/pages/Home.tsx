import { Alert, Card, Illustration, StatCard } from "@healthos/ui-kit";
import { ArrowRight, Blocks, Building, Building2, FileCog, KeyRound, ScrollText, Users, MapPin } from "lucide-react";
import type { ReactNode } from "react";
import { Link } from "react-router";
import type { AuditEvent, CurrentUser, Member, ModuleStatus, NavigationItem, Site, TenantSummary } from "../api";
import { useApi } from "../common";
import { SetupChecklistCard } from "./Setup";

function greeting(): string {
  const h = new Date().getHours();
  return h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
}

export function HomePage({ user, tenants }: { user: CurrentUser; tenants: TenantSummary[] }) {
  const active = tenants.find((t) => t.id === user.activeTenantId);

  return (
    <div className="space-y-8">
      <section className="relative overflow-hidden rounded-2xl bg-gradient-to-br from-brand-800 via-brand-600 to-accent-500 p-8 text-white shadow-[var(--shadow-card)]">
        <p className="text-sm text-white/80">{greeting()}</p>
        <h1 className="mt-1 text-3xl font-semibold tracking-tight">Welcome, {user.displayName ?? "user"}</h1>
        <p className="mt-2 max-w-2xl text-white/85">
          {active
            ? <>You are working in <strong>{active.name}</strong> · {active.code} · data region {active.regionCell}.</>
            : user.isPlatformOperator
              ? "You are signed in as a platform operator. Create and onboard customer organizations from Tenants."
              : "Choose an organization to start working."}
        </p>
        <div className="pointer-events-none absolute bottom-2 right-6 hidden rounded-2xl bg-white/90 p-2 md:block"><Illustration name="chart" className="h-24 w-32" /></div>
        <svg className="pointer-events-none absolute -bottom-24 -right-16 h-72 w-72 opacity-20" viewBox="0 0 200 200" aria-hidden="true">
          {[90, 65, 40].map((r) => <circle key={r} cx="100" cy="100" r={r} fill="none" stroke="white" strokeWidth="1" />)}
        </svg>
      </section>

      {!user.multiFactorAuthenticated ? (
        <Alert tone="warning" title="Multi-factor authentication not used">
          This session was signed in without a second factor. Administrative actions will require MFA.
        </Alert>
      ) : null}

      {active ? <TenantDashboard /> : tenants.length > 0 ? (
        <Alert tone="info" title="Choose a tenant">
          You belong to {tenants.length} tenant{tenants.length > 1 ? "s" : ""}. Use the tenant selector at the top to continue.
        </Alert>
      ) : user.isPlatformOperator ? <OperatorStart /> : (
        <Alert tone="info" title="No tenant access yet">
          Your account is not a member of any organization. Ask your administrator to add you.
        </Alert>
      )}
    </div>
  );
}

function TenantDashboard() {
  const members = useApi<Member[]>("/api/core/identity/members");
  const sites = useApi<Site[]>("/api/core/tenancy/sites");
  const modules = useApi<ModuleStatus[]>("/api/core/modules");
  const audit = useApi<AuditEvent[]>("/api/core/audit/events?limit=500");
  const navigation = useApi<NavigationItem[]>("/api/core/navigation?appName=admin-web");
  const nav = { data: navigation.data?.filter((n) => n.kind !== "platform") };

  const activeProducts = modules.data?.filter((m) => m.kind !== "platform" && m.state !== "Inactive");
  const weekAgo = Date.now() - 7 * 24 * 3600 * 1000;
  const recentAudit = audit.data?.filter((e) => new Date(e.occurredAt).getTime() >= weekAgo).length;
  const show = (v: number | undefined, err: unknown) => (err ? "—" : v === undefined ? "…" : v);

  return (
    <>
      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
        <StatCard icon={<Users />} tone="blue" label="Members" value={show(members.data?.length, members.error)} hint="People with access to this organization" />
        <StatCard icon={<MapPin />} tone="rose" label="Sites" value={show(sites.data?.length, sites.error)} hint="Clinics, labs or offices" />
        <StatCard icon={<Blocks />} tone="slate" label="Active products" value={show(activeProducts?.length, modules.error)} hint="Licensed and switched on" />
        <StatCard icon={<ScrollText />} tone="slate" label="Audit events" value={show(recentAudit, audit.error)} hint="Recorded in the last 7 days" />
      </div>

      <SetupChecklistCard />

      <Card title="Quick actions" description="Common administration tasks" icon={<ArrowRight />} tone="indigo">
        <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
          <QuickAction href="/structure" icon={<Building2 />} title="Organization structure" text="Organizations, sites and departments" />
          <QuickAction href="/members" icon={<Users />} title="Members & roles" text="Invite colleagues and assign roles" />
          <QuickAction href="/configuration" icon={<FileCog />} title="Configuration" text="Settings, forms and workflows" />
          <QuickAction href="/licenses" icon={<KeyRound />} title="Licenses" text="What your organization has licensed" />
        </div>
      </Card>

      {nav.data && nav.data.length > 0 ? (
        <Card title="Your products" description="Modules licensed and active for this organization" icon={<Blocks />} tone="slate">
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
            {nav.data.filter((n, i, all) => all.findIndex((x) => x.moduleId === n.moduleId) === i).map((n) => {
              return (
                <Link key={n.moduleId} to={n.path} className="rounded-lg border border-border p-4 transition-shadow hover:shadow-md focus-visible:outline-2 focus-visible:outline-brand-600">
                  <p className="font-medium">{n.moduleName}</p>
                  <p className="mt-1 text-xs text-text-muted">{n.readOnly ? "Licence expired — read-only" : "Open"}</p>
                </Link>
              );
            })}
          </div>
        </Card>
      ) : null}
    </>
  );
}

function OperatorStart() {
  const tenants = useApi<TenantSummary[]>("/api/platform/tenants");
  return (
    <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3">
      <StatCard icon={<Building />} tone="rose" label="Tenants in this region" value={tenants.error ? "—" : tenants.data?.length ?? "…"} hint="Customer organizations you operate" />
      <div className="sm:col-span-1 xl:col-span-2">
        <QuickAction href="/platform/tenants" icon={<Building />} title="Create and onboard a tenant" text="Pick a ready-made profile: clinic, dental, eye care, pharma QA or equipment service" />
      </div>
    </div>
  );
}

function QuickAction({ href, icon, title, text }: { href: string; icon: ReactNode; title: string; text: string }) {
  return (
    <Link to={href} className="group flex items-start gap-3 rounded-xl border border-border bg-surface-raised p-4 transition-shadow hover:shadow-md focus-visible:outline-2 focus-visible:outline-brand-600">
      <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-accent-50 text-accent-500 [&>svg]:h-5 [&>svg]:w-5" aria-hidden="true">{icon}</span>
      <span className="flex-1">
        <span className="block font-medium group-hover:text-link">{title}</span>
        <span className="block text-sm text-text-muted">{text}</span>
      </span>
      <ArrowRight className="mt-1 h-4 w-4 text-text-muted transition-transform group-hover:translate-x-0.5" aria-hidden="true" />
    </Link>
  );
}
