import { FeedbackButton, WhatsAppButton } from "./Share";
import { useDraft } from "../drafts";
import { DraftRestored } from "../Resilience";
import { SignButton, SignedMark, useSignatures } from "./Signature";
import {
  Alert, Avatar, Badge, Button, Card, DataTable, EmptyState, HelpPanel, PageHeader, SelectField, Sparkline, StatCard, TextAreaField, TextField,
} from "@healthos/ui-kit";
import {
  AlertTriangle, ArrowLeft, Banknote, BadgeCheck, BellRing, CalendarPlus, CheckCircle2, Clock, FileDown, CalendarDays, ClipboardPlus, FileText, HeartPulse, ListTodo, LogIn, PenLine, Plus, Printer, Receipt,
  RotateCcw, Search, Stethoscope, UserPlus, UserRound, Users, Wallet,
} from "lucide-react";
import { useQueryClient } from "@tanstack/react-query";
import { useState, type ReactNode } from "react";
import { Link, useNavigate, useParams } from "react-router";
import {
  ApiError, api, download, loginUrl, post, put, type Appointment, type ClinicCapabilities, type ClinicSummary, type DuplicateCandidate, type Encounter, type FollowUp,
  type Invoice, type InvoiceSummary, type Patient, type PatientChart, type PatientSummary, type Practitioner, type Receipt as ReceiptData,
} from "../api";
import { formatDate, QueryState, shrinkPhoto, SubmitError, useApi, useSubmit } from "../common";
import { currentLocale, useT } from "../i18n";
import { SpecialtyLinks } from "./Specialty";
import { AllergyCard, PrescriptionSection } from "./Prescriptions";
import { EstimateTable, NewEstimateButton } from "./Estimates";
import { WorkingHoursEditor } from "./Calendar";
import { MergedNotice, MergedRecordsCard } from "./Merge";
import { DemoDataCard } from "./Demo";
import { SetupBanner } from "./Setup";
import { ExportButton } from "./Reports";
import { DoctorCards, ProfileEditor } from "./Practitioners";
import { PatientRegisterTable } from "./PatientRegister";
import { ConditionChips, LatestVitalsCard } from "./GeneralPractice";
import { usePermissions } from "../Shell";

const API = "/api/clinicos";
const useCaps = () => useApi<ClinicCapabilities>(`${API}/me`).data;

export function money(minor: number, currency: string): string {
  return new Intl.NumberFormat(currentLocale(), { style: "currency", currency }).format(minor / 100);
}

const day = (iso: string) => new Date(iso).toLocaleDateString();
/** Local calendar date offset from today, as YYYY-MM-DD. */
const isoDay = (offset: number) => {
  const d = new Date();
  d.setDate(d.getDate() + offset);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
};
/** A calendar date (YYYY-MM-DD) shown without any time-zone shift. */
const dateOnly = (d: string) => {
  const [y, m, dd] = d.split("-").map(Number);
  return new Date(y ?? 1970, (m ?? 1) - 1, dd ?? 1).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "numeric" });
};
const time = (iso: string) => new Date(iso).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
const ageOf = (dob: string) => {
  const [y, m, dd] = dob.split("-").map(Number);
  const now = new Date();
  return now.getFullYear() - (y ?? 0) - (now < new Date(now.getFullYear(), (m ?? 1) - 1, dd ?? 1) ? 1 : 0);
};

const apptTone = (s: string) => (s === "completed" ? "success" : s === "checked-in" ? "info" : s === "booked" ? "neutral" : "warning");

/** Downloads a server-generated PDF. The first download is the archived original; later ones are marked as copies. */
export function PdfButton({ path, fileName, label = "Download PDF" }: { path: string; fileName: string; label?: string }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  return (
    <span className="inline-flex flex-col gap-2">
      <Button variant="secondary" icon={<FileDown />} disabled={busy} onClick={() => {
        setBusy(true);
        setError(null);
        // Refusals (e.g. a script the PDF engine cannot print) carry the server's explanation.
        void download(path, fileName)
          .catch((err: unknown) => setError(err instanceof ApiError ? err.message : "The PDF could not be produced."))
          .finally(() => setBusy(false));
      }}>{label}</Button>
      {error ? <Alert tone="warning" title={error} /> : null}
    </span>
  );
}

function BackLink({ to, label }: { to: string; label: string }) {
  return <Link to={to} className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {label}</Link>;
}

function SyntheticNotice() {
  const t = useT();
  return (
    <Alert tone="warning" title={t("Synthetic data only")}>
      {t("This environment is for development and demonstration. Never enter real patients' names, dates of birth or health information.")}
    </Alert>
  );
}

// ---------- overview ----------

export function ClinicHomePage() {
  const caps = useCaps();
  const t = useT();
  const [{ from, to }] = useState(() => {
    const start = new Date();
    start.setHours(0, 0, 0, 0);
    const end = new Date(start);
    end.setDate(end.getDate() + 1);
    return { from: start.toISOString(), to: end.toISOString() };
  });
  const today = useApi<Appointment[]>(`${API}/appointments?from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`);
  const summary = useApi<ClinicSummary>(caps?.reports ? `${API}/reports/summary` : null);
  const trend = useApi<{ days: { appointments: number; visits: number; collectedMinor: number }[] }>(caps?.reports ? `${API}/reports/analytics?from=${isoDay(-13)}&to=${isoDay(0)}` : null).data?.days;
  const s = summary.data;
  const waiting = (today.data ?? []).filter((a) => a.status === "checked-in").length;

  const waitingList = (today.data ?? []).filter((a) => a.status === "checked-in");
  const remaining = (today.data ?? []).filter((a) => a.status === "booked").length;
  const dateLine = new Date().toLocaleDateString(currentLocale(), { weekday: "long", day: "numeric", month: "long" });
  const bookings = useApi<{ id: string }[]>(caps?.manageAppointments ? `${API}/booking-requests?status=pending` : null).data;
  const attention = s ? [
    { n: s.unsignedNotesOlderThan24Hours, label: t("notes unsigned for over 24 hours"), to: "/clinic/appointments", tone: "danger" as const },
    { n: s.overdueFollowUps, label: t("follow-ups overdue"), to: "/clinic/follow-ups", tone: "warning" as const },
    { n: bookings?.length ?? 0, label: t("online booking requests waiting"), to: "/clinic/booking", tone: "info" as const },
  ].filter((x) => x.n > 0) : [];

  return (
    <div className="space-y-6">
      <PageHeader icon={<HeartPulse />} tone="teal" illustration="clinic" tips={[t("See who is booked and who is waiting"), t("Open a visit when the patient is ready"), t("Book or register in one click"), t("Check what needs attention")]} title={t("Today")} description={dateLine}
        actions={
          <div className="flex flex-wrap gap-2" data-print="hide">
            {caps?.register ? <Link to="/clinic/patients" className={quickAction}><UserPlus className="h-4 w-4" aria-hidden="true" />{t("New patient")}</Link> : null}
            {caps?.manageAppointments ? <Link to="/clinic/calendar" className={quickActionPrimary}><CalendarPlus className="h-4 w-4" aria-hidden="true" />{t("Book appointment")}</Link> : null}
          </div>
        } />
      <SyntheticNotice />
      <SetupBanner />
      {caps?.demoData ? <DemoDataCard /> : null}
      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
        <StatCard icon={<CalendarDays />} tone="violet" label={t("Appointments today")} value={today.data ? today.data.length : "—"} hint={t("{n} still to come", { n: remaining })}
          trend={trend ? <Sparkline values={trend.map((d) => d.appointments)} label={t("Appointments per day, last 14 days")} /> : undefined} />
        <StatCard icon={<Clock />} tone="amber" label={t("Waiting now")} value={today.data ? waiting : "—"} hint={t("Checked in, not yet seen")} />
        {s ? (
          <>
            <StatCard icon={<Stethoscope />} tone="teal" label={t("Encounters (30 days)")} value={s.encounters} hint={t("{n} notes unsigned for over 24 hours", { n: s.unsignedNotesOlderThan24Hours })}
              trend={trend ? <Sparkline values={trend.map((d) => d.visits)} label={t("Visits per day, last 14 days")} /> : undefined} />
            <StatCard icon={<Wallet />} tone="green" label={t("Collected (30 days)")} value={money(s.collectedMinor, s.currency)} hint={t("{amount} outstanding", { amount: money(s.outstandingMinor, s.currency) })}
              trend={trend ? <Sparkline values={trend.map((d) => d.collectedMinor)} label={t("Collected per day, last 14 days")} /> : undefined} />
          </>
        ) : null}
      </div>
      <div className="grid gap-6 xl:grid-cols-[1fr_360px]">
        <Card title={t("Today's schedule")} icon={<CalendarDays />} tone="violet" actions={<Link className="text-sm font-medium text-link hover:underline" to="/clinic/appointments">{t("Full schedule")}</Link>}>
          <QueryState error={today.error} isPending={today.isPending} label={t("appointments")} />
          {today.data ? <AppointmentTable rows={today.data} caps={caps} /> : null}
        </Card>
        <div className="space-y-6">
          <Card title={t("Waiting now")} icon={<Clock />} tone="amber">
            {waitingList.length === 0 ? <p className="text-sm text-text-muted">{t("Nobody is waiting.")}</p> : (
              <ul className="divide-y divide-border">
                {waitingList.map((a) => (
                  <li key={a.id} className="flex items-center justify-between gap-3 py-2.5 text-sm">
                    <Initials name={a.patientName} />
                    <span className="min-w-0 flex-1">
                      <Link to={`/clinic/patients/${a.patientId}`} className="block truncate font-medium text-link hover:underline">{a.patientName}</Link>
                      <span className="text-xs text-text-muted">{time(a.startsAt)} · {a.practitionerName}</span>
                    </span>
                    {a.encounterId ? <Link to={`/clinic/encounters/${a.encounterId}`} className="shrink-0 text-sm font-medium text-link hover:underline">{t("Open visit")}</Link> : null}
                  </li>
                ))}
              </ul>
            )}
          </Card>
          {s ? (
            <Card title={t("Needs attention")} icon={<BellRing />} tone="amber">
              {attention.length === 0 ? <p className="flex items-center gap-2 text-sm text-text-muted"><CheckCircle2 className="h-4 w-4 text-success-text" aria-hidden="true" />{t("All caught up.")}</p> : (
                <ul className="space-y-2">
                  {attention.map((x) => (
                    <li key={x.label}>
                      <Link to={x.to} className="flex items-center gap-3 rounded-lg border border-border p-3 text-sm hover:bg-surface-sunken">
                        <Badge tone={x.tone}>{x.n}</Badge><span>{x.label}</span>
                      </Link>
                    </li>
                  ))}
                </ul>
              )}
            </Card>
          ) : null}
        </div>
      </div>
    </div>
  );
}

