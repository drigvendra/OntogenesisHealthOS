import { CountUp, IconTile } from "@healthos/ui-kit";
import { ArrowDownRight, ArrowRight, ArrowUpRight, CalendarX2, Crown, IndianRupee, Minus, Star, Stethoscope, TrendingUp, UserPlus, Users, Wallet } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { Link } from "react-router";
import { useApi } from "../common";
import { useT } from "../i18n";
import { iso, type Analytics, type DayFigures, type FeedbackSummary } from "./Reports";

const sum = (days: DayFigures[], f: (d: DayFigures) => number) => days.reduce((a, d) => a + f(d), 0);

/** Percentage change, or null when there is nothing to compare with. */
function change(now: number, before: number): number | null {
  if (before === 0) return now === 0 ? 0 : null;
  return Math.round(((now - before) / before) * 100);
}

function Trend({ pct, label }: { pct: number | null; label: string }) {
  const t = useT();
  if (pct === null) return <span className="text-xs text-text-muted">{t("new this period")} · {label}</span>;
  const up = pct > 0;
  const Icon = pct === 0 ? Minus : up ? ArrowUpRight : ArrowDownRight;
  const cls = pct === 0 ? "bg-surface-sunken text-text-muted" : up ? "bg-success-50 text-success-text" : "bg-danger-50 text-danger-text";
  return (
    <span className="flex flex-wrap items-center gap-1.5 text-xs">
      <span className={`inline-flex items-center gap-0.5 rounded-full px-2 py-0.5 font-semibold ${cls}`}>
        <Icon className="h-3.5 w-3.5" aria-hidden="true" />{pct > 0 ? "+" : ""}{pct}%
      </span>
      <span className="text-text-muted">{label}</span>
    </span>
  );
}

function Kpi({ icon, tone, label, value, trend, href }: { icon: ReactNode; tone: "green" | "blue" | "violet" | "rose" | "amber" | "indigo"; label: string; value: ReactNode; trend?: ReactNode; href?: string }) {
  const body = (
    <>
      <div className="flex items-start justify-between gap-2">
        <p className="text-sm font-medium text-text-muted">{label}</p>
        <IconTile tone={tone}>{icon}</IconTile>
      </div>
      <p className="mt-1 text-2xl font-semibold tracking-tight tabular-nums md:text-3xl">{value}</p>
      {trend ? <div className="mt-2">{trend}</div> : null}
    </>
  );
  const cls = "block rounded-xl border border-border bg-surface-raised p-4 shadow-[var(--shadow-card)] transition";
  return href
    ? <Link to={href} className={`${cls} hover:-translate-y-0.5 hover:shadow-[var(--shadow-pop)] focus-visible:outline-2 focus-visible:outline-brand-600`}>{body}</Link>
    : <div className={cls}>{body}</div>;
}

/**
 * The owner's evening view: today against yesterday, this month against the same days last month, dues, no-shows, the
 * treatment that earns most and the busiest doctor; with collections built up over the month next to last month's.
 */
