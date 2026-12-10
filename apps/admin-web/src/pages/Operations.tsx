import { Alert, Badge, Button, Card, DataTable, EmptyState, PageHeader, SelectField, StatCard, TextField } from "@healthos/ui-kit";
import {
  AlertTriangle, ArrowLeft, Banknote, BellRing, CalendarCheck, CalendarClock, CheckCircle2, ClipboardList, History, Lock, Minus, PackageCheck, PackagePlus, Plus, Receipt,
  Scale, Trash2, UserRoundX, Wallet,
} from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { post, put, api, type FollowUp, type Invoice } from "../api";
import { QueryState, SubmitError, useApi, useSubmit, formatDate } from "../common";
import { useT } from "../i18n";
import { usePermissions } from "../Shell";
import { money, toMinor } from "./Clinic";
import { iso } from "./Reports";
import { WhatsAppButton } from "./Share";

const API = "/api/clinicos";
const today = () => iso(new Date());
const addDays = (d: string, n: number) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + n); return iso(x); };
const addMonths = (d: string, n: number) => { const x = new Date(`${d}T00:00:00`); x.setMonth(x.getMonth() + n); return iso(x); };
const shortDate = (d: string) => new Date(`${d.slice(0, 10)}T00:00:00`).toLocaleDateString(undefined, { day: "numeric", month: "short", year: "numeric" });
const rupees = (minor: number) => (minor / 100).toFixed(2);

function Back() {
  const t = useT();
  return <Link to="/clinic" className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {t("Clinic")}</Link>;
}

// ---------- recalls ----------

interface LapsedPatient { patientId: string; mrn: string; name: string; lastVisit: string; visits: number; hasMobile: boolean; mayContact: boolean }
interface DueInstalment { invoiceId: string; number: string; patientId: string; patientName: string; mrn: string; dueOn: string; remainingMinor: number; currency: string; label: string | null; overdue: boolean }