/** The patient's photo (or initials), with "Add photo" from the camera or a file and "Remove" for members who register patients. */
function PatientPhoto({ patientId, version, initials, canEdit, invalidate }: { patientId: string; version: string | null; initials: string; canEdit: boolean; invalidate: string[] }) {
  const t = useT();
  const s = useSubmit(invalidate, t("Photo saved"));
  const r = useSubmit(invalidate, t("Photo removed"));
  const path = `${API}/patients/${patientId}/photo`;
  return (
    <div className="flex shrink-0 flex-col items-center gap-1.5">
      {version
        ? <img src={`${path}?v=${encodeURIComponent(version)}`} alt={t("Patient photo")} className="h-20 w-20 rounded-2xl object-cover ring-1 ring-border" />
        : <span className="flex h-20 w-20 items-center justify-center rounded-2xl bg-brand-600 text-2xl font-semibold text-white" aria-hidden="true">{initials}</span>}
      {canEdit ? (
        <div className="flex gap-2 text-xs" data-print="hide">
          <label className="cursor-pointer font-medium text-link hover:underline">
            {version ? t("Change") : t("Add photo")}
            <input type="file" accept="image/jpeg,image/png" capture="user" className="sr-only" disabled={s.busy}
              onChange={(e) => {
                const file = e.target.files?.[0];
                e.target.value = "";
                if (!file) return;
                void (async () => {
                  const form = new FormData();
                  form.append("file", await shrinkPhoto(file), "photo.jpg");
                  await s.run(null, () => api(path, { method: "PUT", body: form }));
                })();
              }} />
          </label>
          {version ? <button type="button" className="font-medium text-text-muted hover:underline" disabled={r.busy} onClick={() => void r.run(null, () => api(path, { method: "DELETE" }))}>{t("Remove")}</button> : null}
        </div>
      ) : null}
      <SubmitError error={s.error ?? r.error} />
    </div>
  );
}

/** Small initials avatar; the colour is stable per name so the same patient always looks the same. */
function Initials({ name }: { name: string }) {
  const tones = ["bg-teal-50 text-teal-700", "bg-blue-50 text-blue-700", "bg-violet-50 text-violet-700", "bg-amber-50 text-amber-700", "bg-rose-50 text-rose-700", "bg-green-50 text-green-700"];
  const letters = name.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("");
  const hash = [...name].reduce((h, c) => (h * 31 + c.charCodeAt(0)) >>> 0, 7);
  return <span className={`flex h-8 w-8 shrink-0 items-center justify-center rounded-full text-xs font-semibold ${tones[hash % tones.length]}`} aria-hidden="true">{letters}</span>;
}

const quickAction = "inline-flex items-center gap-2 rounded-lg border border-border bg-surface-raised px-4 py-2 text-sm font-medium text-text shadow-sm hover:bg-surface-sunken focus-visible:outline-2 focus-visible:outline-brand-600";
const quickActionPrimary = "inline-flex items-center gap-2 rounded-lg bg-brand-600 px-4 py-2 text-sm font-medium text-white shadow-sm hover:bg-brand-800 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-brand-600";

function RegisterToggle() {
  const t = useT();
  const [open, setOpen] = useState(false);
  return open
    ? <div className="max-w-2xl space-y-2"><RegisterPatient /><Button variant="ghost" onClick={() => setOpen(false)}>{t("Close")}</Button></div>
    : <Button icon={<UserPlus />} onClick={() => setOpen(true)}>{t("Register a patient")}</Button>;
}

// ---------- patients ----------

export function PatientsPage() {
  const caps = useCaps();
  const t = useT();
  return (
    <div className="space-y-6">
      <BackLink to="/clinic" label={t("Clinic")} />
      <PageHeader icon={<Users />} tone="blue" illustration="patients" tips={[t("Find any patient by name, ID or phone"), t("Register a new patient with consent"), t("Import your old patient list"), t("Merge duplicate records safely")]} title={t("Patients")} description={t("Every registered patient, with visits, follow-ups and balances. Opening a patient's record is logged in the audit trail.")}
        actions={caps?.importPatients ? <Link to="/clinic/patients/import" className="text-sm font-medium text-link hover:underline">{t("Import from a spreadsheet")}</Link> : undefined} />
      <SyntheticNotice />
      {caps?.register ? <RegisterToggle /> : null}
      <PatientRegisterTable />
    </div>
  );
}

