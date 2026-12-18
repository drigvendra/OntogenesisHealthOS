import { UpiCard, WhatsAppButton } from "./Share";
import { ExportButton } from "./Reports";
import { Alert, Badge, Button, Card, DataTable, PageHeader, SelectField, StatCard, TextField } from "@healthos/ui-kit";
import { ArrowLeft, Banknote, BadgeCheck, CalendarDays, ClipboardList, Download, FileText, Plus, Receipt, Search, Tags, Trash2, Undo2, Wallet } from "lucide-react";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { ApiError, api, download, post, put, type ClinicCapabilities, type Invoice, type InvoiceSummary, type Receipt as ReceiptData } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { InvoiceStateChip, InvoiceTable, invoiceState, money, PdfButton, toMinor } from "./Clinic";
import { usePreferences, type PriceItem } from "./Estimates";
import { DayCloseCard, InstalmentCard } from "./Operations";

const API = "/api/clinicos";
const METHODS = ["cash", "card", "upi", "bank-transfer", "other"];
const methodLabel = (m: string) => (m === "upi" ? "UPI" : m === "bank-transfer" ? "Bank transfer" : m[0]!.toUpperCase() + m.slice(1));
const pct = (bp: number) => `${(bp / 100).toFixed(bp % 100 === 0 ? 0 : 2)}%`;

function BackLink({ to, label }: { to: string; label: string }) {
  return <Link to={to} className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {label}</Link>;
}

// ---------- billing home ----------

const FILTERS = ["All", "Draft", "Due", "Part paid", "Paid", "Void"] as const;

export function BillingPage() {
  const t = useT();
  const [filter, setFilter] = useState<(typeof FILTERS)[number]>("All");
  const [q, setQ] = useState("");
  const list = useApi<InvoiceSummary[]>(`${API}/invoices`);
  const caps = useApi<ClinicCapabilities>(`${API}/me`).data;
  const all = list.data ?? [];
  const count = (f: string) => (f === "All" ? all.length : all.filter((i) => invoiceState(i).label === f).length);
  const needle = q.trim().toLowerCase();
  const rows = all.filter((i) => (filter === "All" || invoiceState(i).label === filter)
    && (!needle || `${i.number} ${i.patientName} ${i.mrn}`.toLowerCase().includes(needle)));
  const currency = all[0]?.currency ?? "INR";
  const outstanding = all.filter((i) => i.status === "issued").reduce((n, i) => n + i.balanceMinor, 0);
  const billed = all.filter((i) => i.status === "issued").reduce((n, i) => n + i.totalMinor, 0);
  const drafts = count("Draft");
  return (
    <div className="space-y-6">
      <BackLink to="/clinic" label="Clinic" />
      <PageHeader icon={<Wallet />} tone="green" illustration="billing" tips={["Create and issue invoices with GST", "Take cash, card or UPI payments", "Credit notes and refunds", "Close the day by payment method"]} title="Billing"
        description="Invoices, payments and credit notes. Issued invoices are never edited: corrections and refunds are credit notes."
        actions={<span className="flex flex-wrap gap-2">
          <Link className="inline-flex items-center gap-1 text-sm font-medium text-link hover:underline" to="/clinic/price-list"><Tags className="size-4" /> {t("Price list")}</Link>
          <Link className="inline-flex items-center gap-1 text-sm font-medium text-link hover:underline" to="/clinic/estimates"><ClipboardList className="size-4" /> {t("Estimates")}</Link>
          <Link className="inline-flex items-center gap-1 text-sm font-medium text-link hover:underline" to="/clinic/expenses"><Receipt className="size-4" /> {t("Expenses")}</Link>
        </span>} />
      {list.data ? <div className="grid gap-4 sm:grid-cols-3">
        <StatCard icon={<Receipt />} tone="green" label={t("Billed")} value={money(billed, currency)} hint={t("{n} issued invoices", { n: all.filter((i) => i.status === "issued").length })} />
        <StatCard icon={<Wallet />} tone="blue" label={t("Still to collect")} value={money(outstanding, currency)} hint={t("{n} invoices with a balance", { n: count("Due") + count("Part paid") })} />
        <StatCard icon={<ClipboardList />} tone="amber" label={t("Drafts")} value={String(drafts)} hint={drafts ? t("Issue them to collect payment") : t("Nothing waiting")} />
      </div> : null}
      <DayCloseCard />
      <div className="grid gap-6 xl:grid-cols-[minmax(0,1fr)_360px]">
        <Card title="Invoices" icon={<Receipt />} tone="green" actions={
          <ExportButton fileName={`invoices${filter !== "All" ? `-${filter.toLowerCase().replace(" ", "-")}` : ""}.csv`} header={["Number", "Date", "Patient", "Patient ID", "Status", "Currency", "Total", "Paid", "Balance"]}
            rows={rows.map((i) => [i.number, i.createdAt.slice(0, 10), i.patientName, i.mrn, invoiceState(i).label, i.currency, (i.totalMinor / 100).toFixed(2), (i.paidMinor / 100).toFixed(2), (i.balanceMinor / 100).toFixed(2)])} />}>
          <div className="mb-4 flex flex-wrap items-center gap-2">
            <div role="group" aria-label={t("Show")} className="flex flex-wrap gap-1.5">
              {FILTERS.map((f) => (
                <button key={f} type="button" aria-pressed={filter === f} onClick={() => setFilter(f)}
                  className={`inline-flex items-center gap-1.5 rounded-full border px-3 py-1 text-sm font-medium transition ${filter === f ? "border-green-700/40 bg-green-50 text-green-700" : "border-border bg-surface text-text-muted hover:text-text"}`}>
                  {t(f)} <span className="rounded-full bg-surface-sunken px-1.5 text-xs tabular-nums">{count(f)}</span>
                </button>
              ))}
            </div>
            <label className="relative ml-auto min-w-48 flex-1 sm:max-w-64">
              <span className="sr-only">{t("Search invoices")}</span>
              <Search aria-hidden className="pointer-events-none absolute left-2.5 top-1/2 size-4 -translate-y-1/2 text-text-muted" />
              <input type="search" value={q} onChange={(e) => setQ(e.target.value)} placeholder={t("Number, patient or ID")}
                className="w-full rounded-lg border border-border bg-surface py-1.5 pl-8 pr-3 text-sm outline-none focus:border-brand-600 focus:ring-2 focus:ring-brand-600/20" />
            </label>
          </div>
          <QueryState error={list.error} isPending={list.isPending} label="invoices" />
          {list.data ? <InvoiceTable rows={rows} /> : null}
        </Card>
        {caps?.reports ? <AccountsExport /> : null}
      </div>
    </div>
  );
}

