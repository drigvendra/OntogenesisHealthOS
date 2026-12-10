import { Button, Card, DataTable, PageHeader, SelectField, StatCard, TextField } from "@healthos/ui-kit";
import { BarChart3, CalendarCheck, Download, IndianRupee, Printer, Star, TrendingUp, UserPlus, Users, Wallet } from "lucide-react";
import { useMemo, useState } from "react";
import { download } from "../api";
import { QueryState, useApi } from "../common";
import { currentLocale, useT } from "../i18n";
import { money } from "./Clinic";

export interface DayFigures { day: string; invoicedMinor: number; collectedMinor: number; newPatients: number; appointments: number; visits: number }
export interface MethodFigures { method: string; collectedMinor: number; payments: number }
export interface TreatmentFigures { treatment: string; quantity: number; amountMinor: number }
export interface PractitionerFigures { practitionerId: string; name: string; visits: number; appointments: number; invoicedMinor: number }
export interface AgeingBucket { bucket: string; invoices: number; outstandingMinor: number }
export interface Analytics {
  from: string; to: string; timeZone: string; currency: string; invoicedMinor: number; collectedMinor: number; discountMinor: number; taxMinor: number;
  newPatients: number; appointments: number; visits: number; completed: number; cancelled: number; noShows: number; noShowPercent: number; outstandingMinor: number;
  days: DayFigures[]; methods: MethodFigures[]; treatments: TreatmentFigures[]; practitioners: PractitionerFigures[]; appointmentStatuses: Record<string, number>; ageing: AgeingBucket[];
}

export const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
const addDays = (d: Date, n: number) => { const x = new Date(d); x.setDate(x.getDate() + n); return x; };
const shortDay = (s: string) => {
  const [y, m, d] = s.split("-").map(Number);
  return new Date(y!, m! - 1, d!).toLocaleDateString(currentLocale(), { day: "numeric", month: "short" });
};

/** CSV for spreadsheets: values that a spreadsheet would run as a formula are neutralised; UTF-8 with BOM for Excel. */
export function toCsv(header: string[], rows: (string | number)[][]): string {
  const cell = (v: string | number) => {
    let s = String(v);
    if (typeof v === "string" && /^[=+\-@\t\r]/.test(s) && !/^-?\d+(\.\d+)?$/.test(s)) s = "'" + s;
    return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  };
  return "﻿" + [header, ...rows].map((r) => r.map(cell).join(",")).join("\r\n");
}