function RegisterPatient() {
  const t = useT();
  const navigate = useNavigate();
  const draft = useDraft("register-patient", { givenName: "", familyName: "", dateOfBirth: "", sex: "unknown", phone: "", email: "" });
  const f = draft.value;
  const [reason, setReason] = useState("");
  const [candidates, setCandidates] = useState<DuplicateCandidate[] | null>(null);
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => { draft.set({ ...f, [k]: e.target.value }); setCandidates(null); };
  const s = useSubmit([], t("Patient registered"));
  return (
    <Card title={t("Register a patient")} icon={<UserPlus />} tone="blue">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => {
        try {
          const created = await post<Patient>(`${API}/patients`, { ...f, phone: f.phone || null, email: f.email || null, duplicateOverrideReason: candidates ? reason : null });
          draft.saved();
          navigate(`/clinic/patients/${created.id}`);
        } catch (err) {
          const body = err instanceof ApiError ? (err.body as { code?: string; candidates?: DuplicateCandidate[] } | undefined) : undefined;
          if (body?.code === "POSSIBLE_DUPLICATE" && body.candidates) { setCandidates(body.candidates); return; }
          throw err;
        }
      })}>
        {draft.restored ? <DraftRestored onDiscard={draft.discard} /> : null}
        <div className="grid gap-3 sm:grid-cols-2">
          <TextField label={t("Given name")} value={f.givenName} onChange={set("givenName")} required maxLength={100} />
          <TextField label={t("Family name")} value={f.familyName} onChange={set("familyName")} required maxLength={100} />
          <TextField label={t("Date of birth")} type="date" value={f.dateOfBirth} onChange={set("dateOfBirth")} required />
          <SelectField label={t("Sex")} value={f.sex} onChange={set("sex")}>
            {["female", "male", "other", "unknown"].map((x) => <option key={x} value={x}>{t(x)}</option>)}
          </SelectField>
          <TextField label={t("Phone (optional)")} value={f.phone} onChange={set("phone")} maxLength={32} />
          <TextField label={t("Email (optional)")} type="email" value={f.email} onChange={set("email")} maxLength={200} />
        </div>
        {candidates ? (
          <Alert tone="warning" title={t("This patient may already be registered")}>
            <ul className="mt-2 space-y-1">
              {candidates.map((c) => (
                <li key={c.id}><Link className="font-medium underline" to={`/clinic/patients/${c.id}`}>{c.familyName}, {c.givenName} ({c.mrn})</Link> — {c.reasons.join(", ")}</li>
              ))}
            </ul>
            <div className="mt-3"><TextField label={t("Reason this is a different person")} value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={500} /></div>
          </Alert>
        ) : null}
        <SubmitError error={s.error} />
        <Button type="submit" icon={<UserPlus />} disabled={s.busy}>{candidates ? t("Register anyway") : t("Register")}</Button>
      </form>
    </Card>
  );
}

export function PatientPage() {
  const { patientId } = useParams();
  const caps = useCaps();
  const path = `${API}/patients/${patientId}`;
  const chart = useApi<PatientChart>(path);
  const nav = useApi<{ moduleId: string }[]>("/api/core/navigation?appName=admin-web").data ?? [];
  const c = chart.data;
  const { can } = usePermissions(true);
  const general = nav.some((n) => n.moduleId === "specialty.general") && can("specialty.general.records.read");
  return (
    <div className="space-y-6">
      <BackLink to="/clinic/patients" label="Patients" />
      <QueryState error={chart.error} isPending={chart.isPending} label="patient" />
      {c ? (
        <>
          <PatientHeader chart={c} dental={nav.some((n) => n.moduleId === "specialty.dental")} vision={nav.some((n) => n.moduleId === "specialty.vision")} general={general} canEditPhoto={!!caps?.register} canAskFeedback={!!caps?.manageAppointments} />
          <MergedNotice patient={c.patient} />
          <div className="grid gap-6 xl:grid-cols-[1fr_360px]">
            <div className="space-y-6">
              <Card title="Appointments" icon={<CalendarDays />} tone="violet"><AppointmentTable rows={c.appointments} caps={caps} showPatient={false} /></Card>
              <Card title="Encounters" icon={<Stethoscope />} tone="teal">
                <DataTable caption="Encounters" rows={c.encounters} rowKey={(e) => e.id} empty="No encounters yet."
                  columns={[
                    { header: "Date", cell: (e) => <Link className="font-medium text-link hover:underline" to={`/clinic/encounters/${e.id}`}>{formatDate(e.startedAt)}</Link> },
                    { header: "Practitioner", cell: (e) => e.practitionerName },
                    { header: "Status", cell: (e) => <Badge tone={e.status === "closed" ? "success" : "info"}>{e.status}</Badge> },
                    { header: "Note", cell: (e) => (e.noteStatus === "signed" ? <Badge tone="success">signed</Badge> : e.noteStatus ? <Badge tone="warning">draft</Badge> : "—") },
                  ]} />
              </Card>
              <FollowUpCard rows={c.followUps} invalidate={[path]} canManage={!!caps?.manageFollowUps} />
              {caps?.manageBilling ? <InvoicesCard rows={c.invoices} /> : null}
              {caps?.manageBilling ? (
                <Card title="Treatment estimates" icon={<Receipt />} tone="green" actions={<NewEstimateButton patientId={c.patient.id} />}>
                  <EstimateTable rows={c.estimates} showPatient={false} />
                </Card>
              ) : null}
            </div>
            <div className="space-y-6">
              <AllergyCard patientId={c.patient.id} allergies={c.patient.allergies} invalidate={[path]} canEdit={!!caps?.writeNotes} />
              {general ? <LatestVitalsCard patientId={c.patient.id} /> : null}
              <SpecialtyLinks patientId={c.patient.id} dental={nav.some((n) => n.moduleId === "specialty.dental")} vision={nav.some((n) => n.moduleId === "specialty.vision")} />
              <ConsentCard patient={c.patient} path={path} canManage={!!caps?.manageConsent && !c.patient.mergedIntoId} />
              {!c.patient.mergedIntoId ? (
                <>
                  {caps?.manageAppointments ? <BookAppointment patientId={c.patient.id} invalidate={[path]} /> : null}
                  {caps?.writeNotes ? <WalkIn patientId={c.patient.id} /> : null}
                  {caps?.manageBilling ? <NewInvoice patientId={c.patient.id} /> : null}
                </>
              ) : null}
              <MergedRecordsCard patient={c.patient} path={path} canMerge={!!caps?.mergePatients} />
            </div>
          </div>
        </>
      ) : null}
    </div>
  );
}

/** Who the patient is and what everyone must notice first: allergies, missing consent, money owed; with the common next steps. */
function PatientHeader({ chart: c, dental, vision, general = false, canEditPhoto, canAskFeedback }: { chart: PatientChart; dental: boolean; vision: boolean; general?: boolean; canEditPhoto: boolean; canAskFeedback: boolean }) {
  const t = useT();
  const p = c.patient;
  const allergies = p.allergies.filter((a) => a.status === "active");
  const consented = p.consents.some((x) => x.status === "granted" && x.kind === "treatment");
  const owed = c.invoices.filter((i) => i.status === "issued").reduce((sum, i) => sum + i.balanceMinor, 0);
  const currency = c.invoices[0]?.currency ?? "INR";
  const initials = `${p.givenName[0] ?? ""}${p.familyName[0] ?? ""}`.toUpperCase();
  const next = c.appointments.filter((a) => a.status === "booked" && new Date(a.startsAt) > new Date()).sort((x, y) => x.startsAt.localeCompare(y.startsAt))[0];
  return (
    <section aria-label={t("Patient")} className="overflow-hidden rounded-2xl border border-border bg-surface-raised shadow-[var(--shadow-card)]">
      <div className="flex flex-wrap items-start gap-5 p-6">
        <PatientPhoto patientId={p.id} version={p.photoUpdatedAt ?? null} initials={initials} canEdit={canEditPhoto && !p.mergedIntoId} invalidate={[`${API}/patients/${p.id}`]} />
        <div className="min-w-0 flex-1">
          <h1 className="text-2xl font-semibold tracking-tight">{p.givenName} {p.familyName}</h1>
          <dl className="mt-2 flex flex-wrap gap-x-6 gap-y-1 text-sm">
            <div className="flex gap-1.5"><dt className="text-text-muted">{t("Patient ID")}</dt><dd className="font-medium tabular-nums">{p.mrn}</dd></div>
            <div className="flex gap-1.5"><dt className="text-text-muted">{t("Age")}</dt><dd className="font-medium">{ageOf(p.dateOfBirth)} · {p.sex}</dd></div>
            <div className="flex gap-1.5"><dt className="text-text-muted">{t("Born")}</dt><dd className="font-medium">{dateOnly(p.dateOfBirth)}</dd></div>
            {p.phone ? <div className="flex gap-1.5"><dt className="text-text-muted">{t("Phone")}</dt><dd className="font-medium">{p.phone}</dd></div> : null}
            {p.email ? <div className="flex gap-1.5"><dt className="text-text-muted">{t("Email")}</dt><dd className="font-medium">{p.email}</dd></div> : null}
            {next ? <div className="flex gap-1.5"><dt className="text-text-muted">{t("Next visit")}</dt><dd className="font-medium">{formatDate(next.startsAt)}</dd></div> : null}
          </dl>
          <ul className="mt-3 flex flex-wrap gap-2" aria-label={t("Alerts")}>
            {allergies.length ? (
              <li className="inline-flex items-center gap-1.5 rounded-full bg-danger-50 px-3 py-1 text-xs font-semibold text-danger-text">
                <AlertTriangle className="h-3.5 w-3.5" aria-hidden="true" />{t("Allergies")}: {allergies.map((a) => a.substance).join(", ")}
              </li>
            ) : <li className="inline-flex items-center rounded-full bg-surface-sunken px-3 py-1 text-xs text-text-muted">{t("No allergies recorded")}</li>}
            {!consented ? <li className="inline-flex items-center gap-1.5 rounded-full bg-warning-50 px-3 py-1 text-xs font-semibold text-warning-text">{t("No consent to treatment")}</li> : null}
            {owed > 0 ? <li className="inline-flex items-center gap-1.5 rounded-full bg-warning-50 px-3 py-1 text-xs font-semibold text-warning-text">{t("Balance due {amount}", { amount: money(owed, currency) })}</li> : null}
            {p.mergedIntoId ? <li className="inline-flex items-center rounded-full bg-surface-sunken px-3 py-1 text-xs font-semibold">{t("Merged record")}</li> : null}
            {general ? <ConditionChips patientId={p.id} /> : null}
          </ul>
        </div>
        <div className="flex flex-wrap gap-2" data-print="hide">
          {dental ? <Link to={`/clinic/dental/patients/${p.id}`} className={quickActionPrimary}>{t("Dental chart")}</Link> : null}
          {vision ? <Link to={`/clinic/vision/patients/${p.id}`} className={quickActionPrimary}>{t("Eye record")}</Link> : null}
          {general ? <Link to={`/clinic/general/patients/${p.id}`} className={quickActionPrimary}>{t("Vitals & certificates")}</Link> : null}
          {canAskFeedback && !p.mergedIntoId && c.encounters.length ? <FeedbackButton patientId={p.id} /> : null}
        </div>
      </div>
    </section>
  );
}

