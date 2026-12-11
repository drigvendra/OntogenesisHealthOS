import { useQuery } from "@tanstack/react-query";
import { Alert, Badge, Button, Card, DataTable, EmptyState, PageHeader, StatCard } from "@healthos/ui-kit";
import { AlertTriangle, Building2, Check, CreditCard, Package, Receipt, Repeat, Wallet } from "lucide-react";
import { useEffect, useMemo, useState } from "react";
import { api, ApiError, post, put } from "../api";
import { QueryState, SubmitError, useApi, useSubmit } from "../common";
import { currentLocale, useT } from "../i18n";
import { money } from "./Clinic";

const API = "/api/core/subscriptions";

interface Plan { code: string; name: string; description: string; monthlyPerLocationMinor: number; includedUsersPerLocation: number; extraUserMonthlyMinor: number; features: string[] }
interface AddOn { feature: string; name: string; description: string; monthlyPerLocationMinor: number; requires: string[] }
interface CatalogView { currency: string; taxName: string; taxPercent: number; yearlyMonthsCharged: number; graceDays: number; plans: Plan[]; addOns: AddOn[]; note: string }
interface PriceLine { kind: string; code: string; description: string; quantity: number; unitMinor: number; amountMinor: number }
export interface Quote { currency: string; period: string; lines: PriceLine[]; subtotalMinor: number; taxName: string; taxPercent: number; taxMinor: number; totalMinor: number }
interface ChangeQuote { dueNow: Quote | null; nextRenewal: Quote; added: string[]; removedAtRenewal: string[]; planAtRenewal: string | null; periodAtRenewal: string | null }
interface Invoice { id: string; number: string; kind: string; periodStart: string; periodEnd: string; issuedAt: string; dueAt: string; quote: Quote; status: string; paidAt: string | null; paymentMethod: string | null; paymentReference: string | null }
interface Item { feature: string; name: string; addedAt: string; removedAtRenewal: boolean }
interface Subscription {
  id: string; planCode: string; planName: string; period: string; status: string; currentPeriodStart: string; currentPeriodEnd: string; cancelAtPeriodEnd: boolean;
  planAtRenewal: string | null; periodAtRenewal: string | null; addOns: Item[]; nextRenewal: Quote;
}
export interface BillingView { catalog: CatalogView; subscription: Subscription | null; usage: { locations: number; users: number }; invoices: Invoice[]; simulatedPayments: boolean; canManage: boolean }

const day = (iso: string) => new Date(iso).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "numeric" });
function useLabels() {
  const t = useT();
  const status: Record<string, string> = { active: t("Active"), "payment-due": t("Payment due"), cancelling: t("Cancelling"), ended: t("Ended") };
  const kind: Record<string, string> = { new: t("First period"), change: t("Change"), renewal: t("Renewal") };
  return { status: (s: string) => status[s] ?? s, kind: (k: string) => kind[k] ?? k };
}
const statusTone = (s: string): "success" | "warning" | "info" | "neutral" => (s === "active" ? "success" : s === "payment-due" ? "warning" : s === "cancelling" ? "info" : "neutral");

/** The organization's plan, modules, price preview and invoices (Organization → Plan & billing). */
export function PlanBillingPage() {
  const t = useT();
  const view = useApi<BillingView>(API);
  const v = view.data;
  return (
    <div className="space-y-6">
      <PageHeader icon={<CreditCard />} tone="indigo" title={t("Plan & billing")}
        description={t("Choose your plan and modules, see exactly what you pay, and keep your invoices. Add or remove modules at any time.")} />
      <QueryState error={view.error} isPending={view.isPending} label={t("billing")} />
      {v ? (
        <>
          {v.simulatedPayments ? (
            <Alert tone="info" title={t("Test mode: payments are simulated")}>
              {t("Paying an invoice here marks it paid without moving any money. Real online payment comes when a payment gateway is connected.")}
            </Alert>
          ) : null}
          {v.subscription ? <CurrentPlan view={v} sub={v.subscription} /> : null}
          <PlanChooser view={v} />
          <Invoices view={v} />
        </>
      ) : null}
    </div>
  );
}