/** Everyone to bring back or chase in one place: follow-ups due, patients not seen for months, instalments due. */
export function RecallsPage() {
  const t = useT();
  const { can } = usePermissions(true);
  const [months, setMonths] = useState("6");
  const followUps = useApi<FollowUp[]>(`${API}/follow-ups?status=open`);
  const lapsed = useApi<LapsedPatient[]>(can("clinicos.appointments.manage") ? `${API}/recalls/lapsed?months=${months}` : null);
  const instalments = useApi<DueInstalment[]>(can("clinicos.billing.manage") ? `${API}/instalments/due?days=7` : null);
  const horizon = addDays(today(), 7);
  const due = (followUps.data ?? []).filter((f) => f.dueOn <= horizon);
  const overdue = due.filter((f) => f.overdue).length;

  return (
    <div className="space-y-6">
      <Back />
      <PageHeader icon={<BellRing />} tone="amber" illustration="calendar" title={t("Recalls")}
        tips={[t("Follow-ups due this week"), t("Patients not seen for months"), t("Instalments to collect"), t("One tap to WhatsApp")]}
        description={t("Bring patients back on time. Messages open in your own WhatsApp, say only that a visit or payment is due, and go only to patients who agreed to be contacted.")} />

      <div className="grid gap-4 sm:grid-cols-3">
        <StatCard icon={<CalendarClock />} tone="amber" label={t("Follow-ups due this week")} value={followUps.data ? due.length : "…"} hint={t("{n} overdue", { n: overdue })} />
        <StatCard icon={<UserRoundX />} tone="rose" label={t("Not seen for {n} months", { n: months })} value={lapsed.data ? lapsed.data.length : can("clinicos.appointments.manage") ? "…" : "—"} hint={t("Nothing booked")} />
        <StatCard icon={<Wallet />} tone="green" label={t("Instalments due")} value={instalments.data ? instalments.data.length : can("clinicos.billing.manage") ? "…" : "—"}
          hint={instalments.data?.length ? money(instalments.data.reduce((a, d) => a + d.remainingMinor, 0), instalments.data[0]!.currency) : t("This week and overdue")} />
      </div>

      <Card title={t("Follow-ups due this week")} icon={<CalendarClock />} tone="amber" actions={<Link className="text-sm font-medium text-link hover:underline" to="/clinic/follow-ups">{t("All follow-ups")}</Link>}>
        <QueryState error={followUps.error} isPending={followUps.isPending} label={t("follow-ups")} />
        {followUps.data ? (
          due.length === 0 ? <EmptyState illustration="done" icon={<CheckCircle2 />} title={t("Nothing due this week")} description={t("Follow-ups appear here a week before they are due.")} /> : (
            <DataTable caption={t("Follow-ups due this week")} rows={due} rowKey={(f) => f.id} empty=""
              columns={[
                { header: t("Patient"), cell: (f) => <Link className="font-medium text-link hover:underline" to={`/clinic/patients/${f.patientId}`}>{f.patientName}</Link> },
                { header: t("What"), cell: (f) => f.description },
                { header: t("Due"), cell: (f) => <span className="flex items-center gap-2">{shortDate(f.dueOn)}{f.overdue ? <Badge tone="danger">{t("overdue")}</Badge> : null}</span> },
                { header: t("Remind"), cell: (f) => <WhatsAppButton patientId={f.patientId} kind="followup" id={f.id} /> },
              ]} />
          )
        ) : null}
      </Card>

      {can("clinicos.appointments.manage") ? (
        <Card title={t("Patients not seen for a while")} icon={<UserRoundX />} tone="rose"
          description={t("Their last visit was longer ago than you choose, and nothing is booked. Invite them back for a check-up.")}
          actions={<div className="w-40"><SelectField label={t("Last visit over")} value={months} onChange={(e) => setMonths(e.target.value)}>
            {["3", "6", "9", "12", "24"].map((m) => <option key={m} value={m}>{t("{n} months ago", { n: m })}</option>)}
          </SelectField></div>}>
          <QueryState error={lapsed.error} isPending={lapsed.isPending} label={t("patients")} />
          {lapsed.data ? (
            lapsed.data.length === 0 ? <EmptyState illustration="patients" icon={<CheckCircle2 />} title={t("Everyone has been seen recently")} description={t("Try a shorter period.")} /> : (
              <DataTable caption={t("Patients not seen for a while")} rows={lapsed.data} rowKey={(p) => p.patientId} empty=""
                columns={[
                  { header: t("Patient"), cell: (p) => <Link className="font-medium text-link hover:underline" to={`/clinic/patients/${p.patientId}`}>{p.name}</Link> },
                  { header: t("Patient ID"), cell: (p) => <span className="tabular-nums">{p.mrn}</span> },
                  { header: t("Last visit"), cell: (p) => shortDate(p.lastVisit) },
                  { header: t("Visits"), cell: (p) => <span className="block text-right tabular-nums">{p.visits}</span> },
                  {
                    header: t("Invite back"), cell: (p) => p.mayContact && p.hasMobile ? <WhatsAppButton patientId={p.patientId} kind="recall" id={p.patientId} />
                      : <span className="text-xs text-text-muted">{p.hasMobile ? t("No consent to contact") : t("No mobile number")}</span>,
                  },
                ]} />
            )
          ) : null}
        </Card>
      ) : null}

      {can("clinicos.billing.manage") ? (
        <Card title={t("Instalments to collect")} icon={<Wallet />} tone="green" description={t("Overdue instalments and those due in the next 7 days.")}>
          <QueryState error={instalments.error} isPending={instalments.isPending} label={t("instalments")} />
          {instalments.data ? (
            instalments.data.length === 0 ? <EmptyState illustration="billing" icon={<CheckCircle2 />} title={t("No instalments due")} description={t("Plan instalments on an issued invoice.")} /> : (
              <DataTable caption={t("Instalments to collect")} rows={instalments.data} rowKey={(d) => `${d.invoiceId}-${d.dueOn}`} empty=""
                columns={[
                  { header: t("Patient"), cell: (d) => <Link className="font-medium text-link hover:underline" to={`/clinic/patients/${d.patientId}`}>{d.patientName}</Link> },
                  { header: t("Invoice"), cell: (d) => <Link className="font-mono text-link hover:underline" to={`/clinic/billing/${d.invoiceId}`}>{d.number}</Link> },
                  { header: t("Due"), cell: (d) => <span className="flex items-center gap-2">{shortDate(d.dueOn)}{d.label ? <span className="text-text-muted">· {d.label}</span> : null}{d.overdue ? <Badge tone="danger">{t("overdue")}</Badge> : null}</span> },
                  { header: t("Amount"), cell: (d) => <span className="block text-right font-medium tabular-nums">{money(d.remainingMinor, d.currency)}</span> },
                  { header: t("Remind"), cell: (d) => <WhatsAppButton patientId={d.patientId} kind="invoice" id={d.invoiceId} /> },
                ]} />
            )
          ) : null}
        </Card>
      ) : null}
    </div>
  );
}

// ---------- instalments on an invoice ----------

interface Instalment { id: string; position: number; dueOn: string; amountMinor: number; label: string | null; paidMinor: number; status: string }
interface InstalmentPlan { invoiceId: string; number: string; currency: string; payableMinor: number; settledMinor: number; instalments: Instalment[] }

const statusTone: Record<string, "success" | "info" | "danger" | "neutral"> = { paid: "success", "part-paid": "info", overdue: "danger", due: "neutral" };