/** What the patient signs for each kind of consent (short forms of the consent texts in docs/pilot/templates; review with counsel). */
function consentStatement(kind: string, clinic: string, t: (s: string, v?: Record<string, string | number>) => string): string {
  switch (kind) {
    case "treatment":
      return t("I agree to be examined and treated by the dentists and staff of {clinic}. Before any treatment beyond an examination and cleaning, the treatment, its alternatives, risks and cost will be explained to me, and I can ask questions. I can withdraw this consent at any time.", { clinic });
    case "data-processing":
      return t("I have read, or had explained to me, the privacy notice of {clinic}. I agree that my personal and health information may be used to provide and record my care and to manage my appointments and bills. I can withdraw this consent; some records must still be kept by law.", { clinic });
    default:
      return t("I agree that {clinic} may send me appointment and check-up reminders on my mobile number. The messages contain no health details. I can stop them at any time.", { clinic });
  }
}

function ConsentCard({ patient, path, canManage }: { patient: Patient; path: string; canManage: boolean }) {
  const [kind, setKind] = useState("treatment");
  const [note, setNote] = useState("");
  const s = useSubmit([path], "Consent recorded");
  const w = useSubmit([path], "Consent withdrawn");
  const active = patient.consents.filter((c) => c.status === "granted");
  const t = useT();
  const signatures = useSignatures(patient.id).data ?? [];
  const clinicName = useApi<{ displayName: string }>("/api/core/tenancy/brand").data?.displayName ?? t("the clinic");
  return (
    <Card title="Consent" icon={<BadgeCheck />} tone="green">
      {!active.some((c) => c.kind === "treatment") ? <Alert tone="warning" title="No consent to treatment recorded">An encounter cannot be started until it is recorded.</Alert> : null}
      <ul className="my-3 space-y-2 text-sm">
        {patient.consents.map((c) => (
          <li key={c.id} className="flex flex-wrap items-center justify-between gap-2">
            <span className="flex flex-col gap-1">
              <span><Badge tone={c.status === "granted" ? "success" : "neutral"}>{c.kind}</Badge> <span className="text-text-muted">{c.status} {day(c.withdrawnAt ?? c.grantedAt)}</span></span>
              {signatures.find((x) => x.subjectKind === "consent" && x.subjectId === c.id)
                ? <SignedMark patientId={patient.id} sig={signatures.find((x) => x.subjectKind === "consent" && x.subjectId === c.id)!} />
                : c.status === "granted" && !patient.mergedIntoId
                  ? <SignButton patientId={patient.id} subjectKind="consent" subjectId={c.id} statement={consentStatement(c.kind, clinicName, t)}
                      defaultSigner={`${patient.givenName} ${patient.familyName}`} invalidate={[path]} label={t("Patient signs")} />
                  : null}
            </span>
            {canManage && c.status === "granted"
              ? <Button variant="ghost" disabled={w.busy} onClick={() => void w.run(null, () => post(`${path}/consents/${c.id}/withdraw`, {}))}>Withdraw</Button> : null}
          </li>
        ))}
      </ul>
      <SubmitError error={w.error} />
      {canManage ? (
        <form className="space-y-2" onSubmit={(e) => void s.run(e, () => post(`${path}/consents`, { kind, note: note || null }))}>
          <SelectField label="Record consent" value={kind} onChange={(e) => setKind(e.target.value)}>
            <option value="treatment">Treatment</option><option value="data-processing">Data processing</option><option value="communication">Communication</option>
          </SelectField>
          <TextField label="Note (optional)" value={note} onChange={(e) => setNote(e.target.value)} maxLength={500} />
          <SubmitError error={s.error} />
          <Button type="submit" variant="secondary" disabled={s.busy}>Record</Button>
        </form>
      ) : null}
    </Card>
  );
}

function BookAppointment({ patientId, invalidate }: { patientId: string; invalidate: string[] }) {
  const practitioners = useApi<Practitioner[]>(`${API}/practitioners`);
  const [practitioner, setPractitioner] = useState("");
  const [start, setStart] = useState("");
  const [minutes, setMinutes] = useState("");
  const [reason, setReason] = useState("");
  const [outside, setOutside] = useState<string | null>(null);
  const [outsideReason, setOutsideReason] = useState("");
  const s = useSubmit(invalidate, "Appointment booked");
  const chosen = practitioner || practitioners.data?.[0]?.id || "";
  if (practitioners.data?.length === 0) {
    return <Card title="Book an appointment" icon={<CalendarDays />} tone="violet"><EmptyState illustration="patients" icon={<Stethoscope />} title="No practitioners yet" description="Add practitioners under Clinic → Practitioners." /></Card>;
  }
  return (
    <Card title="Book an appointment" icon={<CalendarDays />} tone="violet">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => {
        try {
          await post(`${API}/appointments`, {
            patientId, practitionerId: chosen, startsAt: new Date(start).toISOString(), minutes: minutes ? Number(minutes) : null, reason: reason || null,
            outsideHoursReason: outside ? outsideReason : null,
          });
          setOutside(null);
          setOutsideReason("");
        } catch (err) {
          const body = err instanceof ApiError ? (err.body as { code?: string } | undefined) : undefined;
          if (body?.code === "OUTSIDE_HOURS" && !outside) { setOutside(err instanceof Error ? err.message : "Outside working hours."); return; }
          throw err;
        }
      })}>
        <SelectField label="Practitioner" value={chosen} onChange={(e) => { setPractitioner(e.target.value); setOutside(null); }}>
          {(practitioners.data ?? []).map((p) => <option key={p.id} value={p.id}>{p.displayName} · {p.specialty}</option>)}
        </SelectField>
        <TextField label="Start" type="datetime-local" value={start} onChange={(e) => { setStart(e.target.value); setOutside(null); }} required />
        <TextField label="Length (minutes)" type="number" min={5} max={480} value={minutes} onChange={(e) => setMinutes(e.target.value)} hint="Empty = clinic default" />
        <TextField label="Reason (optional)" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} />
        {outside ? (
          <Alert tone="warning" title="Outside working hours">
            <p>{outside}</p>
            <TextField label="Why book anyway?" value={outsideReason} onChange={(e) => setOutsideReason(e.target.value)} maxLength={300} required />
          </Alert>
        ) : null}
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Plus />} disabled={s.busy || !chosen || (!!outside && !outsideReason.trim())}>{outside ? "Book anyway" : "Book"}</Button>
      </form>
    </Card>
  );
}

