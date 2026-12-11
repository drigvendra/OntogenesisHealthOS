import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Alert, AppShell, Avatar, Badge, Button, Logo, type NavSection } from "@healthos/ui-kit";
import { ALargeSmall, AlertTriangle, BarChart3, BellRing, Blocks, Bot, Building, Building2, CalendarDays, CalendarPlus, CalendarRange, ClipboardCheck, ClipboardList, CreditCard, Eye, FileArchive, FileCheck, FileCog, FileText, Gauge, Globe, GraduationCap, HeartPulse, History, KeyRound, Lightbulb, ListTodo, LogOut, Moon, PackageCheck, Receipt, ScrollText, ShieldCheck, Stamp, Stethoscope, Sun, Tags, Toothbrush, UserPlus, Users, Wallet, Workflow, FileSignature, Pill } from "lucide-react";
import { useEffect, useState } from "react";
import { BrowserRouter, Link, Navigate, Route, Routes, useLocation } from "react-router";
import { fetchSession, loginUrl, logout, put, type CurrentUser, type NavigationItem, type TenantSummary } from "./api";
import { useApi } from "./common";
import { BrandTheme, ClinicBrand, PatientSearch, usePermissions } from "./Shell";
import { CommandPalette, type PaletteEntry } from "./CommandPalette";
import { LanguageSwitcher, useT } from "./i18n";
import { HomePage } from "./pages/Home";
import { StructurePage } from "./pages/Structure";
import { MembersPage } from "./pages/Members";
import { LicensesPage } from "./pages/Licenses";
import { AuditPage } from "./pages/Audit";
import { PlatformTenantsPage, PlatformTenantPage } from "./pages/PlatformTenants";
import { ModulesPage } from "./pages/Modules";
import { ConfigurationPage } from "./pages/Configuration";
import { SignInPage } from "./pages/SignIn";
import { DocumentPage, DocumentsPage } from "./pages/Documents";
import { WorkflowPage, WorkflowsPage } from "./pages/Workflows";
import { NotificationBell, NotificationsPage } from "./pages/Notifications";
import { AssistantPage } from "./pages/Assistant";
import {
  DeviationPage, DeviationsPage, QualityDocumentPage, QualityDocumentsPage, QualityOverviewPage, TrainingPage,
} from "./pages/Quality";
import {
  AppointmentsPage, ClinicHomePage, EncounterPage, FollowUpsPage, PatientPage, PatientsPage, PractitionersPage, ReceiptPage,
} from "./pages/Clinic";
import { BillingPage, InvoicePage } from "./pages/Billing";
import { ExpensesPage, RecallsPage, StockPage } from "./pages/Operations";
import { MessagesPage } from "./pages/Messages";
import { ReportsPage } from "./pages/Reports";
import { PublicBookingPage } from "./pages/PublicBooking";
import { PublicFeedbackPage } from "./pages/PublicFeedback";
import { DataExportPage } from "./pages/DataExport";
import { NotFoundPage, PageErrorBoundary, SessionExpiredDialog } from "./Resilience";
import { KeyboardShortcuts, WelcomeTour, type GoTarget } from "./Guidance";
import { BookingRequestsPage } from "./pages/Bookings";
import { PatientImportPage } from "./pages/Import";
import { CalendarPage } from "./pages/Calendar";
import { BrandingPage } from "./pages/Branding";
import { EstimatePage, EstimatesPage, PriceListPage } from "./pages/Estimates";
import { DentalChartPage, DentalHomePage } from "./pages/Specialty";
import { VisionHomePage, VisionRecordPage } from "./pages/Vision";
import { GeneralHomePage, GeneralRecordPage } from "./pages/GeneralPractice";
import { PrescriptionTemplatesPage } from "./pages/Prescriptions";
import { PlanBillingPage, PlatformSubscriptionsPage } from "./pages/Subscription";

export function App() {
  // The clinic's public online booking page needs no sign-in.
  const booking = /^\/book\/([a-z0-9-]{2,32})\/?$/.exec(window.location.pathname);
  if (booking) return <PublicBookingPage code={booking[1]!} />;
  const feedback = /^\/feedback\/([a-z0-9-]{2,32})\/([A-Za-z0-9_-]{20,40})\/?$/.exec(window.location.pathname);
  if (feedback) return <PublicFeedbackPage code={feedback[1]!} token={feedback[2]!} />;
  return <SignedInApp />;
}