function CurrentPlan({ view, sub }: { view: BillingView; sub: Subscription }) {
  const t = useT();
  const cur = view.catalog.currency;
  const s = useSubmit([API, `${API}/quote`]);
  const labels = useLabels();
  const planAtRenewal = view.catalog.plans.find((p) => p.code === sub.planAtRenewal)?.name;
  return (
    <Card title={t("Your plan: {plan}", { plan: sub.planName })} icon={<Package />} tone="indigo"
      actions={<Badge tone={statusTone(sub.status)}>{labels.status(sub.status)}</Badge>}>
      <dl className="grid gap-4 text-sm sm:grid-cols-3">
        <div>
          <dt className="text-text-muted">{t("Billing")}</dt>
          <dd className="font-medium">{sub.period === "yearly" ? t("Yearly") : t("Monthly")}{sub.periodAtRenewal ? ` → ${sub.periodAtRenewal === "yearly" ? t("Yearly") : t("Monthly")} ${t("at renewal")}` : ""}</dd>
        </div>
        <div>
          <dt className="text-text-muted">{t("Current period")}</dt>
          <dd className="font-medium">{day(sub.currentPeriodStart)} – {day(sub.currentPeriodEnd)}</dd>
        </div>
        <div>
          <dt className="text-text-muted">{sub.status === "ended" ? t("Ended") : sub.cancelAtPeriodEnd ? t("Ends on") : t("Renews on")}</dt>
          <dd className="font-medium">
            {day(sub.currentPeriodEnd)}
            {sub.status !== "ended" && !sub.cancelAtPeriodEnd ? <span className="text-text-muted"> · {money(sub.nextRenewal.totalMinor, cur)}</span> : null}
          </dd>
        </div>
      </dl>
      {planAtRenewal ? <p className="mt-3 text-sm">{t("Moves to {plan} at the renewal.", { plan: planAtRenewal })}</p> : null}
      {sub.addOns.length > 0 ? (
        <ul className="mt-4 flex flex-wrap gap-2" aria-label={t("Added modules")}>
          {sub.addOns.map((a) => (
            <li key={a.feature} className={`rounded-full border px-3 py-1 text-sm ${a.removedAtRenewal ? "border-dashed border-border text-text-muted" : "border-border"}`}>
              {a.name}{a.removedAtRenewal ? ` · ${t("removed at renewal")}` : ""}
            </li>
          ))}
        </ul>
      ) : null}
      {view.canManage && sub.status !== "ended" ? (
        <div className="mt-4 flex flex-wrap items-center gap-3">
          {sub.cancelAtPeriodEnd
            ? <Button variant="secondary" disabled={s.busy} onClick={() => void s.run(null, () => post(`${API}/resume`, {}))}>{t("Keep my subscription")}</Button>
            : <CancelButton busy={s.busy} endsOn={day(sub.currentPeriodEnd)} onConfirm={() => void s.run(null, () => post(`${API}/cancel`, {}))} />}
        </div>
      ) : null}
      <SubmitError error={s.error} />
    </Card>
  );
}

function CancelButton({ busy, endsOn, onConfirm }: { busy: boolean; endsOn: string; onConfirm: () => void }) {
  const t = useT();
  const [asking, setAsking] = useState(false);
  if (!asking) return <Button variant="ghost" onClick={() => setAsking(true)}>{t("Cancel subscription…")}</Button>;
  return (
    <div className="flex flex-wrap items-center gap-2 rounded-lg border border-warning-700/40 bg-warning-50 px-3 py-2 text-sm">
      <AlertTriangle className="h-4 w-4 text-warning-700" aria-hidden="true" />
      <span>{t("Everything keeps working until {date}; after that your data stays readable and exportable.", { date: endsOn })}</span>
      <Button variant="secondary" disabled={busy} onClick={() => { onConfirm(); setAsking(false); }}>{t("Cancel at period end")}</Button>
      <Button variant="ghost" onClick={() => setAsking(false)}>{t("Keep it")}</Button>
    </div>
  );
}