/** Staged payments for an issued invoice: plan them in equal parts or by hand; each part's status follows the payments received. */
export function InstalmentCard({ invoice }: { invoice: Invoice }) {
  const t = useT();
  const path = `${API}/invoices/${invoice.id}/instalments`;
  const plan = useApi<InstalmentPlan>(path);
  const [editing, setEditing] = useState(false);
  const instalments = plan.data?.instalments ?? [];
  const settledPct = plan.data && plan.data.payableMinor > 0 ? Math.round((plan.data.settledMinor / plan.data.payableMinor) * 100) : 0;

  return (
    <Card title={t("Instalments")} icon={<CalendarCheck />} tone="green" description={instalments.length ? undefined : t("Let the patient pay in parts: an implant in three stages, braces monthly.")}>
      <QueryState error={plan.error} isPending={plan.isPending} label={t("instalments")} />
      {plan.data && !editing ? (
        instalments.length === 0 ? (
          invoice.balanceMinor > 0 ? <Button variant="secondary" icon={<Plus />} onClick={() => setEditing(true)}>{t("Plan instalments")}</Button> : <p className="text-sm text-text-muted">{t("Nothing left to pay.")}</p>
        ) : (
          <div className="space-y-3">
            <div>
              <div className="mb-1 flex justify-between text-xs text-text-muted"><span>{t("{p}% paid", { p: settledPct })}</span><span>{money(plan.data.settledMinor, plan.data.currency)} / {money(plan.data.payableMinor, plan.data.currency)}</span></div>
              <div className="h-2 overflow-hidden rounded-full bg-surface-sunken" role="progressbar" aria-valuenow={settledPct} aria-valuemin={0} aria-valuemax={100} aria-label={t("Paid so far")}>
                <div className="h-full rounded-full bg-success-600 transition-[width] duration-700" style={{ width: `${settledPct}%` }} />
              </div>
            </div>
            <ol className="space-y-2">
              {instalments.map((i) => (
                <li key={i.id} className="flex items-center gap-3 rounded-lg border border-border p-2.5 text-sm">
                  <span className={`flex h-7 w-7 shrink-0 items-center justify-center rounded-full text-xs font-bold ${i.status === "paid" ? "bg-success-600 text-white" : "bg-surface-sunken"}`}>{i.status === "paid" ? <CheckCircle2 className="h-4 w-4" aria-hidden="true" /> : i.position}</span>
                  <span className="min-w-0 flex-1">
                    <span className="block font-medium">{i.label ?? t("Instalment {n}", { n: i.position })}</span>
                    <span className="block text-xs text-text-muted">{t("Due {date}", { date: shortDate(i.dueOn) })}{i.paidMinor > 0 && i.status !== "paid" ? ` · ${t("{amount} paid", { amount: money(i.paidMinor, plan.data!.currency) })}` : ""}</span>
                  </span>
                  <span className="text-right">
                    <span className="block font-semibold tabular-nums">{money(i.amountMinor, plan.data!.currency)}</span>
                    <Badge tone={statusTone[i.status] ?? "neutral"}>{t(i.status)}</Badge>
                  </span>
                </li>
              ))}
            </ol>
            {invoice.balanceMinor > 0 ? <Button variant="ghost" onClick={() => setEditing(true)}>{t("Change plan")}</Button> : null}
          </div>
        )
      ) : null}
      {plan.data && editing ? <InstalmentEditor plan={plan.data} path={path} onDone={() => setEditing(false)} /> : null}
    </Card>
  );
}

function InstalmentEditor({ plan, path, onDone }: { plan: InstalmentPlan; path: string; onDone: () => void }) {
  const t = useT();
  const split = (n: number, start: string, monthly: boolean) => {
    const base = Math.floor(plan.payableMinor / n / 100) * 100;
    return Array.from({ length: n }, (_, k) => ({
      dueOn: monthly ? addMonths(start, k) : addDays(start, k * 30),
      amount: rupees(k === n - 1 ? plan.payableMinor - base * (n - 1) : base),
      label: "",
    }));
  };
  const [rows, setRows] = useState(plan.instalments.length ? plan.instalments.map((i) => ({ dueOn: i.dueOn, amount: rupees(i.amountMinor), label: i.label ?? "" })) : split(3, today(), true));
  const [count, setCount] = useState(String(rows.length));
  const s = useSubmit([path, `${API}/instalments/due?days=7`], t("Instalments saved"));
  const clear = useSubmit([path], t("Instalment plan removed"));
  const total = rows.reduce((a, r) => a + (toMinor(r.amount) ?? 0), 0);
  const diff = plan.payableMinor - total;
  return (
    <form className="space-y-3" onSubmit={(e) => void s.run(e, () => put(path, { items: rows.map((r) => ({ dueOn: r.dueOn, amountMinor: toMinor(r.amount) ?? 0, label: r.label || null })) })).then((ok) => { if (ok) onDone(); })}>
      <div className="flex items-end gap-2">
        <div className="w-28"><SelectField label={t("Parts")} value={count} onChange={(e) => { setCount(e.target.value); setRows(split(Number(e.target.value), rows[0]?.dueOn ?? today(), true)); }}>
          {[2, 3, 4, 6, 9, 12].map((n) => <option key={n} value={n}>{n}</option>)}
        </SelectField></div>
        <p className="pb-2 text-xs text-text-muted">{t("Monthly, equal parts. Change any date or amount.")}</p>
      </div>
      <ol className="space-y-2">
        {rows.map((r, k) => (
          <li key={k} className="grid grid-cols-[1fr_1fr] gap-2 rounded-lg bg-surface-sunken/50 p-2 sm:grid-cols-[1.1fr_1fr_1.2fr]">
            <TextField label={t("Due on")} type="date" value={r.dueOn} onChange={(e) => setRows(rows.map((x, j) => (j === k ? { ...x, dueOn: e.target.value } : x)))} required />
            <TextField label={t("Amount")} inputMode="decimal" value={r.amount} onChange={(e) => setRows(rows.map((x, j) => (j === k ? { ...x, amount: e.target.value } : x)))} required />
            <TextField label={t("Label (optional)")} value={r.label} maxLength={60} placeholder={k === 0 ? t("e.g. At booking") : ""} onChange={(e) => setRows(rows.map((x, j) => (j === k ? { ...x, label: e.target.value } : x)))} />
          </li>
        ))}
      </ol>
      <p className={`text-sm ${diff === 0 ? "text-success-text" : "text-danger-text"}`}>
        {diff === 0 ? t("Adds up to {amount}.", { amount: money(plan.payableMinor, plan.currency) }) : t("{amount} still to place (total must be {total}).", { amount: money(diff, plan.currency), total: money(plan.payableMinor, plan.currency) })}
      </p>
      <SubmitError error={s.error ?? clear.error} />
      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={s.busy || diff !== 0}>{t("Save plan")}</Button>
        <Button type="button" variant="ghost" onClick={onDone}>{t("Cancel")}</Button>
        {plan.instalments.length ? <Button type="button" variant="ghost" icon={<Trash2 />} disabled={clear.busy} onClick={() => void clear.run(null, () => api(path, { method: "DELETE" })).then((ok) => { if (ok) onDone(); })}>{t("Remove plan")}</Button> : null}
      </div>
    </form>
  );
}