function WalkIn({ patientId }: { patientId: string }) {
  const practitioners = useApi<Practitioner[]>(`${API}/practitioners`);
  const [practitioner, setPractitioner] = useState("");
  const navigate = useNavigate();
  const s = useSubmit([]);
  const chosen = practitioner || practitioners.data?.[0]?.id || "";
  return (
    <Card title="Walk-in encounter" icon={<Stethoscope />} tone="teal">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => {
        const enc = await post<Encounter>(`${API}/encounters`, { patientId, practitionerId: chosen });
        navigate(`/clinic/encounters/${enc.id}`);
      })}>
        <SelectField label="Practitioner" value={chosen} onChange={(e) => setPractitioner(e.target.value)}>
          {(practitioners.data ?? []).map((p) => <option key={p.id} value={p.id}>{p.displayName}</option>)}
        </SelectField>
        <SubmitError error={s.error} />
        <Button type="submit" variant="secondary" disabled={s.busy || !chosen}>Start encounter</Button>
      </form>
    </Card>
  );
}

// ---------- appointments ----------

function AppointmentTable({ rows, caps, showPatient = true }: { rows: Appointment[]; caps: ClinicCapabilities | undefined; showPatient?: boolean }) {
  const t = useT();
  return (
    <DataTable caption={t("Appointments")} rows={rows} rowKey={(a) => a.id}
      empty={<EmptyState illustration="calendar" icon={<CalendarDays />} title={t("No appointments")} />}
      columns={[
        { header: t("Time"), cell: (a) => <span>{showPatient ? time(a.startsAt) : formatDate(a.startsAt)}</span> },
        ...(showPatient ? [{ header: t("Patient"), cell: (a: Appointment) => (
          <span className="flex items-center gap-2.5"><Initials name={a.patientName} />
            <Link className="font-medium text-link hover:underline" to={`/clinic/patients/${a.patientId}`}>{a.patientName}</Link></span>) }] : []),
        { header: t("Practitioner"), cell: (a) => a.practitionerName },
        { header: t("Status"), cell: (a) => <Badge tone={apptTone(a.status)}>{t(a.status)}</Badge> },
        { header: t("Actions"), cell: (a) => <AppointmentActions a={a} caps={caps} /> },
      ]} />
  );
}

function AppointmentActions({ a, caps }: { a: Appointment; caps: ClinicCapabilities | undefined }) {
  const t = useT();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const s = useSubmit([]);
  const [cancelling, setCancelling] = useState(false);
  const [reason, setReason] = useState("");
  const act = (action: string, body: unknown = {}) =>
    void s.run(null, () => post(`${API}/appointments/${a.id}/${action}`, body)).then(async (ok) => { if (ok) await qc.invalidateQueries(); });
  if (a.encounterId) return <Link className="text-sm font-medium text-link hover:underline" to={`/clinic/encounters/${a.encounterId}`}>{t("Open encounter")}</Link>;
  return (
    <div className="flex flex-wrap items-center gap-2">
      {caps?.manageAppointments && a.status === "booked" ? <Button variant="secondary" icon={<LogIn />} disabled={s.busy} onClick={() => act("check-in")}>{t("Check in")}</Button> : null}
      {caps?.writeNotes && a.status === "checked-in" ? (
        <Button icon={<Stethoscope />} disabled={s.busy} onClick={() => void s.run(null, async () => {
          const enc = await post<Encounter>(`${API}/encounters`, { appointmentId: a.id });
          navigate(`/clinic/encounters/${enc.id}`);
        })}>{t("Start encounter")}</Button>
      ) : null}
      {caps?.manageAppointments && a.status === "booked" && new Date(a.startsAt) > new Date() ? <WhatsAppButton patientId={a.patientId} kind="appointment" id={a.id} /> : null}
      {caps?.manageAppointments && a.status === "booked" && new Date(a.startsAt) <= new Date()
        ? <Button variant="ghost" disabled={s.busy} onClick={() => act("no-show")}>{t("No-show")}</Button> : null}
      {caps?.manageAppointments && (a.status === "booked" || a.status === "checked-in") ? (
        cancelling ? (
          <form className="flex items-end gap-2" onSubmit={(e) => { e.preventDefault(); act("cancel", { reason }); }}>
            <TextField label={t("Reason")} value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={500} />
            <Button type="submit" variant="danger" disabled={s.busy}>{t("Cancel appointment")}</Button>
          </form>
        ) : <Button variant="ghost" onClick={() => setCancelling(true)}>{t("Cancel…")}</Button>
      ) : null}
      <SubmitError error={s.error} />
    </div>
  );
}

export function AppointmentsPage() {
  const caps = useCaps();
  const [date, setDate] = useState(() => new Date().toLocaleDateString("sv"));
  const [practitioner, setPractitioner] = useState("");
  const practitioners = useApi<Practitioner[]>(`${API}/practitioners`);
  const start = new Date(`${date}T00:00:00`);
  const end = new Date(start);
  end.setDate(end.getDate() + 1);
  const list = useApi<Appointment[]>(`${API}/appointments?from=${encodeURIComponent(start.toISOString())}&to=${encodeURIComponent(end.toISOString())}${practitioner ? `&practitionerId=${practitioner}` : ""}`);
  return (
    <div className="space-y-6">
      <BackLink to="/clinic" label="Clinic" />
      <PageHeader icon={<CalendarDays />} tone="violet" illustration="calendar" tips={["Check patients in as they arrive", "Start the visit from here", "Mark no-shows and cancellations", "Export the day to a spreadsheet"]} title="Appointments" description="The day's schedule. A practitioner can never be double-booked: the database refuses overlapping appointments."
        actions={<ExportButton fileName={`appointments-${date}.csv`} header={["Time", "Patient", "Patient ID", "Practitioner", "Reason", "Status"]}
          rows={(list.data ?? []).map((a) => [time(a.startsAt), a.patientName, a.mrn, a.practitionerName, a.reason ?? "", a.status])} />} />
      <Card title="Schedule" icon={<CalendarDays />} tone="violet">
        <div className="mb-4 grid gap-3 sm:grid-cols-2">
          <TextField label="Day" type="date" value={date} onChange={(e) => setDate(e.target.value)} />
          <SelectField label="Practitioner" value={practitioner} onChange={(e) => setPractitioner(e.target.value)}>
            <option value="">Everyone</option>
            {(practitioners.data ?? []).map((p) => <option key={p.id} value={p.id}>{p.displayName}</option>)}
          </SelectField>
        </div>
        <QueryState error={list.error} isPending={list.isPending} label="appointments" />
        {list.data ? <AppointmentTable rows={list.data} caps={caps} /> : null}
      </Card>
      <HelpPanel title="Booking">Book from the patient's record. Check patients in when they arrive; the practitioner then starts the encounter.</HelpPanel>
    </div>
  );
}

// ---------- encounter ----------