/** Plan cards, billing period, add-on modules and a live price preview; starts or changes the subscription. */
function PlanChooser({ view }: { view: BillingView }) {
  const t = useT();
  const { catalog, subscription: sub, usage } = view;
  const cur = catalog.currency;
  const live = sub && sub.status !== "ended" ? sub : null;
  const initialAddOns = useMemo(() => (live ? live.addOns.filter((a) => !a.removedAtRenewal).map((a) => a.feature) : []), [live]);
  const [plan, setPlan] = useState(live ? (live.planAtRenewal ?? live.planCode) : catalog.plans[0]!.code);
  const [period, setPeriod] = useState(live ? (live.periodAtRenewal ?? live.period) : "monthly");
  const [addOns, setAddOns] = useState<string[]>(initialAddOns);
  useEffect(() => setAddOns(initialAddOns), [initialAddOns]);
  const chosen = catalog.plans.find((p) => p.code === plan)!;
  const have = new Set([...chosen.features, ...addOns]);
  const request = { plan, period, addOns: addOns.filter((a) => !chosen.features.includes(a)) };
  const key = JSON.stringify(request);
  const quote = useQuery({ queryKey: [`${API}/quote`, key], queryFn: () => api<ChangeQuote>(`${API}/quote`, { method: "POST", body: key }), retry: false });
  const s = useSubmit([API, `${API}/quote`, "/api/core/licensing/entitlements", "/api/core/modules", "/api/core/navigation"], live ? t("Changes saved") : t("Subscription started"));
  const unchanged = live !== null && plan === (live.planAtRenewal ?? live.planCode) && period === (live.periodAtRenewal ?? live.period)
    && [...request.addOns].sort().join() === [...initialAddOns].filter((a) => !chosen.features.includes(a)).sort().join();
  const featureName = (f: string) => catalog.addOns.find((a) => a.feature === f)?.name ?? f;
  const toggle = (f: string) => setAddOns(addOns.includes(f) ? addOns.filter((x) => x !== f) : [...addOns, f]);

  return (
    <Card title={live ? t("Change plan or modules") : t("Choose your plan")} icon={<Repeat />} tone="teal"
      description={t("Prices are per location and month, before {tax}. You have {locations} location(s) and {users} user(s).", { tax: catalog.taxName, locations: usage.locations, users: usage.users })}>
      <fieldset>
        <legend className="mb-2 text-sm font-semibold">{t("Plan")}</legend>
        <div className="grid gap-3 md:grid-cols-3">
          {catalog.plans.map((p) => (
            <label key={p.code} className={`relative flex cursor-pointer flex-col rounded-xl border p-4 transition-colors ${plan === p.code ? "border-brand-600 ring-2 ring-brand-600/30" : "border-border hover:bg-surface-sunken/60"}`}>
              <input type="radio" name="plan" value={p.code} checked={plan === p.code} onChange={() => setPlan(p.code)} className="sr-only" disabled={!view.canManage} />
              <span className="flex items-center justify-between gap-2">
                <span className="font-semibold">{p.name}</span>
                {plan === p.code ? <Check className="h-4 w-4 text-link" aria-hidden="true" /> : null}
              </span>
              <span className="mt-1 text-2xl font-semibold tabular-nums">{money(p.monthlyPerLocationMinor, cur)}<span className="text-sm font-normal text-text-muted"> /{t("month")}</span></span>
              <span className="mt-1 text-sm text-text-muted">{p.description}</span>
              <span className="mt-2 text-xs text-text-muted">
                {t("{n} users included per location; more at {price} each", { n: p.includedUsersPerLocation, price: money(p.extraUserMonthlyMinor, cur) })}
              </span>
              <span className="mt-2 flex flex-wrap gap-1">{p.features.map((f) => <Badge key={f} tone="neutral">{featureName(f)}</Badge>)}</span>
            </label>
          ))}
        </div>
      </fieldset>

      <fieldset className="mt-5">
        <legend className="mb-2 text-sm font-semibold">{t("Billing")}</legend>
        <div className="inline-flex rounded-lg border border-border p-1" role="radiogroup">
          {(["monthly", "yearly"] as const).map((p) => (
            <label key={p} className={`cursor-pointer rounded-md px-3 py-1.5 text-sm font-medium ${period === p ? "bg-brand-600 text-white" : "text-text-muted hover:text-text"}`}>
              <input type="radio" name="period" value={p} checked={period === p} onChange={() => setPeriod(p)} className="sr-only" disabled={!view.canManage} />
              {p === "monthly" ? t("Monthly") : t("Yearly ({n} months charged)", { n: catalog.yearlyMonthsCharged })}
            </label>
          ))}
        </div>
      </fieldset>

      <fieldset className="mt-5">
        <legend className="mb-2 text-sm font-semibold">{t("Modules")}</legend>
        <ul className="grid gap-2 md:grid-cols-2">
          {catalog.addOns.map((a) => {
            const included = chosen.features.includes(a.feature);
            const missing = a.requires.filter((r) => !have.has(r));
            const on = included || addOns.includes(a.feature);
            return (
              <li key={a.feature}>
                <label className={`flex h-full items-start gap-3 rounded-lg border p-3 ${on ? "border-brand-600/60 bg-brand-50/40" : "border-border"} ${included || !view.canManage ? "" : "cursor-pointer"}`}>
                  <input type="checkbox" className="mt-1 h-4 w-4" checked={on} disabled={included || !view.canManage || (!on && missing.length > 0)} onChange={() => toggle(a.feature)} />
                  <span className="min-w-0 flex-1">
                    <span className="flex flex-wrap items-baseline justify-between gap-x-2">
                      <span className="font-medium">{a.name}</span>
                      <span className="text-sm tabular-nums">{included ? <Badge tone="success">{t("Included")}</Badge> : `${money(a.monthlyPerLocationMinor, cur)} /${t("month")}`}</span>
                    </span>
                    <span className="block text-sm text-text-muted">{a.description}</span>
                    {!on && missing.length > 0 ? <span className="block text-xs text-warning-text">{t("Needs {what}", { what: missing.map(featureName).join(", ") })}</span> : null}
                  </span>
                </label>
              </li>
            );
          })}
        </ul>
      </fieldset>

      <section className="mt-5 rounded-xl border border-border bg-surface-sunken/50 p-4" aria-live="polite" aria-label={t("Price")}>
        {quote.error ? <SubmitError error={quote.error instanceof ApiError ? quote.error : null} /> : null}
        {quote.data ? <QuotePreview q={quote.data} live={live !== null} featureName={featureName} plans={catalog.plans} /> : <p className="text-sm text-text-muted">{t("Working out the price…")}</p>}
      </section>

      {view.canManage ? (
        <div className="mt-4 flex flex-wrap items-center gap-3">
          <Button icon={<Check />} disabled={s.busy || unchanged || !quote.data} onClick={() => void s.run(null, () => put(API, request))}>
            {live ? t("Apply changes") : t("Start subscription")}
          </Button>
          {live && quote.data?.dueNow ? <span className="text-sm text-text-muted">{t("An invoice for {amount} is issued now.", { amount: money(quote.data.dueNow.totalMinor, cur) })}</span> : null}
        </div>
      ) : <p className="mt-4 text-sm text-text-muted">{t("Only the organization's administrators can change the plan.")}</p>}
      <SubmitError error={s.error} />
    </Card>
  );
}