function AccountsExport() {
  const [from, setFrom] = useState("");
  const [to, setTo] = useState("");
  const [error, setError] = useState<string | null>(null);
  return (
    <Card title="Export for your accountant" icon={<Download />} tone="slate" description="Invoices and credit notes with taxable value and CGST / SGST / IGST, as CSV.">
      <div className="grid grid-cols-2 gap-2">
        <TextField label="From" type="date" value={from} onChange={(e) => setFrom(e.target.value)} hint="Empty = last 30 days" />
        <TextField label="To" type="date" value={to} onChange={(e) => setTo(e.target.value)} />
      </div>
      <div className="mt-3">
        <Button variant="secondary" icon={<Download />} onClick={() => {
          const q = new URLSearchParams({ ...(from ? { from } : {}), ...(to ? { to } : {}) }).toString();
          void download(`${API}/reports/accounts.csv${q ? `?${q}` : ""}`, `accounts${from ? `-${from}` : ""}${to ? `-${to}` : ""}.csv`)
            .then(() => setError(null)).catch((e: unknown) => setError(e instanceof ApiError ? e.message : "The export failed."));
        }}>Download CSV</Button>
      </div>
      {error ? <div className="mt-2"><Alert tone="warning" title={error} /></div> : null}
    </Card>
  );
}

// ---------- invoice ----------