export function EncounterPage() {
  const { encounterId } = useParams();
  const caps = useCaps();
  const me = useApi<{ userId: string | null }>("/api/core/identity/me").data?.userId;
  const path = `${API}/encounters/${encounterId}`;
  const enc = useApi<Encounter>(path);
  const e = enc.data;
  const draft = e?.notes.find((n) => n.status === "draft");
  const latestSigned = e?.notes.find((n) => n.status === "signed");
  const invalidate = [path];
  const close = useSubmit(invalidate, "Encounter closed");
  const amend = useSubmit(invalidate, "Amendment started");
  const [reason, setReason] = useState("");
  return (
    <div className="space-y-6">
      {e ? <BackLink to={`/clinic/patients/${e.patientId}`} label={`${e.patientName} (${e.mrn})`} /> : null}
      <QueryState error={enc.error} isPending={enc.isPending} label="encounter" />
      {e ? (
        <>
          <PageHeader icon={<Stethoscope />} tone="teal" title={`Encounter · ${e.patientName}`}
            actions={latestSigned && !draft ? <PdfButton path={`${path}/summary.pdf`} fileName={`visit-${e.mrn}.pdf`} label="Visit summary PDF" /> : undefined}
            description={<span className="flex flex-wrap items-center gap-2">{formatDate(e.startedAt)} · {e.practitionerName} · <Badge tone={e.status === "closed" ? "success" : "info"}>{e.status}</Badge></span>} />
          <div className="grid gap-6 xl:grid-cols-[1fr_360px]">
            <div className="space-y-6">
              {draft && caps?.writeNotes ? <NoteEditor note={draft} path={path} invalidate={invalidate} /> : null}
              {!draft && !latestSigned && caps?.writeNotes && e.status === "open" ? <NoteEditor note={null} path={path} invalidate={invalidate} /> : null}
              {draft && caps?.signNotes ? (
                e.practitionerUserId === me
                  ? <SignNote path={path} invalidate={invalidate} />
                  : <Alert tone="info" title={`Waiting for ${e.practitionerName} to sign`}>Only the encounter's practitioner can sign its note.</Alert>
              ) : null}
              <PrescriptionSection encounterId={e.id} open={e.status === "open"} prescriptions={e.prescriptions} allergies={e.allergies}
                canWrite={!!caps?.prescribe} canSign={!!caps?.signNotes} isPractitioner={e.practitionerUserId === me} invalidate={invalidate} />
              {e.notes.filter((n) => n.status === "signed").map((n) => (
                <Card key={n.id} title={`Note · version ${n.version}`} icon={<FileText />} tone="slate"
                  actions={n.superseded ? <Badge>Superseded by an amendment</Badge> : <Badge tone="success">Signed</Badge>}
                  description={`Signed by ${n.signedByName ?? "—"} on ${formatDate(n.signedAt)} — “${n.signatureMeaning}”${n.amendmentReason ? ` · amendment: ${n.amendmentReason}` : ""}`}>
                  <SoapView n={n} />
                  <p className="mt-3 text-xs text-text-muted">Signature <code title={n.signatureSha256 ?? ""}>{n.signatureSha256?.slice(0, 16)}…</code></p>
                </Card>
              ))}
            </div>
            <div className="space-y-6">
              <AllergyCard patientId={e.patientId} allergies={e.allergies} invalidate={invalidate} canEdit={!!caps?.writeNotes} />
              {e.status === "open" && caps?.writeNotes ? (
                <Card title="Finish" icon={<BadgeCheck />} tone="green">
                  <p className="mb-3 text-sm text-text-muted">An encounter can be closed once its note is signed.</p>
                  <SubmitError error={close.error} />
                  <Button disabled={close.busy || !latestSigned || !!draft} onClick={() => void close.run(null, () => post(`${path}/close`, {}))}>Close encounter</Button>
                </Card>
              ) : null}
              {latestSigned && !draft && caps?.writeNotes ? (
                <Card title="Amend the note" icon={<RotateCcw />}>
                  <form className="space-y-2" onSubmit={(ev) => void amend.run(ev, () => post(`${path}/note/amend`, { reason }))}>
                    <TextField label="Reason for the amendment" value={reason} onChange={(ev) => setReason(ev.target.value)} required maxLength={1000} />
                    <SubmitError error={amend.error} />
                    <Button type="submit" variant="secondary" disabled={amend.busy}>Start amendment</Button>
                  </form>
                </Card>
              ) : null}
              <FollowUpCard rows={e.followUps} invalidate={invalidate} canManage={!!caps?.manageFollowUps} patientId={e.patientId} encounterId={e.id} />
              {caps?.manageBilling ? <NewInvoice patientId={e.patientId} encounterId={e.id} /> : null}
            </div>
          </div>
        </>
      ) : null}
    </div>
  );
}

function SoapView({ n }: { n: { subjective: string; objective: string; assessment: string; plan: string } }) {
  return (
    <dl className="grid gap-4 text-sm sm:grid-cols-2">
      {([["Subjective", n.subjective], ["Objective", n.objective], ["Assessment", n.assessment], ["Plan", n.plan]] as const).map(([label, text]) => (
        <div key={label}>
          <dt className="text-xs font-medium uppercase tracking-wide text-text-muted">{label}</dt>
          <dd className="mt-1 whitespace-pre-wrap">{text || "—"}</dd>
        </div>
      ))}
    </dl>
  );
}

function NoteEditor({ note, path, invalidate }: { note: Encounter["notes"][number] | null; path: string; invalidate: string[] }) {
  const draft = useDraft(`note:${path}`, { subjective: note?.subjective ?? "", objective: note?.objective ?? "", assessment: note?.assessment ?? "", plan: note?.plan ?? "" });
  const f = draft.value;
  const s = useSubmit(invalidate, "Note saved");
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => draft.set({ ...f, [k]: e.target.value });
  return (
    <Card title={note ? `Note · version ${note.version} (draft)` : "Clinical note"} icon={<PenLine />} tone="teal" actions={<Badge tone="warning">Draft · not signed</Badge>}
      description={note?.amendmentReason ? `Amendment: ${note.amendmentReason}` : "Written by the clinician. It becomes part of the record only when the practitioner signs it."}>
      <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => { await put(`${path}/note`, f); draft.saved(); })}>
        {draft.restored ? <DraftRestored onDiscard={draft.discard} /> : null}
        <TextAreaField label="Subjective" value={f.subjective} onChange={set("subjective")} rows={3} />
        <TextAreaField label="Objective" value={f.objective} onChange={set("objective")} rows={3} />
        <TextAreaField label="Assessment" value={f.assessment} onChange={set("assessment")} rows={3} />
        <TextAreaField label="Plan" value={f.plan} onChange={set("plan")} rows={3} />
        <SubmitError error={s.error} />
        <div className="flex items-center gap-3">
          <Button type="submit" disabled={s.busy}>Save draft</Button>
          {draft.dirty ? <span className="text-xs text-text-muted">Unsaved changes · kept in this tab</span> : null}
        </div>
      </form>
    </Card>
  );
}

function SignNote({ path, invalidate }: { path: string; invalidate: string[] }) {
  const [meaning, setMeaning] = useState("Reviewed and approved");
  const s = useSubmit(invalidate, "Note signed");
  const code = s.error?.body && typeof s.error.body === "object" ? (s.error.body as { code?: string }).code : undefined;
  return (
    <div className="rounded-lg border border-border bg-surface-sunken p-4" role="group" aria-label="Electronic signature">
      <h3 className="flex items-center gap-2 font-semibold"><PenLine className="size-4" /> Sign the note</h3>
      <p className="mt-1 text-sm text-text-muted">Save the draft first. Once signed, the note cannot be changed; corrections are signed amendments.</p>
      {code === "REAUTH_REQUIRED" ? (
        <div className="mt-3"><Alert tone="warning" title="Sign in again to sign">
          Signing needs a multi-factor sign-in within the last 5 minutes.
          <div className="mt-2"><a className="font-medium text-link underline" href={loginUrl(window.location.pathname, true)}>Sign in again</a></div>
        </Alert></div>
      ) : null}
      <form className="mt-3 flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => post(`${path}/note/sign`, { signatureMeaning: meaning }))}>
        <div className="min-w-64 flex-1"><TextField label="Meaning of signature" value={meaning} onChange={(e) => setMeaning(e.target.value)} required maxLength={200} /></div>
        <Button type="submit" icon={<PenLine />} disabled={s.busy}>Sign</Button>
        {code !== "REAUTH_REQUIRED" ? <div className="w-full"><SubmitError error={s.error} /></div> : null}
      </form>
    </div>
  );
}

// ---------- follow-ups ----------

function FollowUpCard({ rows, invalidate, canManage, patientId, encounterId }: { rows: FollowUp[]; invalidate: string[]; canManage: boolean; patientId?: string; encounterId?: string }) {
  return (
    <Card title="Follow-ups" icon={<ListTodo />} tone="amber">
      <FollowUpList rows={rows} invalidate={invalidate} canManage={canManage} />
      {canManage && patientId ? <NewFollowUp patientId={patientId} encounterId={encounterId} invalidate={invalidate} /> : null}
    </Card>
  );
}

function FollowUpList({ rows, invalidate, canManage, showPatient = false }: { rows: FollowUp[]; invalidate: string[]; canManage: boolean; showPatient?: boolean }) {
  if (rows.length === 0) return <p className="text-sm text-text-muted">No follow-ups.</p>;
  return (
    <ul className="space-y-3">
      {rows.map((f) => <li key={f.id}><FollowUpRow f={f} invalidate={invalidate} canManage={canManage} showPatient={showPatient} /></li>)}
    </ul>
  );
}