export function saveCsv(name: string, csv: string) {
  const url = URL.createObjectURL(new Blob([csv], { type: "text/csv;charset=utf-8" }));
  const a = document.createElement("a");
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

const amount = (minor: number) => (minor / 100).toFixed(2);

/** One series over days: thin bars with rounded tops anchored on the baseline, hover tooltip, first/last day and maximum labelled. */
function DayBars({ days, value, format, label }: { days: DayFigures[]; value: (d: DayFigures) => number; format: (n: number) => string; label: string }) {
  const [hover, setHover] = useState<number | null>(null);
  const max = Math.max(1, ...days.map(value));
  const h = hover === null ? null : days[hover]!;
  return (
    <figure className="m-0">
      <div className="relative h-44" role="img" aria-label={`${label}: ${format(days.reduce((s, d) => s + value(d), 0))}`}>
        <span className="absolute left-0 top-0 text-xs text-text-muted">{format(max)}</span>
        <div className="absolute inset-x-0 top-4 bottom-0 border-b border-border-strong">
          <div className="flex h-full items-end gap-[2px]" onMouseLeave={() => setHover(null)}>
            {days.map((d, i) => (
              <div key={d.day} className="flex h-full flex-1 items-end" onMouseEnter={() => setHover(i)}>
                <div className={`w-full rounded-t-[4px] ${hover === i ? "bg-brand-800" : "bg-brand-600"}`} style={{ height: `${(value(d) / max) * 100}%`, minHeight: value(d) > 0 ? 2 : 0 }} />
              </div>
            ))}
          </div>
        </div>
        {h ? (
          <div className="pointer-events-none absolute -top-2 right-0 rounded-md border border-border bg-surface-raised px-2.5 py-1.5 text-xs shadow-[var(--shadow-pop)]">
            <span className="text-text-muted">{shortDay(h.day)}</span> · <strong>{format(value(h))}</strong>
          </div>
        ) : null}
      </div>
      <figcaption className="mt-1 flex justify-between text-xs text-text-muted">
        <span>{days[0] ? shortDay(days[0].day) : ""}</span><span>{days.length > 1 ? shortDay(days[days.length - 1]!.day) : ""}</span>
      </figcaption>
    </figure>
  );
}

/** Ranked horizontal bars (one hue); labels and values in text colours, the bar carries only the magnitude. */
function RankBars({ rows, empty }: { rows: { label: string; value: number; display: string }[]; empty: string }) {
  const t = useT();
  if (rows.length === 0) return <p className="text-sm text-text-muted">{t(empty)}</p>;
  const max = Math.max(1, ...rows.map((r) => r.value));
  return (
    <ul className="space-y-2.5">
      {rows.map((r) => (
        <li key={r.label} className="grid grid-cols-[minmax(0,10rem)_1fr_auto] items-center gap-3 text-sm" title={`${r.label}: ${r.display}`}>
          <span className="truncate">{r.label}</span>
          <span className="h-2.5 rounded-full bg-surface-sunken"><span className="block h-full rounded-full bg-brand-600" style={{ width: `${Math.max(0, (r.value / max) * 100)}%` }} /></span>
          <span className="tabular-nums text-right font-medium">{r.display}</span>
        </li>
      ))}
    </ul>
  );
}

export interface FeedbackSummary {
  requested: number;
  answered: number;
  average: number | null;
  stars: Record<string, number>;
  recent: { id: string; patientId: string; patientName: string; practitionerName: string | null; rating: number; comment: string | null; respondedAt: string }[];
}

export function Stars({ value, size = "h-4 w-4" }: { value: number; size?: string }) {
  return (
    <span className="inline-flex" aria-hidden="true">
      {[1, 2, 3, 4, 5].map((n) => <Star key={n} className={`${size} ${n <= Math.round(value) ? "fill-amber-400 text-amber-500" : "text-border-strong"}`} />)}
    </span>
  );
}

/** What patients said about their visits in the period: the average, how the stars are spread, and the latest comments. */
function FeedbackCard({ from, to }: { from: string; to: string }) {
  const t = useT();
  const q = useApi<FeedbackSummary>(`/api/clinicos/feedback?from=${from}&to=${to}`);
  const f = q.data;
  if (!f) return null;
  const most = Math.max(1, ...[1, 2, 3, 4, 5].map((n) => f.stars[n] ?? 0));
  return (
    <Card title={t("Patient feedback")} icon={<Star />} tone="amber">
      {f.answered === 0 ? (
        <p className="text-sm text-text-muted">{f.requested ? t("{n} feedback requests sent; no answers yet.", { n: f.requested }) : t("No feedback yet. Use \"Ask for feedback\" on a patient's page after a visit.")}</p>
      ) : (
        <div className="grid gap-6 lg:grid-cols-[minmax(0,16rem)_1fr]">
          <div>
            <p className="text-4xl font-semibold tabular-nums">{f.average?.toFixed(1)}</p>
            <Stars value={f.average ?? 0} size="h-5 w-5" />
            <p className="mt-1 text-sm text-text-muted">{t("{a} answers from {r} requests", { a: f.answered, r: f.requested })}</p>
            <ul className="mt-4 space-y-1.5" aria-label={t("Ratings")}>
              {[5, 4, 3, 2, 1].map((n) => (
                <li key={n} className="grid grid-cols-[2.5rem_1fr_2rem] items-center gap-2 text-sm">
                  <span className="tabular-nums">{n} ★</span>
                  <span className="h-2 rounded-full bg-surface-sunken"><span className="block h-full rounded-full bg-amber-400" style={{ width: `${((f.stars[n] ?? 0) / most) * 100}%` }} /></span>
                  <span className="text-right tabular-nums text-text-muted">{f.stars[n] ?? 0}</span>
                </li>
              ))}
            </ul>
          </div>
          <ul className="divide-y divide-border" aria-label={t("Latest feedback")}>
            {f.recent.map((r) => (
              <li key={r.id} className="py-3 first:pt-0">
                <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-sm">
                  <Stars value={r.rating} /><span className="sr-only">{t("{n} of 5 stars", { n: r.rating })}</span>
                  <span className="font-medium">{r.patientName}</span>
                  {r.practitionerName ? <span className="text-text-muted">{r.practitionerName}</span> : null}
                  <span className="ml-auto text-xs text-text-muted">{new Date(r.respondedAt).toLocaleDateString(currentLocale(), { day: "numeric", month: "short" })}</span>
                </div>
                {r.comment ? <p className="mt-1 text-sm text-text-muted">“{r.comment}”</p> : null}
              </li>
            ))}
          </ul>
        </div>
      )}
    </Card>
  );
}

const methodLabel: Record<string, string> = { cash: "Cash", upi: "UPI", card: "Card", "bank-transfer": "Bank transfer", cheque: "Cheque", other: "Other" };
const statusLabel: Record<string, string> = { booked: "Booked", "checked-in": "Checked in", completed: "Completed", cancelled: "Cancelled", "no-show": "No-show" };

export function ReportsPage() {
  const t = useT();
  const today = useMemo(() => new Date(), []);
  const [preset, setPreset] = useState("30");
  const [from, setFrom] = useState(iso(addDays(today, -29)));
  const [to, setTo] = useState(iso(today));
  const choose = (p: string) => {
    setPreset(p);
    if (p === "month") { setFrom(iso(new Date(today.getFullYear(), today.getMonth(), 1))); setTo(iso(today)); }
    else if (p === "last-month") { setFrom(iso(new Date(today.getFullYear(), today.getMonth() - 1, 1))); setTo(iso(new Date(today.getFullYear(), today.getMonth(), 0))); }
    else if (p !== "custom") { setFrom(iso(addDays(today, -(Number(p) - 1)))); setTo(iso(today)); }
  };
  const q = useApi<Analytics>(`/api/clinicos/reports/analytics?from=${from}&to=${to}`);
  const a = q.data;
  const m = (n: number) => (a ? money(n, a.currency) : "");
  const period = `${from}_${to}`;

  return (
    <div className="space-y-6">
      <PageHeader icon={<BarChart3 />} tone="indigo" illustration="chart" tips={[t("Collections and outstanding dues"), t("Top treatments and practitioners"), t("Download any table")]} title={t("Reports")} description={t("Money, patients and appointments for the period you choose. Figures are counted from the records; download any table for a spreadsheet.")}
        actions={<Button variant="secondary" icon={<Printer />} onClick={() => window.print()}>{t("Print")}</Button>} />

      <div className="flex flex-wrap items-end gap-3 rounded-xl border border-border bg-surface-raised p-4" data-print="hide">
        <div className="w-48">
          <SelectField label={t("Period")} value={preset} onChange={(e) => choose(e.target.value)}>
            <option value="7">{t("Last 7 days")}</option>
            <option value="30">{t("Last 30 days")}</option>
            <option value="90">{t("Last 90 days")}</option>
            <option value="month">{t("This month")}</option>
            <option value="last-month">{t("Last month")}</option>
            <option value="365">{t("Last 12 months")}</option>
            <option value="custom">{t("Custom")}</option>
          </SelectField>
        </div>
        <TextField label={t("From")} type="date" value={from} max={to} onChange={(e) => { setPreset("custom"); setFrom(e.target.value); }} />
        <TextField label={t("To")} type="date" value={to} min={from} onChange={(e) => { setPreset("custom"); setTo(e.target.value); }} />
        <div className="ml-auto">
          <Button variant="secondary" icon={<Download />} onClick={() => void download(`/api/clinicos/reports/accounts.csv?from=${from}&to=${to}`, `accounts-${period}.csv`)}>
            {t("Accountant export (GST)")}
          </Button>
        </div>
      </div>

      <QueryState error={q.error} isPending={q.isPending} label={t("reports")} />
      {a ? (
        <>
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-6">
            <StatCard icon={<IndianRupee />} tone="green" label={t("Invoiced")} value={m(a.invoicedMinor)} hint={t("Discounts {d} · tax {t}", { d: m(a.discountMinor), t: m(a.taxMinor) })} />
            <StatCard icon={<Wallet />} tone="green" label={t("Collected")} value={m(a.collectedMinor)} hint={t("Payments less refunds")} />
            <StatCard icon={<TrendingUp />} tone="rose" label={t("Outstanding")} value={m(a.outstandingMinor)} hint={t("All unpaid invoices today")} />
            <StatCard icon={<UserPlus />} tone="blue" label={t("New patients")} value={a.newPatients} />
            <StatCard icon={<Users />} tone="blue" label={t("Visits")} value={a.visits} hint={t("{n} appointments", { n: a.appointments })} />
            <StatCard icon={<CalendarCheck />} tone="violet" label={t("No-show rate")} value={`${a.noShowPercent}%`} hint={t("{n} no-shows", { n: a.noShows })} />
          </div>

          <div className="grid gap-6 xl:grid-cols-2">
            <Card title={t("Collected per day")} icon={<Wallet />} tone="green"
              actions={<CsvButton onClick={() => saveCsv(`daily-${period}.csv`, toCsv(["Date", "Invoiced", "Collected", "New patients", "Appointments", "Visits"],
                a.days.map((d) => [d.day, amount(d.invoicedMinor), amount(d.collectedMinor), d.newPatients, d.appointments, d.visits])))} />}>
              <DayBars days={a.days} value={(d) => d.collectedMinor} format={m} label={t("Collected per day")} />
            </Card>
            <Card title={t("Visits per day")} icon={<Users />} tone="blue">
              <DayBars days={a.days} value={(d) => d.visits} format={(n) => String(n)} label={t("Visits per day")} />
            </Card>
          </div>

          <div className="grid gap-6 xl:grid-cols-3">
            <Card title={t("Collected by payment method")} icon={<IndianRupee />} tone="green">
              <RankBars empty="No payments in this period." rows={a.methods.map((x) => ({ label: t(methodLabel[x.method] ?? x.method), value: x.collectedMinor, display: m(x.collectedMinor) }))} />
            </Card>
            <Card title={t("Appointment outcomes")} icon={<CalendarCheck />} tone="violet">
              <RankBars empty="No appointments in this period." rows={Object.entries(a.appointmentStatuses).sort((x, y) => y[1] - x[1])
                .map(([k, v]) => ({ label: t(statusLabel[k] ?? k), value: v, display: String(v) }))} />
            </Card>
            <Card title={t("Outstanding by age")} icon={<TrendingUp />} tone="rose"
              actions={<CsvButton onClick={() => saveCsv(`outstanding-${iso(today)}.csv`, toCsv(["Days since issue", "Invoices", "Outstanding"], a.ageing.map((b) => [b.bucket, b.invoices, amount(b.outstandingMinor)])))} />}>
              <RankBars empty="Nothing outstanding." rows={a.ageing.filter((b) => b.invoices > 0).map((b) => ({ label: t("{range} days", { range: b.bucket }), value: b.outstandingMinor, display: `${m(b.outstandingMinor)} (${b.invoices})` }))} />
            </Card>
          </div>

          <div className="grid gap-6 xl:grid-cols-2">
            <Card title={t("Top treatments")} icon={<BarChart3 />} tone="indigo"
              actions={<CsvButton onClick={() => saveCsv(`treatments-${period}.csv`, toCsv(["Treatment", "Quantity", "Amount"], a.treatments.map((x) => [x.treatment, x.quantity, amount(x.amountMinor)])))} />}>
              <DataTable caption={t("Top treatments")} rows={a.treatments} rowKey={(x) => x.treatment} empty={t("No invoiced treatments in this period.")}
                columns={[
                  { header: t("Treatment"), cell: (x) => x.treatment },
                  { header: t("Quantity"), cell: (x) => <span className="block text-right tabular-nums">{x.quantity}</span> },
                  { header: t("Amount"), cell: (x) => <span className="block text-right tabular-nums">{m(x.amountMinor)}</span> },
                ]} />
            </Card>
            <Card title={t("By practitioner")} icon={<Users />} tone="blue"
              actions={<CsvButton onClick={() => saveCsv(`practitioners-${period}.csv`, toCsv(["Practitioner", "Appointments", "Visits", "Invoiced"], a.practitioners.map((x) => [x.name, x.appointments, x.visits, amount(x.invoicedMinor)])))} />}>
              <DataTable caption={t("By practitioner")} rows={a.practitioners} rowKey={(x) => x.practitionerId} empty={t("No visits in this period.")}
                columns={[
                  { header: t("Practitioner"), cell: (x) => x.name },
                  { header: t("Appointments"), cell: (x) => <span className="block text-right tabular-nums">{x.appointments}</span> },
                  { header: t("Visits"), cell: (x) => <span className="block text-right tabular-nums">{x.visits}</span> },
                  { header: t("Invoiced"), cell: (x) => <span className="block text-right tabular-nums">{m(x.invoicedMinor)}</span> },
                ]} />
            </Card>
          </div>

          <FeedbackCard from={from} to={to} />

          <Card title={t("Day by day")} icon={<CalendarCheck />} tone="violet"
            actions={<CsvButton onClick={() => saveCsv(`daily-${period}.csv`, toCsv(["Date", "Invoiced", "Collected", "New patients", "Appointments", "Visits"],
              a.days.map((d) => [d.day, amount(d.invoicedMinor), amount(d.collectedMinor), d.newPatients, d.appointments, d.visits])))} />}>
            <DataTable caption={t("Day by day")} rows={[...a.days].reverse()} rowKey={(d) => d.day} empty={t("No days in this period.")}
              columns={[
                { header: t("Date"), cell: (d) => shortDay(d.day) },
                { header: t("Invoiced"), cell: (d) => <span className="block text-right tabular-nums">{m(d.invoicedMinor)}</span> },
                { header: t("Collected"), cell: (d) => <span className="block text-right tabular-nums">{m(d.collectedMinor)}</span> },
                { header: t("New patients"), cell: (d) => <span className="block text-right tabular-nums">{d.newPatients}</span> },
                { header: t("Appointments"), cell: (d) => <span className="block text-right tabular-nums">{d.appointments}</span> },
                { header: t("Visits"), cell: (d) => <span className="block text-right tabular-nums">{d.visits}</span> },
              ]} />
          </Card>
          <p className="text-xs text-text-muted">{t("Days are counted in the clinic's time zone ({tz}). Amounts in {c}.", { tz: a.timeZone, c: a.currency })}</p>
        </>
      ) : null}
    </div>
  );
}

function CsvButton({ onClick }: { onClick: () => void }) {
  const t = useT();
  return <Button variant="ghost" icon={<Download />} onClick={onClick}>{t("CSV")}</Button>;
}

/** "Export" for any list: downloads what is on screen as CSV for a spreadsheet. */
export function ExportButton({ fileName, header, rows, disabled }: { fileName: string; header: string[]; rows: (string | number)[][]; disabled?: boolean }) {
  const t = useT();
  return (
    <Button variant="secondary" icon={<Download />} disabled={disabled || rows.length === 0} onClick={() => saveCsv(fileName, toCsv(header, rows))}>{t("Export")}</Button>
  );
}