export function OwnerDashboard() {
  const t = useT();
  const today = useMemo(() => new Date(), []);
  const monthStart = new Date(today.getFullYear(), today.getMonth(), 1);
  const lastStart = new Date(today.getFullYear(), today.getMonth() - 1, 1);
  const lastEnd = new Date(today.getFullYear(), today.getMonth(), 0);
  const cur = useApi<Analytics>(`/api/clinicos/reports/analytics?from=${iso(monthStart)}&to=${iso(today)}`);
  const prev = useApi<Analytics>(`/api/clinicos/reports/analytics?from=${iso(lastStart)}&to=${iso(lastEnd)}`);
  const feedback = useApi<FeedbackSummary>(`/api/clinicos/feedback?from=${iso(monthStart)}&to=${iso(today)}`).data;
  const a = cur.data;
  const b = prev.data;
  if (cur.error) return null;

  const money = (minor: number) => new Intl.NumberFormat("en-IN", { style: "currency", currency: a?.currency ?? "INR", maximumFractionDigits: 0 }).format(minor / 100);
  const dayOfMonth = today.getDate();
  const samePeriod = b ? b.days.filter((d) => Number(d.day.slice(8, 10)) <= dayOfMonth) : [];
  const todayFig = a?.days.at(-1);
  const yesterdayFig = a && a.days.length >= 2 ? a.days.at(-2) : b?.days.at(-1);
  const collectedNow = a ? sum(a.days, (d) => d.collectedMinor) : 0;
  const collectedBefore = sum(samePeriod, (d) => d.collectedMinor);
  const topTreatment = a?.treatments[0];
  const busiest = a ? [...a.practitioners].sort((x, y) => y.visits - x.visits)[0] : undefined;
  const monthName = today.toLocaleDateString(undefined, { month: "long" });

  return (
    <section aria-labelledby="owner-dash" className="space-y-4 rounded-2xl border border-border bg-gradient-to-br from-surface-raised via-surface-raised to-brand-50/40 p-5 shadow-[var(--shadow-card)]">
      <div className="flex flex-wrap items-end justify-between gap-2">
        <div>
          <h2 id="owner-dash" className="flex items-center gap-2 text-lg font-semibold tracking-tight"><Crown className="h-5 w-5 text-amber-500" aria-hidden="true" />{t("Business at a glance")}</h2>
          <p className="text-sm text-text-muted">{t("{month} so far, compared with the same days last month.", { month: monthName })}</p>
        </div>
        <Link to="/clinic/reports" className="inline-flex items-center gap-1 text-sm font-medium text-link hover:underline">{t("Full reports")}<ArrowRight className="h-4 w-4" aria-hidden="true" /></Link>
      </div>

      {!a ? (
        <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4" aria-busy="true">
          {[0, 1, 2, 3].map((i) => <div key={i} className="h-32 animate-pulse rounded-xl bg-surface-sunken" />)}
        </div>
      ) : (
        <>
          <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
            <Kpi icon={<Wallet />} tone="green" label={t("Collected today")} value={<CountUp value={todayFig?.collectedMinor ?? 0} format={money} />}
              trend={<Trend pct={change(todayFig?.collectedMinor ?? 0, yesterdayFig?.collectedMinor ?? 0)} label={t("vs yesterday")} />} href="/clinic/billing" />
            <Kpi icon={<IndianRupee />} tone="green" label={t("Collected this month")} value={<CountUp value={collectedNow} format={money} />}
              trend={b ? <Trend pct={change(collectedNow, collectedBefore)} label={t("vs same days last month")} /> : null} />
            <Kpi icon={<UserPlus />} tone="blue" label={t("New patients this month")} value={<CountUp value={a.newPatients} />}
              trend={b ? <Trend pct={change(a.newPatients, sum(samePeriod, (d) => d.newPatients))} label={t("vs same days last month")} /> : null} href="/clinic/patients" />
            <Kpi icon={<Users />} tone="violet" label={t("Visits this month")} value={<CountUp value={a.visits} />}
              trend={b ? <Trend pct={change(a.visits, sum(samePeriod, (d) => d.visits))} label={t("vs same days last month")} /> : null} href="/clinic/calendar" />
          </div>

          <div className="grid gap-4 xl:grid-cols-[1.6fr_1fr]">
            <MonthChart current={a.days} previous={b?.days ?? []} money={money} />
            <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-1">
              <Fact icon={<TrendingUp />} tone="rose" label={t("Outstanding dues")} value={money(a.outstandingMinor)} hint={t("All unpaid invoices")} href="/clinic/billing" />
              <Fact icon={<CalendarX2 />} tone="amber" label={t("No-show rate this month")} value={`${a.noShowPercent}%`} hint={t("{n} no-shows", { n: a.noShows })} />
              <Fact icon={<Crown />} tone="indigo" label={t("Top treatment")} value={topTreatment?.treatment ?? "—"} hint={topTreatment ? money(topTreatment.amountMinor) : t("No invoices yet this month")} />
              {feedback?.answered ? <Fact icon={<Star />} tone="amber" label={t("Patient rating this month")} value={`${feedback.average?.toFixed(1)} / 5`} hint={t("{n} answers", { n: feedback.answered })} href="/clinic/reports" /> : null}
              <Fact icon={<Stethoscope />} tone="blue" label={t("Busiest doctor")} value={busiest?.name ?? "—"} hint={busiest ? t("{n} visits", { n: busiest.visits }) : t("No visits yet this month")} />
            </div>
          </div>
        </>
      )}
    </section>
  );
}

function Fact({ icon, tone, label, value, hint, href }: { icon: ReactNode; tone: "rose" | "amber" | "indigo" | "blue"; label: string; value: string; hint: string; href?: string }) {
  const body = (
    <>
      <IconTile tone={tone}>{icon}</IconTile>
      <span className="min-w-0">
        <span className="block text-xs font-medium text-text-muted">{label}</span>
        <span className="block truncate font-semibold" title={value}>{value}</span>
        <span className="block text-xs text-text-muted">{hint}</span>
      </span>
    </>
  );
  const cls = "flex items-center gap-3 rounded-xl border border-border bg-surface-raised p-3";
  return href ? <Link to={href} className={`${cls} hover:shadow-md focus-visible:outline-2 focus-visible:outline-brand-600`}>{body}</Link> : <div className={cls}>{body}</div>;
}