function QuotePreview({ q, live, featureName, plans }: { q: ChangeQuote; live: boolean; featureName: (f: string) => string; plans: Plan[] }) {
  const t = useT();
  return (
    <div className="grid gap-4 md:grid-cols-2">
      {q.dueNow ? (
        <div>
          <h3 className="text-sm font-semibold">{live ? t("Due now (rest of this period)") : t("First payment")}</h3>
          <QuoteLines q={q.dueNow} />
        </div>
      ) : (
        <div>
          <h3 className="text-sm font-semibold">{t("Due now")}</h3>
          <p className="mt-1 text-sm text-text-muted">{t("Nothing to pay now.")}</p>
        </div>
      )}
      <div>
        <h3 className="text-sm font-semibold">{live ? t("From the next renewal") : t("Each renewal")}</h3>
        <QuoteLines q={q.nextRenewal} />
        {q.removedAtRenewal.length > 0 ? <p className="mt-2 text-xs text-text-muted">{t("Removed at the renewal: {what}. Their records stay readable.", { what: q.removedAtRenewal.map(featureName).join(", ") })}</p> : null}
        {q.planAtRenewal ? <p className="mt-1 text-xs text-text-muted">{t("Moves to {plan} at the renewal.", { plan: plans.find((p) => p.code === q.planAtRenewal)?.name ?? q.planAtRenewal })}</p> : null}
      </div>
    </div>
  );
}