export function InvoicePage() {
  const { invoiceId } = useParams();
  const path = `${API}/invoices/${invoiceId}`;
  const inv = useApi<Invoice>(path);
  const caps = useApi<ClinicCapabilities>(`${API}/me`).data;
  const i = inv.data;
  const issue = useSubmit([path], "Invoice issued");
  const removeLine = useSubmit([path], "Line removed");
  const options = useSubmit([path], "Updated");
  const [voidReason, setVoidReason] = useState("");
  const voiding = useSubmit([path], "Invoice voided");
  const gst = i?.taxMode === "gst";
  const hasDiscount = (i?.discountMinor ?? 0) > 0;
  return (
    <div className="space-y-6">
      {i ? <BackLink to={`/clinic/patients/${i.patientId}`} label={`${i.patientName} (${i.mrn})`} /> : null}
      <QueryState error={inv.error} isPending={inv.isPending} label="invoice" />
      {i ? (
        <>
          <PageHeader icon={<Receipt />} tone="green" title={`${gst ? "Tax invoice" : "Invoice"} ${i.number}`}
            actions={i.status !== "draft" ? <div className="flex flex-wrap items-start gap-2"><PdfButton path={`${path}/pdf`} fileName={`${i.number}.pdf`} />
              {i.status === "issued" ? <WhatsAppButton patientId={i.patientId} kind="invoice" id={i.id} /> : null}</div> : undefined}
            description={<span className="flex flex-wrap items-center gap-2">{i.patientName} · <InvoiceStateChip invoice={i} />
              {i.issuedAt ? <span>issued {formatDate(i.issuedAt)}</span> : null}
              {gst ? <Badge tone="info">{i.interState ? "IGST (other state)" : "CGST + SGST"}</Badge> : null}</span>} />
          {i.status === "void" ? <Alert tone="warning" title="Void">{i.voidReason}</Alert> : null}
          <div className="grid gap-6 xl:grid-cols-[1fr_380px]">
            <div className="space-y-6">
              <Card title="Lines" icon={<FileText />} tone="slate">
                <DataTable caption="Invoice lines" rows={i.lines} rowKey={(l) => l.id} empty="No lines yet."
                  columns={[
                    { header: "Description", cell: (l) => <span>{l.description}{l.discountReason ? <span className="block text-xs text-text-muted">Discount: {l.discountReason}</span> : null}</span> },
                    ...(gst ? [{ header: "SAC", cell: (l: Invoice["lines"][number]) => l.sacCode ?? "—" }] : []),
                    { header: "Qty", cell: (l) => l.quantity },
                    { header: "Rate", cell: (l) => money(l.unitPriceMinor, i.currency) },
                    ...(hasDiscount ? [{ header: "Discount", cell: (l: Invoice["lines"][number]) => (l.discountMinor ? `−${money(l.discountMinor, i.currency)}` : "—") }] : []),
                    ...(gst ? [{ header: "GST", cell: (l: Invoice["lines"][number]) => `${pct(l.taxRateBp)} · ${money(l.taxMinor, i.currency)}` }] : []),
                    { header: "Amount", cell: (l) => money(l.totalMinor, i.currency) },
                    ...(i.status === "draft" ? [{
                      header: "Remove", cell: (l: Invoice["lines"][number]) => (
                        <Button variant="ghost" icon={<Trash2 />} aria-label={`Remove ${l.description}`} disabled={removeLine.busy}
                          onClick={() => void removeLine.run(null, () => api(`${path}/lines/${l.id}`, { method: "DELETE" }))} />),
                    }] : []),
                  ]} />
                <Totals i={i} />
                {i.status === "draft" ? <AddLine path={path} gst={gst} canDiscount={!!caps?.discount} /> : null}
              </Card>
              <Card title="Payments" icon={<Banknote />} tone="green">
                <DataTable caption="Payments" rows={i.payments} rowKey={(p) => p.id} empty="No payments recorded."
                  columns={[
                    { header: "Receipt", cell: (p) => <Link className="font-mono text-link hover:underline" to={`/clinic/billing/${i.id}/receipts/${p.id}`}>{p.receiptNumber}</Link> },
                    { header: "Amount", cell: (p) => money(p.amountMinor, i.currency) },
                    { header: "Method", cell: (p) => methodLabel(p.method) },
                    { header: "Received", cell: (p) => `${formatDate(p.receivedAt)} · ${p.receivedByName ?? "—"}` },
                  ]} />
              </Card>
              {(i.creditNotes ?? []).length > 0 ? (
                <Card title="Credit notes" icon={<Undo2 />}>
                  <DataTable caption="Credit notes" rows={i.creditNotes ?? []} rowKey={(n) => n.id} empty="No credit notes."
                    columns={[
                      { header: "Number", cell: (n) => <span className="font-mono">{n.number}</span> },
                      { header: "Reason", cell: (n) => n.reason },
                      { header: "Credited", cell: (n) => money(n.totalMinor, i.currency) },
                      { header: "Refunded", cell: (n) => (n.refundMinor ? `${money(n.refundMinor, i.currency)} · ${methodLabel(n.refundMethod ?? "")}` : "—") },
                      { header: "PDF", cell: (n) => <PdfButton path={`${path}/credit-notes/${n.id}/pdf`} fileName={`${n.number}.pdf`} label="PDF" /> },
                    ]} />
                </Card>
              ) : null}
            </div>
            <div className="space-y-6">
              {i.status === "issued" && i.balanceMinor > 0 && i.currency === "INR" ? <UpiCard invoiceId={i.id} /> : null}
              {i.status === "issued" ? (
                <Card title="Balance" icon={<Wallet />} tone="green">
                  <p className="text-2xl font-semibold tabular-nums">{money(i.balanceMinor, i.currency)}</p>
                  <p className="text-sm text-text-muted">
                    {money(i.paidMinor - i.refundedMinor, i.currency)} paid (net) of {money(i.totalMinor - i.creditedMinor, i.currency)}
                    {i.creditedMinor ? ` · ${money(i.creditedMinor, i.currency)} credited` : ""}
                  </p>
                  {i.balanceMinor > 0 ? <RecordPayment invoice={i} path={path} /> : <div className="mt-3"><Alert tone="success" title="Settled" /></div>}
                </Card>
              ) : null}
              {i.status === "issued" ? <InstalmentCard invoice={i} /> : null}
              {i.status === "issued" ? <CreditNoteForm invoice={i} path={path} /> : null}
              {i.status === "draft" ? (
                <Card title="Issue" icon={<BadgeCheck />} tone="green">
                  {gst ? (
                    <label className="mb-3 flex items-center gap-2 text-sm">
                      <input type="checkbox" checked={i.interState} disabled={options.busy}
                        onChange={(e) => void options.run(null, () => put(`${path}/options`, { interState: e.target.checked }))} />
                      Patient is from another state (IGST instead of CGST + SGST)
                    </label>
                  ) : null}
                  <p className="mb-3 text-sm text-text-muted">Issuing freezes the lines and total; corrections afterwards are credit notes.</p>
                  <SubmitError error={issue.error} />
                  <Button disabled={issue.busy || i.lines.length === 0} onClick={() => void issue.run(null, () => post(`${path}/issue`, {}))}>Issue invoice</Button>
                </Card>
              ) : null}
              {i.status !== "void" && i.payments.length === 0 && !i.creditedMinor ? (
                <Card title="Void" icon={<Receipt />} tone="green">
                  <form className="space-y-2" onSubmit={(e) => void voiding.run(e, () => post(`${path}/void`, { reason: voidReason }))}>
                    <TextField label="Reason" value={voidReason} onChange={(e) => setVoidReason(e.target.value)} required maxLength={500} />
                    <SubmitError error={voiding.error} />
                    <Button type="submit" variant="danger" disabled={voiding.busy}>Void invoice</Button>
                  </form>
                </Card>
              ) : null}
            </div>
          </div>
        </>
      ) : null}
    </div>
  );
}