// ---------- day close ----------

interface CashMethod { method: string; receivedMinor: number; refundedMinor: number; count: number }
interface Expense { id: string; spentOn: string; category: string; description: string; amountMinor: number; currency: string; method: string; paidTo: string | null; createdAt: string; createdByName: string | null; voided: boolean; voidReason: string | null }
interface DaySheet {
  day: string; currency: string; collections: { methods: CashMethod[]; receivedMinor: number; refundedMinor: number; netMinor: number; receipts: number; creditNotes: number; timeZone: string };
  expenses: Expense[]; expensesMinor: number; cashExpensesMinor: number; expectedCashMinor: number;
  closing: { closedAt: string; closedByName: string | null; expectedCashMinor: number; countedCashMinor: number; differenceMinor: number; note: string | null } | null;
}

const METHOD_LABEL: Record<string, string> = { cash: "Cash", card: "Card", upi: "UPI", "bank-transfer": "Bank transfer", other: "Other" };

/** The end-of-day sheet: collections by method, the day's expenses, the cash that should be in the drawer, and the closing. */
export function DayCloseCard() {
  const t = useT();
  const [day, setDay] = useState("");
  const path = `${API}/day-close${day ? `?day=${day}` : ""}`;
  const sheet = useApi<DaySheet>(path);
  const s = sheet.data;
  const [counted, setCounted] = useState("");
  const [note, setNote] = useState("");
  const close = useSubmit([path], t("Day closed"));
  const countedMinor = toMinor(counted);
  const m = (n: number) => money(n, s?.currency ?? "INR");
  return (
    <Card title={s ? t("Day close · {date}", { date: shortDate(s.day) }) : t("Day close")} icon={<Scale />} tone="violet"
      description={t("Count the cash at the end of the day; HealthOS compares it with what the drawer should hold.")}
      actions={<TextField label={t("Day")} type="date" value={day} max={today()} onChange={(e) => setDay(e.target.value)} />}>
      <QueryState error={sheet.error} isPending={sheet.isPending} label={t("day close")} />
      {s ? (
        <div className="space-y-4">
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
            <StatCard icon={<Banknote />} tone="green" label={t("Collected (net)")} value={m(s.collections.netMinor)} hint={t("{n} receipts", { n: s.collections.receipts })} />
            <StatCard icon={<Receipt />} tone="rose" label={t("Expenses")} value={m(s.expensesMinor)} hint={t("{amount} in cash", { amount: m(s.cashExpensesMinor) })} />
            <StatCard icon={<Wallet />} tone="violet" label={t("Cash expected in drawer")} value={m(s.expectedCashMinor)} hint={t("Cash in, less cash refunds and cash expenses")} />
            <StatCard icon={s.closing ? <Lock /> : <Scale />} tone={s.closing ? (s.closing.differenceMinor === 0 ? "green" : "amber") : "slate"} label={t("Status")}
              value={s.closing ? t("Closed") : t("Open")} hint={s.closing ? `${formatDate(s.closing.closedAt)} · ${s.closing.closedByName ?? "—"}` : t("Not closed yet")} />
          </div>
          {s.collections.methods.length > 0 ? (
            <ul className="flex flex-wrap gap-2 text-sm">
              {s.collections.methods.map((x) => (
                <li key={x.method} className="rounded-full border border-border bg-surface-sunken/50 px-3 py-1">
                  {t(METHOD_LABEL[x.method] ?? x.method)} <span className="font-semibold tabular-nums">{m(x.receivedMinor - x.refundedMinor)}</span> <span className="text-text-muted">({x.count})</span>
                </li>
              ))}
            </ul>
          ) : <p className="text-sm text-text-muted">{t("No payments or refunds on this day.")}</p>}

          {s.closing ? (
            <Alert tone={s.closing.differenceMinor === 0 ? "success" : "warning"} title={s.closing.differenceMinor === 0 ? t("Cash matched: {amount} counted.", { amount: m(s.closing.countedCashMinor) })
              : t("Counted {counted}; expected {expected} (difference {diff}).", { counted: m(s.closing.countedCashMinor), expected: m(s.closing.expectedCashMinor), diff: m(s.closing.differenceMinor) })}>
              {s.closing.note}
            </Alert>
          ) : (
            <form className="grid gap-3 rounded-xl border border-dashed border-border p-4 sm:grid-cols-[10rem_1fr_auto] sm:items-end"
              onSubmit={(e) => void close.run(e, () => post(`${API}/day-close`, { day: s.day, countedCashMinor: countedMinor ?? -1, note: note || null }))}>
              <TextField label={t("Cash counted")} inputMode="decimal" value={counted} onChange={(e) => setCounted(e.target.value)} required placeholder={rupees(s.expectedCashMinor)} />
              <TextField label={countedMinor !== null && countedMinor !== s.expectedCashMinor ? t("Note on the difference (required)") : t("Note (optional)")} value={note} maxLength={300}
                onChange={(e) => setNote(e.target.value)} required={countedMinor !== null && countedMinor !== s.expectedCashMinor} />
              <Button type="submit" icon={<Lock />} disabled={close.busy || countedMinor === null}>{t("Close the day")}</Button>
              {countedMinor !== null ? (
                <p className={`text-sm sm:col-span-3 ${countedMinor === s.expectedCashMinor ? "text-success-text" : "text-warning-text"}`}>
                  {countedMinor === s.expectedCashMinor ? t("Matches the expected cash.") : t("Difference: {diff}", { diff: m(countedMinor - s.expectedCashMinor) })}
                </p>
              ) : null}
              <div className="sm:col-span-3"><SubmitError error={close.error} /></div>
              <p className="text-xs text-text-muted sm:col-span-3">{t("A closed day is kept as it is; cash expenses can no longer be added to it.")}</p>
            </form>
          )}
        </div>
      ) : null}
    </Card>
  );
}

