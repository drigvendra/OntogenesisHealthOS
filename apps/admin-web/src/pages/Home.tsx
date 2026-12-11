import { useT } from "../i18n";
import { Alert, Card, Illustration, StatCard, toneSolid, toneTile, type IllustrationName, type Tone } from "@healthos/ui-kit";
import { BellRing, CalendarPlus, Receipt, Stethoscope, UserCheck } from "lucide-react";
import { ArrowRight, Blocks, Building, Building2, FileCog, KeyRound, ScrollText, Users, MapPin } from "lucide-react";
import type { ReactNode } from "react";
import { Link } from "react-router";
import type { AuditEvent, CurrentUser, Member, ModuleStatus, NavigationItem, Site, TenantSummary } from "../api";
import { useApi } from "../common";
import { usePermissions, type AppBrand } from "../Shell";
import { OwnerDashboard } from "./OwnerDashboard";
import { SetupChecklistCard } from "./Setup";

function greeting(): string {
  const h = new Date().getHours();
  return h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
}

export function HomePage({ user, tenants }: { user: CurrentUser; tenants: TenantSummary[] }) {
  const active = tenants.find((t) => t.id === user.activeTenantId);
  const brand = useApi<AppBrand>(active ? "/api/core/tenancy/brand" : null);

  return (
    <div className="space-y-8">
      <section className="relative overflow-hidden rounded-2xl bg-gradient-to-br from-brand-800 via-brand-600 to-accent-500 p-8 text-white shadow-[var(--shadow-card)] md:min-h-48">
        {active && brand.data?.hasCover ? (
          <>
            <img src={`/api/core/tenancy/brand/cover?v=${encodeURIComponent(brand.data.updatedAt ?? "")}`} alt="" className="absolute inset-0 h-full w-full object-cover" />
            <div className="absolute inset-0 bg-gradient-to-r from-brand-800/95 via-brand-800/75 to-brand-800/10" aria-hidden="true" />
          </>
        ) : null}
        <div className="relative">
        <p className="text-sm text-white/80">{greeting()}</p>
        <h1 className="mt-1 text-3xl font-semibold tracking-tight">Welcome, {user.displayName ?? "user"}</h1>
        <p className="mt-2 max-w-2xl text-white/85">
          {active
            ? <>You are working in <strong>{active.name}</strong> · {active.code} · data region {active.regionCell}.</>
            : user.isPlatformOperator
              ? "You are signed in as a platform operator. Create and onboard customer organizations from Tenants."
              : "Choose an organization to start working."}
        </p>
        </div>
        {active && brand.data?.hasCover ? null : <div className="pointer-events-none absolute bottom-2 right-6 hidden rounded-2xl bg-white/90 p-2 md:block"><Illustration name="chart" className="h-24 w-32" /></div>}
        <svg className="pointer-events-none absolute -bottom-24 -right-16 h-72 w-72 opacity-20" viewBox="0 0 200 200" aria-hidden="true">
          {[90, 65, 40].map((r) => <circle key={r} cx="100" cy="100" r={r} fill="none" stroke="white" strokeWidth="1" />)}
        </svg>
      </section>

      {!user.multiFactorAuthenticated && user.secondFactorRequired !== false ? (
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

  const { can } = usePermissions(true);
  const moduleIds = new Set((navigation.data ?? []).map((n) => n.moduleId));
  const isClinic = moduleIds.has("clinicos.core");

  return (
    <>
      {isClinic && can("clinicos.reports.read") ? <OwnerDashboard /> : null}
      <Launchpad can={can} modules={moduleIds} />
      {isClinic ? <DayFlow /> : null}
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

interface Workspace { href: string; title: string; text: string; illustration: IllustrationName; tone: Tone; perm?: string; module?: string }

/** The main areas, each with a picture and a one-line description; only what this person may open and the organization uses. */
const WORKSPACES: Workspace[] = [
  { href: "/clinic", title: "Today", text: "Who is booked, who is waiting and what needs attention.", illustration: "clinic", tone: "teal", perm: "clinicos.patients.read", module: "clinicos.core" },
  { href: "/clinic/patients", title: "Patients", text: "Register, find and open any patient's full record.", illustration: "patients", tone: "blue", perm: "clinicos.patients.read", module: "clinicos.core" },
  { href: "/clinic/calendar", title: "Calendar", text: "The week for every doctor; click a free slot to book.", illustration: "calendar", tone: "violet", perm: "clinicos.patients.read", module: "clinicos.core" },
  { href: "/clinic/booking", title: "Online bookings", text: "Patients ask for times from their phone; you confirm.", illustration: "booking", tone: "violet", perm: "clinicos.appointments.manage", module: "clinicos.core" },
  { href: "/clinic/billing", title: "Billing", text: "GST invoices, UPI, card and cash payments, day close.", illustration: "billing", tone: "green", perm: "clinicos.billing.manage", module: "clinicos.core" },
  { href: "/clinic/recalls", title: "Recalls", text: "Follow-ups due, patients not seen for months, instalments to collect.", illustration: "booking", tone: "amber", perm: "clinicos.patients.read", module: "clinicos.core" },
  { href: "/clinic/expenses", title: "Expenses & day close", text: "Rent, salaries, lab bills; count the cash and close the day.", illustration: "billing", tone: "rose", perm: "clinicos.billing.manage", module: "clinicos.core" },
  { href: "/clinic/stock", title: "Stock", text: "Gloves, medicines, frames and lenses, with low-stock alerts.", illustration: "documents", tone: "teal", perm: "clinicos.stock.manage", module: "clinicos.core" },
  { href: "/clinic/reports", title: "Reports", text: "Collections, dues, top treatments and each doctor's work.", illustration: "chart", tone: "indigo", perm: "clinicos.reports.read", module: "clinicos.core" },
  { href: "/clinic/dental", title: "Dental", text: "Tooth charts, gum charts, X-rays, lab work and recalls.", illustration: "chair", tone: "teal", module: "specialty.dental" },
  { href: "/clinic/general", title: "Vitals & certificates", text: "Blood pressure, sugar, weight and temperature over time; sick-leave and fitness certificates.", illustration: "documents", tone: "rose", perm: "specialty.general.records.read", module: "specialty.general" },
  { href: "/clinic/vision", title: "Eye care", text: "Eye examinations, spectacle and contact lens prescriptions.", illustration: "eye", tone: "blue", module: "specialty.vision" },
  { href: "/members", title: "Team", text: "Add colleagues, give roles, see who can do what.", illustration: "team", tone: "blue", perm: "core.identity.users.read" },
  { href: "/configuration", title: "Settings", text: "Tax, booking, reminders, forms and workflows.", illustration: "settings", tone: "slate", perm: "core.configuration.settings.read" },
];

export function Launchpad({ can, modules }: { can: (perm: string) => boolean; modules: Set<string> }) {
  const t = useT();
  const tiles = WORKSPACES.filter((w) => (!w.perm || can(w.perm)) && (!w.module || modules.has(w.module)));
  if (tiles.length === 0) return null;
  return (
    <section aria-label="Your workspaces">
      <h2 className="mb-3 text-lg font-semibold tracking-tight">Where would you like to go?</h2>
      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4">
        {tiles.map((w) => (
          <Link key={w.href} to={w.href}
            className="group relative flex items-center gap-4 overflow-hidden rounded-2xl border border-border bg-surface-raised p-4 shadow-[var(--shadow-card)] transition hover:-translate-y-0.5 hover:shadow-[var(--shadow-pop)] focus-visible:outline-2 focus-visible:outline-brand-600">
            <span className={`absolute inset-y-0 left-0 w-1 ${toneSolid[w.tone]}`} aria-hidden="true" />
            <span className={`flex h-20 w-24 shrink-0 items-center justify-center rounded-xl ${toneTile[w.tone]}`} aria-hidden="true"><Illustration name={w.illustration} className="h-20 w-24" /></span>
            <span className="min-w-0">
              <span className="flex items-center gap-1 font-semibold group-hover:text-link">{t(w.title)}<ArrowRight className="h-4 w-4 opacity-0 transition group-hover:opacity-100" aria-hidden="true" /></span>
              <span className="mt-0.5 block text-sm text-text-muted">{t(w.text)}</span>
            </span>
          </Link>
        ))}
      </div>
    </section>
  );
}

const DAY = [
  { title: "Book", text: "Online, by phone or at the desk", icon: <CalendarPlus />, tone: "violet" as Tone },
  { title: "Check in", text: "Consent and details confirmed", icon: <UserCheck />, tone: "amber" as Tone },
  { title: "Treat", text: "Chart, note, prescription, signed", icon: <Stethoscope />, tone: "teal" as Tone },
  { title: "Bill", text: "GST invoice, UPI or cash, receipt", icon: <Receipt />, tone: "green" as Tone },
  { title: "Follow up", text: "Recall, reminder, WhatsApp", icon: <BellRing />, tone: "blue" as Tone },
];

/** How a clinic day flows through HealthOS, as a simple picture strip. */
export function DayFlow() {
  const t = useT();
  return (
    <section aria-label="How a day runs in HealthOS" className="rounded-2xl border border-border bg-surface-raised p-5 shadow-[var(--shadow-card)]">
      <h2 className="mb-4 text-lg font-semibold tracking-tight">How a day runs in HealthOS</h2>
      <ol className="grid gap-3 sm:grid-cols-5">
        {DAY.map((d, i) => (
          <li key={d.title} className="relative flex flex-col items-center rounded-xl bg-surface-sunken/60 p-4 text-center">
            <span className={`flex h-12 w-12 items-center justify-center rounded-full text-white shadow ${toneSolid[d.tone]} [&>svg]:h-6 [&>svg]:w-6`} aria-hidden="true">{d.icon}</span>
            <span className="mt-2 text-xs font-semibold text-text-muted">{t("Step {n}", { n: i + 1 })}</span>
            <span className="font-semibold">{t(d.title)}</span>
            <span className="mt-0.5 text-xs text-text-muted">{t(d.text)}</span>
            {i < DAY.length - 1 ? <ArrowRight className="absolute -right-2.5 top-1/2 hidden h-5 w-5 -translate-y-1/2 text-text-muted sm:block" aria-hidden="true" /> : null}
          </li>
        ))}
      </ol>
    </section>
  );
}