export function QuoteLines({ q }: { q: Quote }) {
  const t = useT();
  return (
    <table className="mt-1 w-full text-sm">
      <caption className="sr-only">{t("Price")}</caption>
      <tbody>
        {q.lines.map((l) => (
          <tr key={l.kind + l.code}>
            <td className="py-0.5 pr-2">{l.description}{l.quantity > 1 ? <span className="text-text-muted"> × {l.quantity}</span> : null}</td>
            <td className="py-0.5 text-right tabular-nums">{money(l.amountMinor, q.currency)}</td>
          </tr>
        ))}
        <tr className="text-text-muted">
          <td className="py-0.5 pr-2">{q.taxName} {q.taxPercent}%</td>
          <td className="py-0.5 text-right tabular-nums">{money(q.taxMinor, q.currency)}</td>
        </tr>
        <tr className="border-t border-border font-semibold">
          <td className="pt-1 pr-2">{t("Total")}</td>
          <td className="pt-1 text-right tabular-nums">{money(q.totalMinor, q.currency)}</td>
        </tr>
      </tbody>
    </table>
  );
}

function Invoices({ view }: { view: BillingView }) {
  const t = useT();
  const s = useSubmit([API, `${API}/quote`, "/api/core/licensing/entitlements", "/api/core/modules", "/api/core/navigation"], t("Payment recorded (simulated)"));
  const labels = useLabels();
  return (
    <Card title={t("Invoices")} icon={<Receipt />} tone="amber">
      <DataTable caption={t("Invoices")} rows={view.invoices} rowKey={(i) => i.id}
        empty={<EmptyState illustration="empty" icon={<Receipt />} title={t("No invoices yet")} description={t("Your first invoice appears when you start a subscription.")} />}
        columns={[
          { header: t("Invoice"), cell: (i) => (
            <span>
              <span className="block font-medium tabular-nums">{i.number}</span>
              <span className="block text-xs text-text-muted">{labels.kind(i.kind)} · {day(i.periodStart)} – {day(i.periodEnd)}</span>
            </span>
          ) },
          { header: t("Amount"), cell: (i) => (
            <details>
              <summary className="cursor-pointer font-semibold tabular-nums">{money(i.quote.totalMinor, i.quote.currency)}</summary>
              <QuoteLines q={i.quote} />
            </details>
          ) },
          { header: t("Status"), cell: (i) => i.status === "paid"
            ? <span><Badge tone="success">{t("Paid")}</Badge><span className="block text-xs text-text-muted">{day(i.paidAt!)} · {i.paymentMethod === "simulated" ? t("simulated") : i.paymentMethod} · {i.paymentReference}</span></span>
            : i.status === "open" ? <span><Badge tone="warning">{t("Due")}</Badge><span className="block text-xs text-text-muted">{t("by {date}", { date: day(i.dueAt) })}</span></span>
            : <Badge tone="neutral">{t("Void")}</Badge> },
          { header: t("Actions"), cell: (i) => i.status === "open" && view.canManage && view.simulatedPayments
            ? <Button variant="secondary" icon={<Wallet />} disabled={s.busy} onClick={() => void s.run(null, () => post(`${API}/invoices/${i.id}/pay`, {}))}>{t("Pay (simulated)")}</Button>
            : null },
        ]} />
      <SubmitError error={s.error} />
    </Card>
  );
}