// ---------- expenses ----------

const CATEGORIES = ["supplies", "lab", "rent", "salaries", "utilities", "equipment", "marketing", "petty-cash", "other"];
const CATEGORY_LABEL: Record<string, string> = {
  supplies: "Supplies", lab: "Lab bills", rent: "Rent", salaries: "Salaries", utilities: "Electricity & utilities", equipment: "Equipment", marketing: "Marketing", "petty-cash": "Petty cash", other: "Other",
};

export function ExpensesPage() {
  const t = useT();
  const monthStart = iso(new Date(new Date().getFullYear(), new Date().getMonth(), 1));
  const [from, setFrom] = useState(monthStart);
  const [to, setTo] = useState(today());
  const path = `${API}/expenses?from=${from}&to=${to}`;
  const list = useApi<Expense[]>(path);
  const live = (list.data ?? []).filter((e) => !e.voided);
  const byCategory = CATEGORIES.map((c) => ({ c, sum: live.filter((e) => e.category === c).reduce((a, e) => a + e.amountMinor, 0) })).filter((x) => x.sum > 0).sort((a, b) => b.sum - a.sum);
  const total = live.reduce((a, e) => a + e.amountMinor, 0);
  const currency = list.data?.[0]?.currency ?? "INR";
  const max = Math.max(1, ...byCategory.map((x) => x.sum));
  return (
    <div className="space-y-6">
      <Back />
      <PageHeader icon={<Receipt />} tone="rose" illustration="billing" title={t("Expenses and day close")}
        tips={[t("Rent, salaries, lab bills, petty cash"), t("Count the cash at closing"), t("Download for your accountant")]}
        description={t("Record what the clinic spends and close each day's cash. Entries are corrected by voiding with a reason, never deleted.")} />
      <DayCloseCard />
      <div className="grid gap-6 xl:grid-cols-[1fr_360px]">
        <Card title={t("Expenses")} icon={<Receipt />} tone="rose"
          actions={<div className="flex flex-wrap items-end gap-2">
            <TextField label={t("From")} type="date" value={from} max={to} onChange={(e) => setFrom(e.target.value)} />
            <TextField label={t("To")} type="date" value={to} min={from} onChange={(e) => setTo(e.target.value)} />
          </div>}>
          <QueryState error={list.error} isPending={list.isPending} label={t("expenses")} />
          {list.data ? (
            <div className="space-y-4">
              <div className="flex flex-wrap items-baseline justify-between gap-2">
                <p className="text-2xl font-semibold tabular-nums">{money(total, currency)}<span className="ml-2 text-sm font-normal text-text-muted">{t("{n} entries", { n: live.length })}</span></p>
              </div>
              {byCategory.length > 0 ? (
                <ul className="space-y-1.5" aria-label={t("By category")}>
                  {byCategory.map((x) => (
                    <li key={x.c} className="grid grid-cols-[9rem_1fr_7rem] items-center gap-3 text-sm">
                      <span className="truncate">{t(CATEGORY_LABEL[x.c] ?? x.c)}</span>
                      <span className="h-2.5 rounded-full bg-surface-sunken"><span className="block h-full rounded-full bg-rose-500" style={{ width: `${(x.sum / max) * 100}%` }} /></span>
                      <span className="text-right tabular-nums">{money(x.sum, currency)}</span>
                    </li>
                  ))}
                </ul>
              ) : null}
              <DataTable caption={t("Expenses")} rows={list.data} rowKey={(e) => e.id} empty={t("No expenses in this period.")}
                columns={[
                  { header: t("Date"), cell: (e) => shortDate(e.spentOn) },
                  { header: t("Category"), cell: (e) => t(CATEGORY_LABEL[e.category] ?? e.category) },
                  { header: t("Description"), cell: (e) => <span className={e.voided ? "text-text-muted line-through" : ""}>{e.description}{e.paidTo ? <span className="block text-xs text-text-muted">{e.paidTo}</span> : null}{e.voided ? <span className="block text-xs text-text-muted no-underline">{t("Void")}: {e.voidReason}</span> : null}</span> },
                  { header: t("Paid by"), cell: (e) => t(METHOD_LABEL[e.method] ?? e.method) },
                  { header: t("Amount"), cell: (e) => <span className="block text-right tabular-nums">{money(e.amountMinor, e.currency)}</span> },
                  { header: t("Action"), cell: (e) => (e.voided ? null : <VoidExpense id={e.id} invalidate={[path]} />) },
                ]} />
            </div>
          ) : null}
        </Card>
        <AddExpense invalidate={[path, `${API}/day-close`]} />
      </div>
    </div>
  );
}