function FollowUpRow({ f, invalidate, canManage, showPatient }: { f: FollowUp; invalidate: string[]; canManage: boolean; showPatient: boolean }) {
  const [outcome, setOutcome] = useState("");
  const s = useSubmit(invalidate, "Follow-up updated");
  return (
    <div className="rounded-lg border border-border p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="font-medium">{f.description}</span>
        {f.status !== "open" ? <Badge tone="success">{f.status}</Badge> : f.overdue ? <Badge tone="danger">Overdue · {dateOnly(f.dueOn)}</Badge> : <Badge>Due {dateOnly(f.dueOn)}</Badge>}
      </div>
      <p className="mt-1 text-xs text-text-muted">
        {showPatient ? <><Link className="text-link hover:underline" to={`/clinic/patients/${f.patientId}`}>{f.patientName}</Link> · </> : null}
        {f.assignedToName ? `Assigned to ${f.assignedToName}` : "Unassigned"}{f.outcome ? ` · Outcome: ${f.outcome}` : ""}
      </p>
      {canManage && f.status === "open" ? (
        <form className="mt-2 flex flex-wrap items-end gap-2" onSubmit={(e) => void s.run(e, () => post(`${API}/follow-ups/${f.id}/complete`, { outcome, cancelled: false }))}>
          <div className="min-w-56 flex-1"><TextField label="Outcome" value={outcome} onChange={(e) => setOutcome(e.target.value)} required maxLength={1000} /></div>
          <Button type="submit" variant="secondary" disabled={s.busy}>Mark done</Button>
          <Button variant="ghost" disabled={s.busy || !outcome} onClick={() => void s.run(null, () => post(`${API}/follow-ups/${f.id}/complete`, { outcome, cancelled: true }))}>Cancel it</Button>
          <div className="w-full"><SubmitError error={s.error} /></div>
        </form>
      ) : null}
    </div>
  );
}

function NewFollowUp({ patientId, encounterId, invalidate }: { patientId: string; encounterId?: string; invalidate: string[] }) {
  const [description, setDescription] = useState("");
  const [dueOn, setDueOn] = useState("");
  const s = useSubmit(invalidate, "Follow-up added");
  return (
    <form className="mt-4 space-y-2 rounded-lg border border-dashed border-border p-3" onSubmit={(e) => void s.run(e, () => post(`${API}/follow-ups`, { patientId, encounterId: encounterId ?? null, description, dueOn, assignedTo: null }))}>
      <TextField label="New follow-up" value={description} onChange={(e) => setDescription(e.target.value)} required maxLength={1000} />
      <TextField label="Due" type="date" value={dueOn} onChange={(e) => setDueOn(e.target.value)} required />
      <SubmitError error={s.error} />
      <Button type="submit" variant="secondary" icon={<ClipboardPlus />} disabled={s.busy}>Add follow-up</Button>
    </form>
  );
}

export function FollowUpsPage() {
  const caps = useCaps();
  const [mine, setMine] = useState(false);
  const path = `${API}/follow-ups?status=open${mine ? "&mine=true" : ""}`;
  const list = useApi<FollowUp[]>(path);
  return (
    <div className="space-y-6">
      <BackLink to="/clinic" label="Clinic" />
      <PageHeader icon={<ListTodo />} tone="amber" illustration="documents" tips={["Calls and checks still to do", "Due dates and overdue items", "Complete or cancel with a note"]} title="Follow-ups" description="Open follow-up tasks, soonest first." />
      <Card title="Open follow-ups" icon={<ListTodo />} tone="amber" actions={<Button variant="secondary" onClick={() => setMine(!mine)}>{mine ? "Show everyone's" : "Show mine only"}</Button>}>
        <QueryState error={list.error} isPending={list.isPending} label="follow-ups" />
        {list.data ? <FollowUpList rows={list.data} invalidate={[path]} canManage={!!caps?.manageFollowUps} showPatient /> : null}
      </Card>
    </div>
  );
}

// ---------- billing ----------

function InvoicesCard({ rows }: { rows: InvoiceSummary[] }) {
  return (
    <Card title="Invoices" icon={<Receipt />} tone="green">
      <InvoiceTable rows={rows} showPatient={false} />
    </Card>
  );
}

/** What an invoice is, for people: draft, due, partly paid, paid or void. */
export function invoiceState(i: { status: string; totalMinor: number; paidMinor: number; balanceMinor: number }): { label: string; tone: "amber" | "blue" | "indigo" | "green" | "slate"; icon: ReactNode } {
  if (i.status === "draft") return { label: "Draft", tone: "amber", icon: <PenLine className="size-3.5" /> };
  if (i.status === "void") return { label: "Void", tone: "slate", icon: <RotateCcw className="size-3.5" /> };
  if (i.balanceMinor <= 0) return { label: "Paid", tone: "green", icon: <CheckCircle2 className="size-3.5" /> };
  if (i.paidMinor > 0) return { label: "Part paid", tone: "indigo", icon: <Clock className="size-3.5" /> };
  return { label: "Due", tone: "blue", icon: <Wallet className="size-3.5" /> };
}

const STATE_CHIP: Record<string, string> = {
  amber: "border-amber-700/25 bg-amber-50 text-amber-700", blue: "border-blue-700/25 bg-blue-50 text-blue-700", indigo: "border-indigo-700/25 bg-indigo-50 text-indigo-700",
  green: "border-green-700/25 bg-green-50 text-green-700", slate: "border-slate-700/25 bg-slate-50 text-slate-700",
};
const STATE_BAR: Record<string, string> = { amber: "bg-amber-500", blue: "bg-blue-500", indigo: "bg-indigo-500", green: "bg-green-600", slate: "bg-slate-400" };

export function InvoiceStateChip({ invoice }: { invoice: { status: string; totalMinor: number; paidMinor: number; balanceMinor: number } }) {
  const t = useT();
  const st = invoiceState(invoice);
  return <span className={`inline-flex items-center gap-1 whitespace-nowrap rounded-full border px-2 py-0.5 text-xs font-medium ${STATE_CHIP[st.tone]}`}>{st.icon}{t(st.label)}</span>;
}

/** Invoices as rows people can scan: who, how much, how much is paid (a bar), and where it stands. */
export function InvoiceTable({ rows, showPatient = true }: { rows: InvoiceSummary[]; showPatient?: boolean }) {
  const t = useT();
  if (rows.length === 0) return <p className="rounded-lg border border-dashed border-border p-6 text-center text-sm text-text-muted">{t("No invoices.")}</p>;
  return (
    <ul aria-label={t("Invoices")} className="divide-y divide-border overflow-hidden rounded-xl border border-border">
      {rows.map((i) => {
        const st = invoiceState(i);
        const pct = i.totalMinor > 0 ? Math.min(100, Math.round((i.paidMinor / i.totalMinor) * 100)) : 0;
        return (
          <li key={i.id} className="group relative flex flex-wrap items-center gap-x-4 gap-y-2 bg-surface px-4 py-3 transition hover:bg-surface-sunken">
            <span aria-hidden className={`absolute inset-y-0 left-0 w-1 ${STATE_BAR[st.tone]}`} />
            {showPatient ? <Avatar name={i.patientName} /> : <span aria-hidden className={`grid size-9 place-items-center rounded-lg ${STATE_CHIP[st.tone]}`}><Receipt className="size-4" /></span>}
            <div className="min-w-0 flex-1 basis-48">
              <Link className="font-mono text-sm font-semibold text-link hover:underline after:absolute after:inset-0" to={`/clinic/billing/${i.id}`}>{i.number}</Link>
              <p className="truncate text-sm text-text-muted">{showPatient ? <>{i.patientName} <span className="text-xs">· {i.mrn}</span> · </> : null}{new Date(i.createdAt).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "numeric" })}</p>
            </div>
            <div className="w-40 max-sm:order-last max-sm:w-full">
              {i.status === "issued" ? <>
                <div className="flex justify-between text-xs text-text-muted"><span>{t("Paid {p}%", { p: pct })}</span>{i.balanceMinor > 0 ? <span className="font-medium text-text">{t("{amount} due", { amount: money(i.balanceMinor, i.currency) })}</span> : null}</div>
                <div className="mt-1 h-1.5 overflow-hidden rounded-full bg-surface-sunken ring-1 ring-border" role="progressbar" aria-label={t("Paid")} aria-valuenow={pct} aria-valuemin={0} aria-valuemax={100}>
                  <div className={`h-full rounded-full ${STATE_BAR[st.tone]}`} style={{ width: `${pct}%` }} />
                </div>
              </> : <p className="text-xs text-text-muted">{i.status === "draft" ? t("Not issued yet") : t("Cancelled")}</p>}
            </div>
            <span className="w-28 text-right font-semibold tabular-nums">{money(i.totalMinor, i.currency)}</span>
            <span className="w-24 text-right"><InvoiceStateChip invoice={i} /></span>
          </li>
        );
      })}
    </ul>
  );
}