function SignedInApp() {
  const session = useQuery({ queryKey: ["session"], queryFn: fetchSession, retry: false });

  if (session.isPending) {
    return (
      <div className="flex min-h-screen items-center justify-center bg-surface font-sans text-text">
        <p role="status" className="flex items-center gap-3 text-text-muted"><Logo tone="dark" /> Loading…</p>
      </div>
    );
  }

  if (session.isError || session.data.kind === "error") {
    return (
      <div className="flex min-h-screen items-center justify-center bg-surface p-6 font-sans text-text">
        <main className="w-full max-w-lg space-y-6">
          <Logo tone="dark" />
          <Alert tone="danger" title="HealthOS is unavailable">
            The platform API could not be reached. Try again shortly or contact your administrator.
          </Alert>
        </main>
      </div>
    );
  }

  if (session.data.kind === "anonymous") {
    return <SignInPage loginHref={loginUrl(window.location.pathname)} />;
  }

  return (
    <BrowserRouter>
      <SignedIn user={session.data.user} />
    </BrowserRouter>
  );
}

function SignedIn({ user }: { user: CurrentUser }) {
  const location = useLocation();
  const tenants = useApi<TenantSummary[]>("/api/core/identity/me/tenants");
  const inTenant = user.activeTenantId !== null;
  const navigation = useApi<NavigationItem[]>(inTenant ? "/api/core/navigation?appName=admin-web" : null);
  const hasAi = (navigation.data ?? []).some((n) => n.moduleId === "ai.assistant");
  const hasQuality = (navigation.data ?? []).some((n) => n.moduleId === "careops.quality");
  const hasClinic = (navigation.data ?? []).some((n) => n.moduleId === "clinicos.core");
  const hasDental = (navigation.data ?? []).some((n) => n.moduleId === "specialty.dental");
  const hasVision = (navigation.data ?? []).some((n) => n.moduleId === "specialty.vision");
  const hasGeneral = (navigation.data ?? []).some((n) => n.moduleId === "specialty.general");

  const t = useT();
  const { can } = usePermissions(inTenant);
  type Item = NavSection["items"][number] & { perm?: string };
  const sections: { title?: string; items: Item[] }[] = [
    { items: [{ label: t("Home"), href: "/", icon: <Gauge />, tone: "indigo" }] },
    {
      title: t("Organization"),
      items: inTenant
        ? [
            { label: t("Organization"), href: "/structure", icon: <Building2 />, perm: "core.tenancy.structure.read", tone: "slate" },
            { label: t("Members & roles"), href: "/members", icon: <Users />, perm: "core.identity.users.read", tone: "blue" },
            { label: t("Branding & documents"), href: "/organization/branding", icon: <Stamp />, perm: "core.tenancy.structure.read", tone: "rose" },
            { label: t("Export all my data"), href: "/organization/export", icon: <FileArchive />, perm: "core.tenancy.data.export", tone: "indigo" },
            { label: t("Plan & billing"), href: "/organization/billing", icon: <CreditCard />, perm: "core.subscriptions.read", tone: "indigo" },
          ]
        : [],
    },
    {
      title: t("Clinic"),
      items: inTenant && hasClinic
        ? [
            { label: t("Clinic overview"), href: "/clinic", icon: <HeartPulse />, perm: "clinicos.patients.read", tone: "teal" },
            { label: t("Patients"), href: "/clinic/patients", icon: <Users />, perm: "clinicos.patients.read", tone: "blue" },
            { label: t("Calendar"), href: "/clinic/calendar", icon: <CalendarRange />, perm: "clinicos.patients.read", tone: "violet" },
            { label: t("Online bookings"), href: "/clinic/booking", icon: <Globe />, perm: "clinicos.appointments.manage", tone: "violet" },
            { label: t("Appointments"), href: "/clinic/appointments", icon: <CalendarDays />, perm: "clinicos.patients.read", tone: "violet" },
            { label: t("Recalls"), href: "/clinic/recalls", icon: <BellRing />, perm: "clinicos.patients.read", tone: "amber" },
            { label: t("Follow-ups"), href: "/clinic/follow-ups", icon: <ListTodo />, perm: "clinicos.patients.read", tone: "amber" },
            { label: t("Reminders"), href: "/clinic/messages", icon: <BellRing />, perm: "clinicos.appointments.manage", tone: "amber" },
            { label: t("Billing"), href: "/clinic/billing", icon: <Wallet />, perm: "clinicos.billing.manage", tone: "green" },
            { label: t("Estimates"), href: "/clinic/estimates", icon: <ClipboardList />, perm: "clinicos.billing.manage", tone: "green" },
            { label: t("Expenses & day close"), href: "/clinic/expenses", icon: <Receipt />, perm: "clinicos.billing.manage", tone: "rose" },
            { label: t("Stock"), href: "/clinic/stock", icon: <PackageCheck />, perm: "clinicos.stock.manage", tone: "teal" },
            { label: t("Reports"), href: "/clinic/reports", icon: <BarChart3 />, perm: "clinicos.reports.read", tone: "indigo" },
            { label: t("Prescription templates"), href: "/clinic/prescription-templates", icon: <Pill />, perm: "clinicos.prescriptions.write", tone: "rose" },
            { label: t("Price list"), href: "/clinic/price-list", icon: <Tags />, perm: "clinicos.patients.read", tone: "green" },
            ...(hasDental ? [{ label: t("Dental recalls"), href: "/clinic/dental", icon: <Toothbrush />, tone: "teal" as const }] : []),
            ...(hasVision ? [{ label: t("Eye follow-ups"), href: "/clinic/vision", icon: <Eye />, tone: "blue" as const }] : []),
            ...(hasGeneral ? [{ label: t("Vitals & certificates"), href: "/clinic/general", icon: <FileSignature />, perm: "specialty.general.records.read", tone: "rose" as const }] : []),
            { label: t("Practitioners"), href: "/clinic/practitioners", icon: <Stethoscope />, perm: "clinicos.patients.read", tone: "teal" },
          ]
        : [],
    },
    {
      title: t("Quality"),
      items: inTenant && hasQuality
        ? [
            { label: t("Quality overview"), href: "/quality", icon: <ClipboardCheck />, tone: "indigo" },
            { label: t("Controlled documents"), href: "/quality/documents", icon: <FileCheck />, tone: "blue" },
            { label: t("Training"), href: "/quality/training", icon: <GraduationCap />, tone: "amber" },
            { label: t("Deviations & CAPA"), href: "/quality/deviations", icon: <AlertTriangle />, tone: "rose" },
          ]
        : [],
    },
    {
      title: t("Work"),
      items: inTenant
        ? [
            { label: t("Documents"), href: "/documents", icon: <FileText />, perm: "core.documents.files.read", tone: "slate" },
            { label: t("Workflows"), href: "/workflows", icon: <Workflow />, perm: "core.workflows.instances.read", tone: "violet" },
            ...(hasAi ? [{ label: t("AI assistant"), href: "/ai", icon: <Bot />, tone: "indigo" as const }] : []),
          ]
        : [],
    },
    {
      title: t("Administration"),
      items: inTenant
        ? [
            { label: t("Modules"), href: "/modules", icon: <Blocks />, perm: "core.modules.status.read", tone: "slate" },
            { label: t("Configuration"), href: "/configuration", icon: <FileCog />, perm: "core.configuration.settings.read", tone: "slate" },
            { label: t("Licenses"), href: "/licenses", icon: <KeyRound />, perm: "core.licensing.entitlements.read", tone: "amber" },
            { label: t("Audit log"), href: "/audit", icon: <ScrollText />, perm: "core.audit.events.read", tone: "slate" },
          ]
        : [],
    },
    {
      title: t("Platform"),
      items: user.isPlatformOperator
        ? [
            { label: t("Tenants"), href: "/platform/tenants", icon: <Building />, tone: "rose" },
            { label: t("Subscriptions"), href: "/platform/subscriptions", icon: <CreditCard />, tone: "indigo" },
            { label: t("Platform audit"), href: "/platform/audit", icon: <History />, tone: "slate" },
          ]
        : [],
    },
  ];
  for (const section of sections) {
    section.items = section.items.filter((i) => !i.perm || can(i.perm));
  }
  for (const item of sections.flatMap((s) => s.items)) {
    item.current = ["/", "/quality", "/clinic", "/clinic/dental", "/clinic/vision", "/clinic/general"].includes(item.href) ? location.pathname === item.href : location.pathname.startsWith(item.href);
  }

  const paletteEntries: PaletteEntry[] = [
    ...(inTenant && hasClinic && can("clinicos.patients.register") ? [{ label: t("New patient"), href: "/clinic/patients", group: t("Actions"), icon: <UserPlus />, tone: "blue" as const, keywords: "register add" }] : []),
    ...(inTenant && hasClinic && can("clinicos.appointments.manage") ? [{ label: t("Book appointment"), href: "/clinic/calendar", group: t("Actions"), icon: <CalendarPlus />, tone: "violet" as const, keywords: "book schedule" }] : []),
    ...(inTenant && hasClinic && can("clinicos.billing.manage") ? [{ label: t("Take a payment"), href: "/clinic/billing", group: t("Actions"), icon: <Wallet />, tone: "green" as const, keywords: "invoice receipt bill" }] : []),
    ...sections.flatMap((sec) => sec.items.map((i) => ({ label: i.label, href: i.href, icon: i.icon, tone: i.tone, group: sec.title ?? t("Home") }))),
  ];
  const name = user.displayName ?? user.subjectId;
  const clinicNav = inTenant && hasClinic;
  const goTargets: GoTarget[] = [
    { key: "h", label: t("Home"), href: "/" },
    ...(clinicNav && can("clinicos.patients.read") ? [{ key: "t", label: t("Today"), href: "/clinic" }, { key: "p", label: t("Patients"), href: "/clinic/patients" }] : []),
    ...(clinicNav && can("clinicos.appointments.manage") ? [{ key: "c", label: t("Calendar"), href: "/clinic/calendar" }] : []),
    ...(clinicNav && can("clinicos.billing.manage") ? [{ key: "b", label: t("Billing"), href: "/clinic/billing" }] : []),
    ...(clinicNav && can("clinicos.reports.read") ? [{ key: "r", label: t("Reports"), href: "/clinic/reports" }] : []),
  ];
  return (
    <AppShell
      productName="HealthOS"
      sections={sections}
      brand={inTenant ? <ClinicBrand fallback={tenants.data?.find((x) => x.id === user.activeTenantId)?.name ?? "HealthOS"} /> : undefined}
      search={inTenant && hasClinic && can("clinicos.patients.read") ? <PatientSearch /> : null}
      renderLink={(item, className, content) => (
        <Link to={item.href} aria-current={item.current ? "page" : undefined} className={className}>{content}</Link>
      )}
      footer={<SidebarHelp note={t("Synthetic data only · development environment")} />}
      topBar={
        <>
          {inTenant ? <BrandTheme /> : null}
          <span className="hidden lg:contents"><KeyboardShortcuts targets={goTargets} /></span>
          <CommandPalette entries={paletteEntries} searchPatients={inTenant && hasClinic && can("clinicos.patients.read")} />
          {/* With one organization its name is already in the menu; phones hide the switcher to keep the top bar on one row. */}
          <span className={(tenants.data?.length ?? 0) > 1 ? "contents" : "hidden sm:contents"}><TenantSwitcher user={user} tenants={tenants.data ?? []} /></span>
          {inTenant ? <NotificationBell /> : null}
          <LanguageSwitcher />
          <span className="hidden sm:contents"><DensityToggle /></span>
          <ThemeToggle />
          <div className="hidden items-center gap-3 border-l border-border pl-3 2xl:flex">
            <Avatar name={name} />
            <div className="leading-tight">
              <p className="text-sm font-medium">{name}</p>
              <p className="text-xs">
                {user.multiFactorAuthenticated
                  ? <Badge tone="success">MFA</Badge>
                  : user.secondFactorRequired === false ? <Badge tone="neutral">No MFA (testing)</Badge> : <Badge tone="warning">No MFA</Badge>}
                {user.isPlatformOperator ? <span className="ml-1"><Badge tone="info">Operator</Badge></span> : null}
              </p>
            </div>
          </div>
          <Button variant="ghost" icon={<LogOut />} aria-label={t("Sign out")} title={t("Sign out")} onClick={() => void logout()}><span className="hidden 2xl:inline">{t("Sign out")}</span></Button>
        </>
      }
    >
      <SessionExpiredDialog />
      {inTenant ? <WelcomeTour name={name} /> : null}
      <PageErrorBoundary resetKey={location.pathname}>
      <Routes>
        <Route path="/" element={
          // Clinic staff who do not administer the organization start on the clinic's Today page.
          inTenant && hasClinic && can("clinicos.patients.read") && !can("core.modules.status.read") && !user.isPlatformOperator
            ? <Navigate to="/clinic" replace />
            : <HomePage user={user} tenants={tenants.data ?? []} />
        } />
        {inTenant ? (
          <>
            <Route path="/structure" element={<StructurePage />} />
            <Route path="/members" element={<MembersPage />} />
            <Route path="/organization/branding" element={<BrandingPage />} />
            <Route path="/organization/export" element={<DataExportPage />} />
            <Route path="/organization/billing" element={<PlanBillingPage />} />
            <Route path="/documents" element={<DocumentsPage />} />
            <Route path="/documents/:documentId" element={<DocumentPage />} />
            <Route path="/workflows" element={<WorkflowsPage />} />
            <Route path="/workflows/:instanceId" element={<WorkflowPage />} />
            <Route path="/notifications" element={<NotificationsPage />} />
            <Route path="/ai" element={<AssistantPage />} />
            <Route path="/clinic" element={<ClinicHomePage />} />
            <Route path="/clinic/patients" element={<PatientsPage />} />
            <Route path="/clinic/patients/import" element={<PatientImportPage />} />
            <Route path="/clinic/patients/:patientId" element={<PatientPage />} />
            <Route path="/clinic/appointments" element={<AppointmentsPage />} />
            <Route path="/clinic/calendar" element={<CalendarPage />} />
            <Route path="/clinic/encounters/:encounterId" element={<EncounterPage />} />
            <Route path="/clinic/follow-ups" element={<FollowUpsPage />} />
            <Route path="/clinic/recalls" element={<RecallsPage />} />
            <Route path="/clinic/expenses" element={<ExpensesPage />} />
            <Route path="/clinic/stock" element={<StockPage />} />
            <Route path="/clinic/billing" element={<BillingPage />} />
            <Route path="/clinic/billing/:invoiceId" element={<InvoicePage />} />
            <Route path="/clinic/billing/:invoiceId/receipts/:paymentId" element={<ReceiptPage />} />
            <Route path="/clinic/practitioners" element={<PractitionersPage />} />
            <Route path="/clinic/price-list" element={<PriceListPage />} />
            <Route path="/clinic/reports" element={<ReportsPage />} />
            <Route path="/clinic/booking" element={<BookingRequestsPage tenantCode={tenants.data?.find((x) => x.id === user.activeTenantId)?.code ?? null} />} />
            <Route path="/clinic/messages" element={<MessagesPage />} />
            <Route path="/clinic/estimates" element={<EstimatesPage />} />
            <Route path="/clinic/estimates/:estimateId" element={<EstimatePage />} />
            <Route path="/clinic/dental" element={<DentalHomePage />} />
            <Route path="/clinic/dental/patients/:patientId" element={<DentalChartPage />} />
            <Route path="/clinic/vision" element={<VisionHomePage />} />
            <Route path="/clinic/general" element={<GeneralHomePage />} />
            <Route path="/clinic/prescription-templates" element={<PrescriptionTemplatesPage />} />
            <Route path="/clinic/general/patients/:patientId" element={<GeneralRecordPage />} />
            <Route path="/clinic/vision/patients/:patientId" element={<VisionRecordPage />} />
            <Route path="/quality" element={<QualityOverviewPage />} />
            <Route path="/quality/documents" element={<QualityDocumentsPage />} />
            <Route path="/quality/documents/:documentId" element={<QualityDocumentPage />} />
            <Route path="/quality/training" element={<TrainingPage />} />
            <Route path="/quality/deviations" element={<DeviationsPage />} />
            <Route path="/quality/deviations/:deviationId" element={<DeviationPage />} />
            <Route path="/modules" element={<ModulesPage />} />
            <Route path="/configuration" element={<ConfigurationPage />} />
            <Route path="/licenses" element={<LicensesPage />} />
            <Route path="/audit" element={<AuditPage scope="tenant" />} />
          </>
        ) : null}
        {user.isPlatformOperator ? (
          <>
            <Route path="/platform/tenants" element={<PlatformTenantsPage />} />
            <Route path="/platform/tenants/:tenantId" element={<PlatformTenantPage />} />
            <Route path="/platform/audit" element={<AuditPage scope="platform" />} />
            <Route path="/platform/subscriptions" element={<PlatformSubscriptionsPage />} />
          </>
        ) : null}
        <Route path="*" element={<NotFoundPage />} />
      </Routes>
      </PageErrorBoundary>
    </AppShell>
  );
}