function AddExpense({ invalidate }: { invalidate: string[] }) {
  const t = useT();
  const blank = { spentOn: today(), category: "supplies", description: "", amount: "", method: "cash", paidTo: "" };
  const [f, setF] = useState(blank);
  const s = useSubmit(invalidate, t("Expense recorded"));
  return (
    <Card title={t("Record an expense")} icon={<Plus />} tone="rose">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(`${API}/expenses`, { spentOn: f.spentOn, category: f.category, description: f.description, amountMinor: toMinor(f.amount) ?? 0, method: f.method, paidTo: f.paidTo || null })).then((ok) => { if (ok) setF({ ...blank, spentOn: f.spentOn }); })}>
        <div className="grid grid-cols-2 gap-2">
          <TextField label={t("Date")} type="date" value={f.spentOn} max={today()} onChange={(e) => setF({ ...f, spentOn: e.target.value })} required />
          <TextField label={t("Amount")} inputMode="decimal" value={f.amount} onChange={(e) => setF({ ...f, amount: e.target.value })} required />
        </div>
        <SelectField label={t("Category")} value={f.category} onChange={(e) => setF({ ...f, category: e.target.value })}>
          {CATEGORIES.map((c) => <option key={c} value={c}>{t(CATEGORY_LABEL[c] ?? c)}</option>)}
        </SelectField>
        <TextField label={t("Description")} value={f.description} onChange={(e) => setF({ ...f, description: e.target.value })} required maxLength={200} placeholder={t("e.g. Gloves and masks")} />
        <div className="grid grid-cols-2 gap-2">
          <SelectField label={t("Paid by")} value={f.method} onChange={(e) => setF({ ...f, method: e.target.value })}>
            {Object.keys(METHOD_LABEL).map((k) => <option key={k} value={k}>{t(METHOD_LABEL[k]!)}</option>)}
          </SelectField>
          <TextField label={t("Paid to (optional)")} value={f.paidTo} onChange={(e) => setF({ ...f, paidTo: e.target.value })} maxLength={100} />
        </div>
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Plus />} disabled={s.busy}>{t("Record")}</Button>
      </form>
    </Card>
  );
}

function VoidExpense({ id, invalidate }: { id: string; invalidate: string[] }) {
  const t = useT();
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState("");
  const s = useSubmit(invalidate, t("Expense voided"));
  if (!open) return <Button variant="ghost" onClick={() => setOpen(true)}>{t("Void")}</Button>;
  return (
    <form className="flex items-end gap-2" onSubmit={(e) => void s.run(e, () => post(`${API}/expenses/${id}/void`, { reason }))}>
      <TextField label={t("Reason")} value={reason} onChange={(e) => setReason(e.target.value)} required minLength={3} maxLength={200} />
      <Button type="submit" variant="danger" disabled={s.busy}>{t("Void")}</Button>
      <SubmitError error={s.error} />
    </form>
  );
}