function NewInvoice({ patientId, encounterId }: { patientId: string; encounterId?: string }) {
  const navigate = useNavigate();
  const s = useSubmit([]);
  return (
    <Card title="Bill this patient" icon={<Receipt />} tone="green">
      <SubmitError error={s.error} />
      <Button variant="secondary" icon={<Plus />} disabled={s.busy} onClick={() => void s.run(null, async () => {
        const inv = await post<Invoice>(`${API}/invoices`, { patientId, encounterId: encounterId ?? null, lines: [] });
        navigate(`/clinic/billing/${inv.id}`);
      })}>New invoice</Button>
    </Card>
  );
}


/** Parses an amount typed in major units ("120.50") into minor units, or null. */
export function toMinor(text: string): number | null {
  if (!/^\d{1,9}([.,]\d{1,2})?$/.test(text.trim())) return null;
  const [whole, frac = ""] = text.trim().replace(",", ".").split(".");
  return Number(whole) * 100 + Number(frac.padEnd(2, "0"));
}


export function ReceiptPage() {
  const { invoiceId, paymentId } = useParams();
  const r = useApi<ReceiptData>(`${API}/invoices/${invoiceId}/payments/${paymentId}/receipt`);
  const d = r.data;
  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between print:hidden">
        <BackLink to={`/clinic/billing/${invoiceId}`} label="Invoice" />
        <span className="flex flex-wrap items-start gap-2">
          <PdfButton path={`${API}/invoices/${invoiceId}/payments/${paymentId}/receipt.pdf`} fileName={`${d?.receiptNumber ?? "receipt"}.pdf`} />
          <Button variant="secondary" icon={<Printer />} onClick={() => window.print()}>Print view</Button>
        </span>
      </div>
      <QueryState error={r.error} isPending={r.isPending} label="receipt" />
      {d ? (
        <article className="mx-auto max-w-xl rounded-xl border border-border bg-surface-raised p-8 shadow-sm print:border-0 print:shadow-none" aria-label="Receipt">
          <header className="flex items-start justify-between border-b border-border pb-4">
            <div>
              <h2 className="text-xl font-semibold">Receipt</h2>
              <p className="font-mono text-sm">{d.receiptNumber}</p>
            </div>
            <div className="text-right text-sm text-text-muted">
              <p>{formatDate(d.receivedAt)}</p>
              <p>Invoice {d.invoiceNumber}</p>
            </div>
          </header>
          <dl className="mt-4 grid grid-cols-2 gap-2 text-sm">
            <Row label="Patient">{d.patientName} ({d.mrn})</Row>
            <Row label="Method">{d.method}{d.reference ? ` · ${d.reference}` : ""}</Row>
            <Row label="Received by">{d.receivedByName ?? "—"}</Row>
          </dl>
          <table className="mt-6 w-full text-sm">
            <caption className="sr-only">Invoice lines</caption>
            <thead><tr className="border-b border-border text-left text-text-muted"><th className="py-1 font-medium">Item</th><th className="py-1 text-right font-medium">Amount</th></tr></thead>
            <tbody>
              {d.lines.map((l) => <tr key={l.id} className="border-b border-border"><td className="py-1">{l.description} × {l.quantity}</td><td className="py-1 text-right">{money(l.amountMinor, d.currency)}</td></tr>)}
            </tbody>
          </table>
          <dl className="mt-4 space-y-1 text-sm">
            <Total label="Invoice total">{money(d.invoiceTotalMinor, d.currency)}</Total>
            <Total label="Paid with this receipt" strong>{money(d.amountMinor, d.currency)}</Total>
            <Total label="Balance remaining">{money(d.balanceAfterMinor, d.currency)}</Total>
          </dl>
          <p className="mt-6 text-xs text-text-muted">Synthetic data — not a valid receipt.</p>
        </article>
      ) : null}
    </div>
  );
}

function Row({ label, children }: { label: string; children: ReactNode }) {
  return <><dt className="text-text-muted">{label}</dt><dd>{children}</dd></>;
}

function Total({ label, strong, children }: { label: string; strong?: boolean; children: ReactNode }) {
  return <div className={`flex justify-between ${strong ? "text-base font-semibold" : ""}`}><dt>{label}</dt><dd>{children}</dd></div>;
}

// ---------- practitioners ----------

export function PractitionersPage() {
  const caps = useCaps();
  const t = useT();
  const list = useApi<Practitioner[]>(`${API}/practitioners?all=true`);
  const [hoursFor, setHoursFor] = useState<Practitioner | null>(null);
  const [editing, setEditing] = useState<Practitioner | null>(null);
  return (
    <div className="space-y-6">
      <BackLink to="/clinic" label="Clinic" />
      <PageHeader icon={<Stethoscope />} tone="teal" illustration="team" tips={[t("Photos and introductions for patients"), t("Weekly working hours and breaks"), t("Each doctor's own signature on prints")]} title={t("Doctors and practitioners")}
        description={t("The people who see patients. Photos and introductions appear on your online booking page; only an encounter's practitioner can sign its note.")} />
      <div className="grid gap-6 lg:grid-cols-[1fr_380px]">
        <div className="space-y-4">
          <QueryState error={list.error} isPending={list.isPending} label={t("practitioners")} />
          {list.data?.length === 0 ? <EmptyState illustration="team" icon={<Stethoscope />} title={t("No practitioners yet")} description={t("Add the first doctor with the form on the right.")} /> : null}
          {list.data ? <DoctorCards list={list.data} canManage={!!caps?.managePractitioners} onHours={(p) => { setEditing(null); setHoursFor(p); }} onEdit={(p) => { setHoursFor(null); setEditing(p); }} /> : null}
        </div>
        <div className="space-y-6">
          {editing ? <ProfileEditor key={editing.id} practitioner={editing} onClose={() => setEditing(null)} /> : null}
          {hoursFor ? <WorkingHoursEditor key={hoursFor.id} practitionerId={hoursFor.id} name={hoursFor.displayName} canEdit={!!caps?.managePractitioners} onClose={() => setHoursFor(null)} /> : null}
          {!editing && !hoursFor && caps?.managePractitioners ? <AddPractitioner /> : null}
        </div>
      </div>
    </div>
  );
}

function AddPractitioner() {
  const candidates = useApi<{ userId: string; displayName: string | null }[]>(`${API}/practitioners/candidates`);
  const [user, setUser] = useState("");
  const [specialty, setSpecialty] = useState("General practice");
  const [registration, setRegistration] = useState("");
  const s = useSubmit([`${API}/practitioners?all=true`, `${API}/practitioners`], "Practitioner added");
  const chosen = user || candidates.data?.[0]?.userId || "";
  return (
    <Card title="Add a practitioner" icon={<UserPlus />} tone="blue" description="Choose a member allowed to write clinical notes.">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(`${API}/practitioners`, { userId: chosen, specialty, registrationNumber: registration || null }))}>
        <SelectField label="Member" value={chosen} onChange={(e) => setUser(e.target.value)}>
          {(candidates.data ?? []).map((m) => <option key={m.userId} value={m.userId}>{m.displayName ?? m.userId.slice(0, 8)}</option>)}
        </SelectField>
        <TextField label="Specialty" value={specialty} onChange={(e) => setSpecialty(e.target.value)} required maxLength={100} />
        <TextField label="Registration number (optional)" value={registration} onChange={(e) => setRegistration(e.target.value)} maxLength={50} hint="Synthetic values only" />
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Plus />} disabled={s.busy || !chosen}>Add</Button>
      </form>
    </Card>
  );
}