function TenantSwitcher({ user, tenants }: { user: CurrentUser; tenants: TenantSummary[] }) {
  const qc = useQueryClient();
  if (tenants.length === 0) return null;

  async function select(tenantId: string) {
    await put("/api/core/identity/session/tenant", { tenantId });
    await qc.invalidateQueries();
  }

  return (
    <label className="flex items-center gap-2 text-sm">
      <ShieldCheck className="h-4 w-4 text-link" aria-hidden="true" />
      <span className="sr-only 2xl:not-sr-only text-text-muted">Tenant</span>
      <select
        className="max-w-[8.5rem] truncate rounded-lg border border-border bg-surface-raised px-3 py-1.5 text-sm shadow-sm md:max-w-[11rem] xl:max-w-[16rem]"
        value={user.activeTenantId ?? ""}
        onChange={(e) => void select(e.target.value)}
      >
        {user.activeTenantId === null ? <option value="">Choose…</option> : null}
        {tenants.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
      </select>
    </label>
  );
}

/** Text size: compact (default, more on screen) or comfortable (larger). Remembered in this browser. */
function DensityToggle() {
  const t = useT();
  const [density, setDensity] = useState<"compact" | "comfortable">(() => {
    try { return localStorage.getItem("hos-density") === "comfortable" ? "comfortable" : "compact"; } catch { return "compact"; }
  });
  useEffect(() => {
    if (density === "comfortable") document.documentElement.dataset.density = "comfortable";
    else delete document.documentElement.dataset.density;
  }, [density]);
  const next = density === "compact" ? "comfortable" : "compact";
  return (
    <button type="button" className="rounded-lg p-2 text-text-muted hover:bg-surface-sunken hover:text-text" aria-pressed={density === "comfortable"}
      aria-label={t("Larger text")} title={density === "compact" ? t("Larger text") : t("Smaller text")}
      onClick={() => { setDensity(next); try { localStorage.setItem("hos-density", next); } catch { /* storage unavailable */ } }}>
      <ALargeSmall className="h-4 w-4" />
    </button>
  );
}

const TIPS = [
  "Press Ctrl+K to jump to any page or patient.",
  "Find a patient from the search box at the top of every page.",
  "WhatsApp an invoice or prescription from its page.",
  "Hand the tablet to the patient to sign a consent.",
  "Share your online booking link on Google and Instagram.",
  "Download any report as a spreadsheet.",
  "Switch to Hindi from the language menu.",
];

/** A tip that changes on every visit, and the environment note, at the foot of the sidebar. */
function SidebarHelp({ note }: { note: string }) {
  const t = useT();
  const [tip] = useState(() => TIPS[Math.floor(Math.random() * TIPS.length)]!);
  return (
    <div className="space-y-3">
      <div className="rounded-xl bg-white/5 p-3 ring-1 ring-white/10">
        <p className="flex items-center gap-2 text-[11px] font-semibold uppercase tracking-wider text-sidebar-text"><Lightbulb className="h-3.5 w-3.5 text-amber-600" aria-hidden="true" />{t("Tip")}</p>
        <p className="mt-1 text-xs leading-relaxed text-sidebar-text">{t(tip)}</p>
      </div>
      <p>{note}</p>
    </div>
  );
}

function ThemeToggle() {
  const t = useT();
  const [theme, setTheme] = useState<"light" | "dark" | null>(() => {
    try { return (localStorage.getItem("hos-theme") as "light" | "dark" | null) ?? null; } catch { return null; }
  });
  useEffect(() => {
    if (theme) document.documentElement.dataset.theme = theme;
    else delete document.documentElement.dataset.theme;
  }, [theme]);

  const isDark = theme === "dark" || (theme === null && window.matchMedia?.("(prefers-color-scheme: dark)").matches);
  function toggle() {
    const next = isDark ? "light" : "dark";
    setTheme(next);
    try { localStorage.setItem("hos-theme", next); } catch { /* storage unavailable */ }
  }
  return (
    <button type="button" onClick={toggle} className="rounded-lg p-2 text-text-muted hover:bg-surface-sunken hover:text-text"
      aria-label={isDark ? t("Switch to light theme") : t("Switch to dark theme")}>
      {isDark ? <Sun className="h-4 w-4" /> : <Moon className="h-4 w-4" />}
    </button>
  );
}