// ---------- stock ----------

interface StockItem { id: string; name: string; category: string; unit: string; sku: string | null; quantity: number; reorderLevel: number; costMinor: number | null; active: boolean; low: boolean; updatedAt: string }
interface StockMovement { id: string; kind: string; quantity: number; quantityAfter: number; note: string | null; createdAt: string; createdByName: string | null }

const STOCK_CATEGORIES = ["consumable", "medicine", "frame", "lens", "equipment", "other"];
const STOCK_LABEL: Record<string, string> = { consumable: "Consumables", medicine: "Medicines", frame: "Frames", lens: "Lenses", equipment: "Equipment", other: "Other" };

export function StockPage() {
  const t = useT();
  const path = `${API}/stock/items`;
  const list = useApi<StockItem[]>(path);
  const [filter, setFilter] = useState("");
  const [selected, setSelected] = useState<StockItem | null>(null);
  const items = (list.data ?? []).filter((i) => !filter || (filter === "low" ? i.low : i.category === filter));
  const low = (list.data ?? []).filter((i) => i.low);
  const value = (list.data ?? []).reduce((a, i) => a + (i.costMinor ?? 0) * i.quantity, 0);
  const current = selected ? (list.data ?? []).find((i) => i.id === selected.id) ?? selected : null;
  return (
    <div className="space-y-6">
      <Back />
      <PageHeader icon={<PackageCheck />} tone="teal" illustration="documents" title={t("Stock")}
        tips={[t("Consumables, medicines, frames and lenses"), t("Low-stock alerts"), t("Every change kept in the history")]}
        description={t("Know what is on the shelf. Record deliveries and use; count the shelf now and then and HealthOS keeps the difference in the history.")} />
      <div className="grid gap-4 sm:grid-cols-3">
        <StatCard icon={<ClipboardList />} tone="teal" label={t("Items")} value={list.data ? list.data.length : "…"} />
        <StatCard icon={<AlertTriangle />} tone={low.length ? "amber" : "green"} label={t("Running low")} value={list.data ? low.length : "…"} hint={low.length ? low.slice(0, 3).map((i) => i.name).join(", ") : t("All above reorder level")} />
        <StatCard icon={<Wallet />} tone="green" label={t("Stock value at cost")} value={money(value, "INR")} hint={t("Items with a cost price")} />
      </div>
      <div className="grid gap-6 xl:grid-cols-[1fr_380px]">
        <Card title={t("Items")} icon={<PackageCheck />} tone="teal"
          actions={<div className="w-44"><SelectField label={t("Show")} value={filter} onChange={(e) => setFilter(e.target.value)}>
            <option value="">{t("All")}</option><option value="low">{t("Running low")}</option>
            {STOCK_CATEGORIES.map((c) => <option key={c} value={c}>{t(STOCK_LABEL[c]!)}</option>)}
          </SelectField></div>}>
          <QueryState error={list.error} isPending={list.isPending} label={t("stock")} />
          {list.data ? (
            list.data.length === 0 ? <EmptyState illustration="documents" icon={<PackagePlus />} title={t("No stock items yet")} description={t("Add the things you buy regularly: gloves, anaesthetic, composite, frames.")} /> : (
              <DataTable caption={t("Items")} rows={items} rowKey={(i) => i.id} empty={t("Nothing matches.")}
                columns={[
                  { header: t("Item"), cell: (i) => <button type="button" className="text-left font-medium text-link hover:underline" onClick={() => setSelected(i)}>{i.name}{i.sku ? <span className="block text-xs font-normal text-text-muted">{i.sku}</span> : null}</button> },
                  { header: t("Category"), cell: (i) => t(STOCK_LABEL[i.category] ?? i.category) },
                  {
                    header: t("In stock"), cell: (i) => (
                      <span className="flex items-center justify-end gap-2 tabular-nums">
                        {i.low ? <Badge tone="warning">{t("low")}</Badge> : null}<span className="font-semibold">{i.quantity}</span> <span className="text-text-muted">{i.unit}</span>
                      </span>),
                  },
                  { header: t("Reorder at"), cell: (i) => <span className="block text-right tabular-nums">{i.reorderLevel}</span> },
                ]} />
            )
          ) : null}
        </Card>
        <div className="space-y-6">
          {current ? <StockItemPanel item={current} onClose={() => setSelected(null)} /> : <AddStockItem invalidate={[path]} />}
        </div>
      </div>
    </div>
  );
}