interface OverviewRow { tenantId: string; tenantName: string; tenantCode: string; planName: string; period: string; status: string; currentPeriodEnd: string; monthlyValueMinor: number; openMinor: number; openInvoices: number }
interface Overview { currency: string; monthlyRecurringMinor: number; openMinor: number; active: number; paymentDue: number; cancelling: number; ended: number; subscriptions: OverviewRow[] }

/** Every organization's subscription for the platform operator (Platform → Subscriptions). */
export function PlatformSubscriptionsPage() {
  const t = useT();
  const o = useApi<Overview>("/api/platform/subscriptions");
  const labels = useLabels();
  const d = o.data;
  return (
    <div className="space-y-6">
      <PageHeader icon={<CreditCard />} tone="indigo" title={t("Subscriptions")} description={t("Every organization's plan, what it is worth each month, and what is unpaid.")} />
      <QueryState error={o.error} isPending={o.isPending} label={t("subscriptions")} />
      {d ? (
        <>
          <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
            <StatCard icon={<Repeat />} tone="teal" label={t("Monthly recurring")} value={money(d.monthlyRecurringMinor, d.currency)} hint={t("Before tax; yearly plans counted per month")} />
            <StatCard icon={<Wallet />} tone="amber" label={t("Unpaid")} value={money(d.openMinor, d.currency)} />
            <StatCard icon={<Building2 />} tone="indigo" label={t("Active")} value={d.active} hint={t("{n} cancelling", { n: d.cancelling })} />
            <StatCard icon={<AlertTriangle />} tone="rose" label={t("Payment due")} value={d.paymentDue} hint={t("{n} ended", { n: d.ended })} />
          </div>
          <Card title={t("Organizations")} icon={<Building2 />} tone="indigo">
            <DataTable caption={t("Subscriptions")} rows={d.subscriptions} rowKey={(r) => r.tenantId}
              empty={<EmptyState illustration="empty" icon={<CreditCard />} title={t("No subscriptions yet")} description={t("Organizations appear here once they choose a plan.")} />}
              columns={[
                { header: t("Organization"), cell: (r) => <span><span className="block font-medium">{r.tenantName}</span><span className="block text-xs text-text-muted">{r.tenantCode}</span></span> },
                { header: t("Plan"), cell: (r) => <span>{r.planName}<span className="block text-xs text-text-muted">{r.period === "yearly" ? t("Yearly") : t("Monthly")} · {t("until {date}", { date: day(r.currentPeriodEnd) })}</span></span> },
                { header: t("Status"), cell: (r) => <Badge tone={statusTone(r.status)}>{labels.status(r.status)}</Badge> },
                { header: t("Per month"), cell: (r) => <span className="tabular-nums">{money(r.monthlyValueMinor, d.currency)}</span> },
                { header: t("Unpaid"), cell: (r) => r.openInvoices > 0 ? <span className="font-semibold tabular-nums text-warning-text">{money(r.openMinor, d.currency)}</span> : <span className="text-text-muted">—</span> },
              ]} />
          </Card>
        </>
      ) : null}
    </div>
  );
}