function Totals({ i }: { i: Invoice }) {
  const gst = i.taxMode === "gst";
  const rows: [string, number, boolean][] = [];
  if (i.discountMinor || gst) rows.push(["Gross amount", i.grossMinor, false]);
  if (i.discountMinor) rows.push(["Discounts", -i.discountMinor, false]);
  if (gst) {
    rows.push(["Taxable value", i.taxableMinor, false]);
    if (i.interState) rows.push(["IGST", i.taxMinor, false]);
    else { rows.push(["CGST", Math.floor(i.taxMinor / 2), false]); rows.push(["SGST", i.taxMinor - Math.floor(i.taxMinor / 2), false]); }
  }
  rows.push(["Total", i.totalMinor, true]);
  return (
    <dl className="mt-3 ml-auto max-w-xs space-y-1 text-sm">
      {rows.map(([label, value, strong]) => (
        <div key={label} className={`flex justify-between gap-6 ${strong ? "border-t border-border pt-1 text-base font-semibold" : ""}`}>
          <dt>{label}</dt><dd className="tabular-nums">{value < 0 ? `−${money(-value, i.currency)}` : money(value, i.currency)}</dd>
        </div>
      ))}
    </dl>
  );
}

function AddLine({ path, gst, canDiscount }: { path: string; gst: boolean; canDiscount: boolean }) {
  const prices = useApi<PriceItem[]>(`${API}/price-list`);
  const [f, setF] = useState({ priceItemId: "", description: "", quantity: "1", price: "", discount: "", discountReason: "", taxRate: "", sac: "" });
  const s = useSubmit([path], "Line added");
  const minor = toMinor(f.price);
  const discountMinor = f.discount ? toMinor(f.discount) : 0;
  const choose = (id: string) => {
    const p = prices.data?.find((x) => x.id === id);
    setF(p ? { ...f, priceItemId: p.id, description: p.name, price: (p.priceMinor / 100).toFixed(2), taxRate: String(p.taxRateBp / 100), sac: p.sacCode ?? "" } : { ...f, priceItemId: "" });
  };
  return (
    <form className="mt-4 space-y-3 rounded-lg border border-dashed border-border p-3" onSubmit={(e) => void s.run(e, () => post(`${path}/lines`, {
      priceItemId: f.priceItemId || null, description: f.description, quantity: Number(f.quantity), unitPriceMinor: minor,
      discountMinor: discountMinor || null, discountReason: f.discountReason || null,
      taxRateBp: gst && f.taxRate !== "" ? Math.round(Number(f.taxRate) * 100) : null, sacCode: gst ? f.sac || null : null,
    })).then((ok) => ok && setF({ priceItemId: "", description: "", quantity: "1", price: "", discount: "", discountReason: "", taxRate: "", sac: "" }))}>
      <p className="text-sm font-medium">Add a line</p>
      <div className="grid gap-2 sm:grid-cols-[1.4fr_1.6fr_70px_120px]">
        <SelectField label="From price list" value={f.priceItemId} onChange={(e) => choose(e.target.value)}>
          <option value="">Custom…</option>
          {(prices.data ?? []).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
        </SelectField>
        <TextField label="Description" value={f.description} onChange={(e) => setF({ ...f, description: e.target.value })} required maxLength={200} />
        <TextField label="Qty" inputMode="numeric" value={f.quantity} onChange={(e) => setF({ ...f, quantity: e.target.value })} required />
        <TextField label="Unit price" inputMode="decimal" value={f.price} onChange={(e) => setF({ ...f, price: e.target.value })} required placeholder="0.00" />
      </div>
      {gst || canDiscount ? (
        <div className="grid gap-2 sm:grid-cols-4">
          {gst ? <TextField label="GST %" inputMode="decimal" value={f.taxRate} onChange={(e) => setF({ ...f, taxRate: e.target.value })} placeholder="0" /> : null}
          {gst ? <TextField label="SAC code" inputMode="numeric" value={f.sac} onChange={(e) => setF({ ...f, sac: e.target.value })} maxLength={8} /> : null}
          {canDiscount ? <TextField label="Discount" inputMode="decimal" value={f.discount} onChange={(e) => setF({ ...f, discount: e.target.value })} placeholder="0.00" /> : null}
          {canDiscount && f.discount ? <TextField label="Discount reason" value={f.discountReason} onChange={(e) => setF({ ...f, discountReason: e.target.value })} required maxLength={300} /> : null}
        </div>
      ) : null}
      <SubmitError error={s.error} />
      <Button type="submit" variant="secondary" icon={<Plus />} disabled={s.busy || minor === null || discountMinor === null}>Add line</Button>
    </form>
  );
}

function RecordPayment({ invoice, path }: { invoice: Invoice; path: string }) {
  const navigate = useNavigate();
  const [amount, setAmount] = useState(() => (invoice.balanceMinor / 100).toFixed(2));
  const [method, setMethod] = useState("cash");
  const [reference, setReference] = useState("");
  const s = useSubmit([path], "Payment recorded");
  const minor = toMinor(amount);
  return (
    <form className="mt-4 space-y-2" onSubmit={(e) => void s.run(e, async () => {
      const receipt = await post<ReceiptData>(`${path}/payments`, { amountMinor: minor, method, reference: reference || null });
      navigate(`/clinic/billing/${invoice.id}/receipts/${receipt.paymentId}`);
    })}>
      <TextField label="Amount" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} required />
      <SelectField label="Method" value={method} onChange={(e) => setMethod(e.target.value)}>
        {METHODS.map((m) => <option key={m} value={m}>{methodLabel(m)}</option>)}
      </SelectField>
      <TextField label="Reference (optional)" value={reference} onChange={(e) => setReference(e.target.value)} maxLength={100} hint="e.g. UPI transaction ID" />
      <SubmitError error={s.error} />
      <Button type="submit" icon={<Banknote />} disabled={s.busy || minor === null || minor <= 0}>Record payment</Button>
    </form>
  );
}