/** Money collected, added up day by day: this month (solid, brand colour) against last month (dashed, grey). */
function MonthChart({ current, previous, money }: { current: DayFigures[]; previous: DayFigures[]; money: (n: number) => string }) {
  const t = useT();
  const [hover, setHover] = useState<number | null>(null);
  const cumulative = (days: DayFigures[]) => days.reduce<number[]>((acc, d) => [...acc, (acc.at(-1) ?? 0) + d.collectedMinor], []);
  const now = cumulative(current);
  const before = cumulative(previous);
  const days = Math.max(28, previous.length, current.length);
  const max = Math.max(1, ...now, ...before);
  const W = 600, H = 200, L = 8, R = 8, T = 12, B = 22;
  const x = (i: number) => L + (i / (days - 1)) * (W - L - R);
  const y = (v: number) => T + (1 - v / max) * (H - T - B);
  const path = (vals: number[]) => vals.map((v, i) => `${i === 0 ? "M" : "L"}${x(i).toFixed(1)},${y(v).toFixed(1)}`).join(" ");
  const h = hover !== null ? Math.min(hover, days - 1) : null;

  return (
    <figure className="rounded-xl border border-border bg-surface-raised p-4">
      <figcaption className="flex flex-wrap items-center justify-between gap-2">
        <span className="text-sm font-semibold">{t("Collections building up over the month")}</span>
        <span className="flex items-center gap-4 text-xs text-text-muted">
          <span className="flex items-center gap-1.5"><span className="h-0.5 w-5 rounded bg-brand-600" aria-hidden="true" />{t("This month")}</span>
          <span className="flex items-center gap-1.5"><span className="w-5 border-t-2 border-dashed border-slate-400" aria-hidden="true" />{t("Last month")}</span>
        </span>
      </figcaption>
      <div className="relative mt-2">
        <svg viewBox={`0 0 ${W} ${H}`} className="h-48 w-full" role="img"
          aria-label={t("This month {a} collected so far; last month {b} in total.", { a: money(now.at(-1) ?? 0), b: money(before.at(-1) ?? 0) })}
          onPointerMove={(e) => { const r = e.currentTarget.getBoundingClientRect(); setHover(Math.round(((e.clientX - r.left) / r.width * W - L) / (W - L - R) * (days - 1))); }}
          onPointerLeave={() => setHover(null)}>
          {[0.25, 0.5, 0.75, 1].map((f) => <line key={f} x1={L} x2={W - R} y1={y(max * f)} y2={y(max * f)} className="stroke-border" strokeWidth="1" />)}
          <line x1={L} x2={W - R} y1={H - B} y2={H - B} className="stroke-border" strokeWidth="1" />
          {before.length > 1 ? <path d={path(before)} fill="none" className="stroke-slate-400" strokeWidth="2" strokeDasharray="5 4" vectorEffect="non-scaling-stroke" /> : null}
          {now.length > 1 ? (
            <>
              <path d={`${path(now)} L${x(now.length - 1)},${H - B} L${x(0)},${H - B} Z`} className="fill-brand-600/10" />
              <path d={path(now)} fill="none" className="stroke-brand-600" strokeWidth="2.5" strokeLinejoin="round" strokeLinecap="round" vectorEffect="non-scaling-stroke" />
            </>
          ) : null}
          {now.length > 0 ? <circle cx={x(now.length - 1)} cy={y(now.at(-1)!)} r="5" className="fill-brand-600 stroke-surface-raised" strokeWidth="2" /> : null}
          {h !== null ? <line x1={x(h)} x2={x(h)} y1={T} y2={H - B} className="stroke-text-muted" strokeWidth="1" strokeDasharray="2 3" /> : null}
          {[1, 10, 20, days].map((d) => <text key={d} x={x(d - 1)} y={H - 6} textAnchor={d === 1 ? "start" : d === days ? "end" : "middle"} className="fill-text-muted text-[11px]">{d}</text>)}
        </svg>
        {h !== null ? (
          <div className="pointer-events-none absolute top-0 rounded-lg border border-border bg-surface-raised px-3 py-2 text-xs shadow-[var(--shadow-pop)]"
            style={{ left: `${Math.min(70, (x(h) / W) * 100)}%` }}>
            <p className="font-semibold">{t("Day {d}", { d: h + 1 })}</p>
            <p><span className="text-text-muted">{t("This month")}:</span> <span className="tabular-nums">{h < now.length ? money(now[h]!) : "—"}</span></p>
            <p><span className="text-text-muted">{t("Last month")}:</span> <span className="tabular-nums">{h < before.length ? money(before[h]!) : "—"}</span></p>
          </div>
        ) : null}
      </div>
    </figure>
  );
}