function AddStockItem({ invalidate }: { invalidate: string[] }) {
  const t = useT();
  const blank = { name: "", category: "consumable", unit: "box", sku: "", reorder: "5", cost: "", opening: "" };
  const [f, setF] = useState(blank);
  const s = useSubmit(invalidate, t("Item added"));
  return (
    <Card title={t("Add an item")} icon={<PackagePlus />} tone="teal">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(`${API}/stock/items`, {
        name: f.name, category: f.category, unit: f.unit, sku: f.sku || null, reorderLevel: Number(f.reorder) || 0, costMinor: f.cost ? toMinor(f.cost) : null, openingQuantity: f.opening ? Number(f.opening) : null,
      })).then((ok) => { if (ok) setF(blank); })}>
        <TextField label={t("Name")} value={f.name} onChange={(e) => setF({ ...f, name: e.target.value })} required maxLength={120} placeholder={t("e.g. Nitrile gloves (M)")} />
        <div className="grid grid-cols-2 gap-2">
          <SelectField label={t("Category")} value={f.category} onChange={(e) => setF({ ...f, category: e.target.value })}>
            {STOCK_CATEGORIES.map((c) => <option key={c} value={c}>{t(STOCK_LABEL[c]!)}</option>)}
          </SelectField>
          <TextField label={t("Unit")} value={f.unit} onChange={(e) => setF({ ...f, unit: e.target.value })} required maxLength={20} />
        </div>
        <div className="grid grid-cols-3 gap-2">
          <TextField label={t("In stock now")} inputMode="numeric" value={f.opening} onChange={(e) => setF({ ...f, opening: e.target.value })} />
          <TextField label={t("Reorder at")} inputMode="numeric" value={f.reorder} onChange={(e) => setF({ ...f, reorder: e.target.value })} required />
          <TextField label={t("Cost per unit")} inputMode="decimal" value={f.cost} onChange={(e) => setF({ ...f, cost: e.target.value })} />
        </div>
        <TextField label={t("Code (optional)")} value={f.sku} onChange={(e) => setF({ ...f, sku: e.target.value })} maxLength={40} />
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Plus />} disabled={s.busy}>{t("Add item")}</Button>
      </form>
    </Card>
  );
}

function StockItemPanel({ item, onClose }: { item: StockItem; onClose: () => void }) {
  const t = useT();
  const moves = `${API}/stock/items/${item.id}/movements`;
  const history = useApi<StockMovement[]>(moves);
  const [kind, setKind] = useState("used");
  const [qty, setQty] = useState("1");
  const [note, setNote] = useState("");
  const s = useSubmit([moves, `${API}/stock/items`], t("Stock updated"));
  const kindLabel: Record<string, string> = { received: t("Received"), used: t("Used"), counted: t("Counted") };
  return (
    <Card title={item.name} icon={<PackageCheck />} tone="teal" description={t("{q} {unit} in stock · reorder at {r}", { q: item.quantity, unit: item.unit, r: item.reorderLevel })}
      actions={<Button variant="ghost" onClick={onClose}>{t("Close")}</Button>}>
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(moves, { kind, quantity: Number(qty), note: note || null })).then((ok) => { if (ok) { setQty("1"); setNote(""); } })}>
        <div className="grid grid-cols-3 gap-1 rounded-lg bg-surface-sunken p-1" role="group" aria-label={t("Change")}>
          {[["used", <Minus key="u" className="h-4 w-4" />], ["received", <Plus key="r" className="h-4 w-4" />], ["counted", <Scale key="c" className="h-4 w-4" />]].map(([k, icon]) => (
            <button key={k as string} type="button" aria-pressed={kind === k} onClick={() => setKind(k as string)}
              className={`flex items-center justify-center gap-1 rounded-md px-2 py-1.5 text-sm font-medium ${kind === k ? "bg-surface-raised shadow" : "text-text-muted"}`}>{icon}{kindLabel[k as string]}</button>
          ))}
        </div>
        <div className="grid grid-cols-[7rem_1fr] gap-2">
          <TextField label={kind === "counted" ? t("Count on shelf") : t("Quantity")} inputMode="numeric" value={qty} onChange={(e) => setQty(e.target.value)} required />
          <TextField label={t("Note (optional)")} value={note} onChange={(e) => setNote(e.target.value)} maxLength={200} placeholder={kind === "received" ? t("Supplier, bill number") : ""} />
        </div>
        <SubmitError error={s.error} />
        <Button type="submit" disabled={s.busy || qty === ""}>{t("Save")}</Button>
      </form>
      <h3 className="mb-2 mt-5 flex items-center gap-2 text-sm font-semibold"><History className="h-4 w-4" aria-hidden="true" />{t("History")}</h3>
      <QueryState error={history.error} isPending={history.isPending} label={t("history")} />
      <ol className="space-y-1.5 text-sm">
        {(history.data ?? []).map((h) => (
          <li key={h.id} className="flex items-start justify-between gap-2 border-b border-border pb-1.5">
            <span>
              <span className="font-medium">{kindLabel[h.kind] ?? h.kind}</span> <span className={`tabular-nums ${h.quantity < 0 ? "text-danger-text" : "text-success-text"}`}>{h.quantity > 0 ? "+" : ""}{h.quantity}</span>
              <span className="block text-xs text-text-muted">{formatDate(h.createdAt)} · {h.createdByName ?? "—"}{h.note ? ` · ${h.note}` : ""}</span>
            </span>
            <span className="tabular-nums text-text-muted">= {h.quantityAfter}</span>
          </li>
        ))}
      </ol>
    </Card>
  );
}