function CreditNoteForm({ invoice, path }: { invoice: Invoice; path: string }) {
  const [open, setOpen] = useState(false);
  const [amounts, setAmounts] = useState<Record<string, string>>({});
  const [reason, setReason] = useState("");
  const [refund, setRefund] = useState("");
  const [method, setMethod] = useState("cash");
  const s = useSubmit([path], "Credit note issued");
  const creditable = invoice.lines.filter((l) => l.taxableMinor - l.creditedTaxableMinor > 0);
  if (creditable.length === 0) return null;
  if (!open) return <Button variant="secondary" icon={<Undo2 />} onClick={() => setOpen(true)}>Issue a credit note…</Button>;
  const lines = creditable.map((l) => ({ l, minor: amounts[l.id] ? toMinor(amounts[l.id]!) : 0 }));
  const valid = lines.some((x) => (x.minor ?? 0) > 0) && lines.every((x) => x.minor !== null && x.minor <= x.l.taxableMinor - x.l.creditedTaxableMinor);
  const refundMinor = refund ? toMinor(refund) : 0;
  return (
    <Card title="Credit note" icon={<Undo2 />} description={`Reduces what the patient owes${invoice.taxMode === "gst" ? " (with the matching GST)" : ""}; optionally records money returned.`}>
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(`${path}/credit-notes`, {
        reason, refundMinor: refundMinor || null, refundMethod: refundMinor ? method : null,
        lines: lines.filter((x) => (x.minor ?? 0) > 0).map((x) => ({ invoiceLineId: x.l.id, taxableMinor: x.minor })),
      })).then((ok) => { if (ok) { setOpen(false); setAmounts({}); setReason(""); setRefund(""); } })}>
        {lines.map(({ l }) => (
          <TextField key={l.id} label={`${l.description} (up to ${money(l.taxableMinor - l.creditedTaxableMinor, invoice.currency)}${invoice.taxMode === "gst" ? " before GST" : ""})`}
            inputMode="decimal" value={amounts[l.id] ?? ""} onChange={(e) => setAmounts({ ...amounts, [l.id]: e.target.value })} placeholder="0.00" />
        ))}
        <TextField label="Reason" value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={500} />
        <div className="grid grid-cols-2 gap-2">
          <TextField label="Refund now (optional)" inputMode="decimal" value={refund} onChange={(e) => setRefund(e.target.value)} placeholder="0.00" />
          <SelectField label="Refund method" value={method} onChange={(e) => setMethod(e.target.value)} disabled={!refund}>
            {METHODS.map((m) => <option key={m} value={m}>{methodLabel(m)}</option>)}
          </SelectField>
        </div>
        <SubmitError error={s.error} />
        <div className="flex gap-2">
          <Button type="submit" disabled={s.busy || !valid || refundMinor === null}>Issue credit note</Button>
          <Button variant="ghost" onClick={() => setOpen(false)}>Cancel</Button>
        </div>
      </form>
    </Card>
  );
}
