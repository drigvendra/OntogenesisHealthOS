import { WhatsAppButton } from "./Share";
import { SignButton, SignedMark, useSignatures } from "./Signature";
import { currentLocale, useT } from "../i18n";
import { ExportButton } from "./Reports";
import { Alert, Badge, Button, Card, DataTable, EmptyState, HelpPanel, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { ArrowLeft, CheckCircle2, ClipboardList, FileDown, Plus, Receipt, Search, Tags, Trash2, XCircle } from "lucide-react";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { ApiError, download, post, put } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { money, toMinor } from "./Clinic";

export interface PriceItem { id: string; code: string; name: string; category: string | null; priceMinor: number; active: boolean; taxRateBp: number; sacCode: string | null }
interface EstimateLine { id: string; priceItemId: string | null; description: string; tooth: number | null; quantity: number; unitPriceMinor: number; amountMinor: number }
export interface Estimate {
  id: string; number: string; patientId: string; patientName: string; mrn: string; encounterId: string | null; currency: string; status: "draft" | "issued" | "accepted" | "declined";
  expired: boolean; validUntil: string; notes: string | null; totalMinor: number; createdAt: string; issuedAt: string | null; decidedAt: string | null; decidedByName: string | null;
  decisionMethod: string | null; decisionNote: string | null; invoiceId: string | null; invoiceNumber: string | null; lines: EstimateLine[];
}
export interface EstimateSummary { id: string; number: string; patientId: string; patientName: string; mrn: string; currency: string; status: string; expired: boolean; validUntil: string; totalMinor: number; createdAt: string; invoiceId: string | null }

const API = "/api/clinicos";
const PRICES = `${API}/price-list`;

const dateOnly = (d: string) => {
  const [y, m, dd] = d.split("-").map(Number);
  return new Date(y ?? 1970, (m ?? 1) - 1, dd ?? 1).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "numeric" });
};

export function EstimateStatus({ e }: { e: { status: string; expired: boolean; invoiceId: string | null } }) {
  if (e.status === "accepted") return <Badge tone="success">{e.invoiceId ? "Accepted · invoiced" : "Accepted"}</Badge>;
  if (e.status === "declined") return <Badge>Declined</Badge>;
  if (e.status === "issued") return e.expired ? <Badge tone="danger">Expired</Badge> : <Badge tone="info">Awaiting decision</Badge>;
  return <Badge tone="warning">Draft</Badge>;
}

function BackLink({ to, label }: { to: string; label: string }) {
  return <Link to={to} className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {label}</Link>;
}

// ---------- price list ----------

export const usePreferences = () => useApi<{ currency: string; paperSize: string; estimateValidDays: number; appointmentMinutes: number; taxMode: "none" | "gst" }>(`${API}/preferences`).data;

export function PriceListPage() {
  const list = useApi<PriceItem[]>(`${PRICES}?all=true`);
  const [q, setQ] = useState("");
  const prefs = usePreferences();
  const currency = prefs?.currency ?? "INR";
  const gst = prefs?.taxMode === "gst";
  const rows = (list.data ?? []).filter((p) => !q || `${p.code} ${p.name} ${p.category ?? ""}`.toLowerCase().includes(q.toLowerCase()));
  return (
    <div className="space-y-6">
      <BackLink to="/clinic/billing" label="Billing" />
      <PageHeader icon={<Tags />} tone="green" illustration="billing" tips={["Treatments and fees", "GST rate and SAC code", "Retire old prices safely"]} title="Price list" description="Your clinic's treatments and their prices. Estimates take the current price; issued estimates and invoices never change when prices do." />
      <div className="grid gap-6 xl:grid-cols-[1fr_360px]">
        <Card title="Treatments" icon={<Tags />} tone="green">
          <div className="mb-4 max-w-sm"><TextField label="Search" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Code, name or category" /></div>
          <QueryState error={list.error} isPending={list.isPending} label="price list" />
          {list.data ? (
            <DataTable caption="Price list" rows={rows} rowKey={(p) => p.id}
              empty={<EmptyState illustration="empty" icon={<Tags />} title="No treatments yet" description="Add your treatments and prices with the form on this page." />}
              columns={[
                { header: "Code", cell: (p) => <code className="text-xs">{p.code}</code> },
                { header: "Treatment", cell: (p) => <span className={p.active ? "" : "text-text-muted line-through"}>{p.name}</span> },
                { header: "Category", cell: (p) => p.category ?? "—" },
                ...(gst ? [{ header: "GST", cell: (p: PriceItem) => `${p.taxRateBp / 100}%${p.sacCode ? ` · SAC ${p.sacCode}` : ""}` }] : []),
                { header: "Price", cell: (p) => <PriceCell item={p} currency={currency} /> },
              ]} />
          ) : null}
        </Card>
        <AddPriceItem gst={gst} />
      </div>
    </div>
  );
}

function PriceCell({ item, currency }: { item: PriceItem; currency: string }) {
  const [editing, setEditing] = useState(false);
  const [price, setPrice] = useState((item.priceMinor / 100).toFixed(2));
  const s = useSubmit([`${PRICES}?all=true`, PRICES], "Price updated");
  if (!editing) {
    return (
      <span className="flex items-center gap-2">
        <span className="tabular-nums">{money(item.priceMinor, currency)}</span>
        <Button variant="ghost" onClick={() => setEditing(true)}>Edit</Button>
        <Button variant="ghost" disabled={s.busy} onClick={() => void s.run(null, () => put(`${PRICES}/${item.id}`, { ...item, active: !item.active }))}>
          {item.active ? "Retire" : "Restore"}
        </Button>
      </span>
    );
  }

  const minor = toMinor(price);
  return (
    <form className="flex items-end gap-2" onSubmit={(e) => void s.run(e, () => put(`${PRICES}/${item.id}`, { ...item, priceMinor: minor })).then((ok) => ok && setEditing(false))}>
      <TextField label={`New price for ${item.code}`} inputMode="decimal" value={price} onChange={(e) => setPrice(e.target.value)} />
      <Button type="submit" variant="secondary" disabled={s.busy || minor === null}>Save</Button>
      <Button variant="ghost" onClick={() => setEditing(false)}>Cancel</Button>
      <SubmitError error={s.error} />
    </form>
  );
}

function AddPriceItem({ gst }: { gst: boolean }) {
  const [f, setF] = useState({ code: "", name: "", category: "", price: "", taxRate: "", sac: "" });
  const s = useSubmit([`${PRICES}?all=true`, PRICES], "Treatment added");
  const minor = toMinor(f.price);
  return (
    <Card title="Add a treatment" icon={<Plus />} tone="teal">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(PRICES, {
        code: f.code, name: f.name, category: f.category || null, priceMinor: minor,
        taxRateBp: f.taxRate ? Math.round(Number(f.taxRate) * 100) : 0, sacCode: f.sac || null,
      })).then((ok) => ok && setF({ code: "", name: "", category: f.category, price: "", taxRate: f.taxRate, sac: f.sac }))}>
        <TextField label="Code" value={f.code} onChange={(e) => setF({ ...f, code: e.target.value.toUpperCase() })} required maxLength={30} hint="e.g. REST-COMP" />
        <TextField label="Treatment" value={f.name} onChange={(e) => setF({ ...f, name: e.target.value })} required maxLength={200} />
        <TextField label="Category (optional)" value={f.category} onChange={(e) => setF({ ...f, category: e.target.value })} maxLength={60} hint="e.g. Restorative, Endodontics" />
        <TextField label="Price" inputMode="decimal" value={f.price} onChange={(e) => setF({ ...f, price: e.target.value })} required placeholder="0.00" />
        {gst ? (
          <div className="grid grid-cols-2 gap-2">
            <TextField label="GST %" inputMode="decimal" value={f.taxRate} onChange={(e) => setF({ ...f, taxRate: e.target.value })} placeholder="0" hint="Confirm with your accountant" />
            <TextField label="SAC code" inputMode="numeric" value={f.sac} onChange={(e) => setF({ ...f, sac: e.target.value })} maxLength={8} />
          </div>
        ) : null}
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Plus />} disabled={s.busy || minor === null}>Add</Button>
      </form>
    </Card>
  );
}

// ---------- estimates ----------

export function EstimatesPage() {
  const [status, setStatus] = useState("");
  const list = useApi<EstimateSummary[]>(`${API}/estimates${status ? `?status=${status}` : ""}`);
  return (
    <div className="space-y-6">
      <BackLink to="/clinic/billing" label="Billing" />
      <PageHeader icon={<ClipboardList />} tone="green" illustration="documents" tips={["Price a treatment plan", "Patient accepts or declines", "Turn an accepted estimate into an invoice"]} title="Treatment estimates" description="Priced treatment plans for patients. Once issued an estimate is fixed; when the patient accepts, it becomes an invoice." />
      <Card title="Estimates" icon={<ClipboardList />} tone="green" actions={<div className="flex items-end gap-2"><SelectField label="Status" value={status} onChange={(e) => setStatus(e.target.value)}>
        <option value="">All</option><option value="draft">Draft</option><option value="issued">Awaiting decision</option><option value="accepted">Accepted</option><option value="declined">Declined</option>
      </SelectField>
      <ExportButton fileName={`estimates${status ? `-${status}` : ""}.csv`} header={["Number", "Date", "Patient", "Patient ID", "Status", "Valid until", "Currency", "Total"]}
        rows={(list.data ?? []).map((e) => [e.number, e.createdAt.slice(0, 10), e.patientName, e.mrn, e.expired ? "expired" : e.status, e.validUntil, e.currency, (e.totalMinor / 100).toFixed(2)])} />
      </div>}>
        <QueryState error={list.error} isPending={list.isPending} label="estimates" />
        {list.data ? <EstimateTable rows={list.data} /> : null}
      </Card>
      <HelpPanel title="Creating an estimate">Start from a patient's record, or from the dental chart to price the open treatment plan.</HelpPanel>
    </div>
  );
}

export function EstimateTable({ rows, showPatient = true }: { rows: EstimateSummary[]; showPatient?: boolean }) {
  return (
    <DataTable caption="Estimates" rows={rows} rowKey={(e) => e.id} empty={<EmptyState illustration="documents" icon={<Search />} title="No estimates" />}
      columns={[
        { header: "Number", cell: (e) => <Link className="font-mono font-medium text-link hover:underline" to={`/clinic/estimates/${e.id}`}>{e.number}</Link> },
        ...(showPatient ? [{ header: "Patient", cell: (e: EstimateSummary) => `${e.patientName} (${e.mrn})` }] : []),
        { header: "Total", cell: (e) => money(e.totalMinor, e.currency) },
        { header: "Valid until", cell: (e) => dateOnly(e.validUntil) },
        { header: "Status", cell: (e) => <EstimateStatus e={e} /> },
      ]} />
  );
}

/** Creates a draft estimate and opens it. */
export function NewEstimateButton({ patientId, encounterId, lines, label = "New estimate" }: {
  patientId: string; encounterId?: string; lines?: { priceItemId: string | null; description: string; tooth: number | null; quantity: number; unitPriceMinor: number | null }[]; label?: string;
}) {
  const navigate = useNavigate();
  const s = useSubmit([]);
  return (
    <span className="inline-flex flex-col gap-2">
      <Button variant="secondary" icon={<Plus />} disabled={s.busy} onClick={() => void s.run(null, async () => {
        const est = await post<Estimate>(`${API}/estimates`, { patientId, encounterId: encounterId ?? null, lines: lines ?? [] });
        navigate(`/clinic/estimates/${est.id}`);
      })}>{label}</Button>
      <SubmitError error={s.error} />
    </span>
  );
}

interface DraftLine { priceItemId: string; description: string; tooth: string; quantity: string; price: string }

export function EstimatePage() {
  const { estimateId } = useParams();
  const path = `${API}/estimates/${estimateId}`;
  const est = useApi<Estimate>(path);
  const e = est.data;
  return (
    <div className="space-y-6">
      {e ? <BackLink to={`/clinic/patients/${e.patientId}`} label={`${e.patientName} (${e.mrn})`} /> : null}
      <QueryState error={est.error} isPending={est.isPending} label="estimate" />
      {e ? (
        <>
          <PageHeader icon={<ClipboardList />} tone="green" title={`Estimate ${e.number}`}
            description={<span className="flex flex-wrap items-center gap-2">{e.patientName} · valid until {dateOnly(e.validUntil)} · <EstimateStatus e={e} /></span>}
            actions={e.status !== "draft" ? <div className="flex flex-wrap items-start gap-2"><EstimatePdf path={path} number={e.number} />
              <WhatsAppButton patientId={e.patientId} kind="estimate" id={e.id} /></div> : undefined} />
          {e.status === "draft" ? <EstimateEditor key={e.lines.map((l) => l.id).join()} e={e} path={path} /> : <EstimateView e={e} />}
          {e.status === "issued" && !e.expired ? <Decision path={path} /> : null}
          {e.status === "issued" && e.expired ? <Alert tone="warning" title="This estimate has expired">Prepare a new estimate with current prices.</Alert> : null}
          {e.status !== "draft" && e.decidedAt ? (
            <Alert tone={e.status === "accepted" ? "success" : "info"} title={`${e.status === "accepted" ? "Accepted" : "Declined"} ${formatDate(e.decidedAt)} (${e.decisionMethod}), recorded by ${e.decidedByName ?? "—"}`}>
              {e.decisionNote}
            </Alert>
          ) : null}
          {e.status !== "draft" && e.decidedAt ? <EstimateSignature e={e} invalidate={[path]} /> : null}
          {e.status === "accepted" ? <ToInvoice e={e} path={path} /> : null}
        </>
      ) : null}
    </div>
  );
}

function EstimatePdf({ path, number }: { path: string; number: string }) {
  const [error, setError] = useState<string | null>(null);
  return (
    <span className="inline-flex flex-col gap-2">
      <Button variant="secondary" icon={<FileDown />} onClick={() => void download(`${path}/pdf`, `${number}.pdf`).then(() => setError(null))
        .catch((err: unknown) => setError(err instanceof ApiError ? err.message : "The PDF could not be produced."))}>Download PDF</Button>
      {error ? <Alert tone="warning" title={error} /> : null}
    </span>
  );
}

function EstimateView({ e }: { e: Estimate }) {
  return (
    <Card title="Treatments" icon={<ClipboardList />} tone="green">
      <DataTable caption="Estimate lines" rows={e.lines} rowKey={(l) => l.id} empty="No treatments."
        columns={[
          { header: "Treatment", cell: (l) => l.description },
          { header: "Tooth", cell: (l) => l.tooth ?? "—" },
          { header: "Qty", cell: (l) => l.quantity },
          { header: "Unit price", cell: (l) => money(l.unitPriceMinor, e.currency) },
          { header: "Amount", cell: (l) => money(l.amountMinor, e.currency) },
        ]} />
      <p className="mt-3 text-right text-base font-semibold">Estimated total {money(e.totalMinor, e.currency)}</p>
      {e.notes ? <p className="mt-2 text-sm text-text-muted">{e.notes}</p> : null}
    </Card>
  );
}

function EstimateEditor({ e, path }: { e: Estimate; path: string }) {
  const prices = useApi<PriceItem[]>(PRICES);
  const [lines, setLines] = useState<DraftLine[]>(e.lines.length
    ? e.lines.map((l) => ({ priceItemId: l.priceItemId ?? "", description: l.description, tooth: l.tooth?.toString() ?? "", quantity: String(l.quantity), price: (l.unitPriceMinor / 100).toFixed(2) }))
    : [{ priceItemId: "", description: "", tooth: "", quantity: "1", price: "" }]);
  const [days, setDays] = useState("");
  const [notes, setNotes] = useState(e.notes ?? "");
  const save = useSubmit([path], "Estimate saved");
  const issue = useSubmit([path], "Estimate issued");
  const set = (i: number, patch: Partial<DraftLine>) => setLines(lines.map((l, n) => (n === i ? { ...l, ...patch } : l)));
  const payload = () => ({
    validDays: days ? Number(days) : null, notes: notes || null,
    lines: lines.filter((l) => l.description.trim() || l.priceItemId).map((l) => ({
      priceItemId: l.priceItemId || null, description: l.description || null, tooth: l.tooth ? Number(l.tooth) : null, quantity: Number(l.quantity) || 1, unitPriceMinor: toMinor(l.price),
    })),
  });
  const total = lines.reduce((sum, l) => sum + (toMinor(l.price) ?? 0) * (Number(l.quantity) || 0), 0);
  return (
    <Card title="Treatments" icon={<ClipboardList />} tone="green" actions={<Badge tone="warning">Draft</Badge>} description="Choose treatments from your price list or type your own. Prices can be adjusted for this patient.">
      <form className="space-y-3" onSubmit={(ev) => void save.run(ev, () => put(path, payload()))}>
        <ol className="space-y-3">
          {lines.map((l, i) => (
            <li key={i} className="grid gap-2 rounded-lg border border-border p-3 md:grid-cols-[1.4fr_1.6fr_80px_70px_120px_auto] md:items-end">
              <SelectField label={`Treatment ${i + 1}`} value={l.priceItemId} onChange={(ev) => {
                const item = prices.data?.find((p) => p.id === ev.target.value);
                set(i, item ? { priceItemId: item.id, description: item.name, price: (item.priceMinor / 100).toFixed(2) } : { priceItemId: "" });
              }}>
                <option value="">Custom treatment…</option>
                {(prices.data ?? []).map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
              </SelectField>
              <TextField label="Description" value={l.description} onChange={(ev) => set(i, { description: ev.target.value })} maxLength={200} />
              <TextField label="Tooth" inputMode="numeric" value={l.tooth} onChange={(ev) => set(i, { tooth: ev.target.value })} placeholder="46" />
              <TextField label="Qty" inputMode="numeric" value={l.quantity} onChange={(ev) => set(i, { quantity: ev.target.value })} />
              <TextField label="Unit price" inputMode="decimal" value={l.price} onChange={(ev) => set(i, { price: ev.target.value })} placeholder="0.00" />
              <Button variant="ghost" icon={<Trash2 />} aria-label={`Remove treatment ${i + 1}`} disabled={lines.length === 1} onClick={() => setLines(lines.filter((_, n) => n !== i))} />
            </li>
          ))}
        </ol>
        <Button variant="secondary" icon={<Plus />} onClick={() => setLines([...lines, { priceItemId: "", description: "", tooth: "", quantity: "1", price: "" }])}>Add treatment</Button>
        <div className="grid gap-3 sm:grid-cols-[160px_1fr]">
          <TextField label="Valid for (days)" inputMode="numeric" value={days} onChange={(ev) => setDays(ev.target.value)} hint="Empty = clinic default" />
          <TextField label="Notes for the patient (optional)" value={notes} onChange={(ev) => setNotes(ev.target.value)} maxLength={1000} />
        </div>
        <p className="text-right text-base font-semibold">Estimated total {money(total, e.currency)}</p>
        <SubmitError error={save.error} />
        <SubmitError error={issue.error} />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" variant="secondary" disabled={save.busy}>Save draft</Button>
          <Button disabled={issue.busy || save.busy} onClick={() => void save.run(null, () => put(path, payload())).then((ok) => ok && issue.run(null, () => post(`${path}/issue`, {})))}>
            Issue estimate
          </Button>
        </div>
      </form>
    </Card>
  );
}

/** The patient's own signature on the decision, captured on a tablet (optional; the decision itself is already recorded). */
function EstimateSignature({ e, invalidate }: { e: Estimate; invalidate: string[] }) {
  const t = useT();
  const sig = useSignatures(e.patientId).data?.find((x) => x.subjectKind === "estimate" && x.subjectId === e.id);
  const total = new Intl.NumberFormat("en-IN", { style: "currency", currency: e.currency }).format(e.totalMinor / 100);
  const statement = e.status === "accepted"
    ? t("I have read treatment estimate {number} for {total}. The proposed treatment and its cost were explained to me, and I accept it.", { number: e.number, total })
    : t("I have read treatment estimate {number} for {total}. The proposed treatment and its cost were explained to me, and I decline it for now.", { number: e.number, total });
  return (
    <div className="flex flex-wrap items-center gap-3">
      {sig ? <SignedMark patientId={e.patientId} sig={sig} />
        : <SignButton patientId={e.patientId} subjectKind="estimate" subjectId={e.id} statement={statement} defaultSigner={e.patientName} invalidate={invalidate} label={t("Patient signs the decision")} />}
    </div>
  );
}

function Decision({ path }: { path: string }) {
  const [method, setMethod] = useState("in-person");
  const [note, setNote] = useState("");
  const s = useSubmit([path], "Decision recorded");
  const decide = (accepted: boolean) => void s.run(null, () => post(`${path}/decision`, { accepted, method, note: note || null }));
  return (
    <Card title="Patient's decision" icon={<CheckCircle2 />} tone="green" description="Record what the patient decided and how they told you.">
      <div className="grid gap-3 sm:grid-cols-[180px_1fr]">
        <SelectField label="How" value={method} onChange={(e) => setMethod(e.target.value)}>
          <option value="in-person">In person</option><option value="phone">By phone</option><option value="written">In writing</option><option value="other">Other</option>
        </SelectField>
        <TextField label="Note (optional)" value={note} onChange={(e) => setNote(e.target.value)} maxLength={500} />
      </div>
      <SubmitError error={s.error} />
      <div className="mt-3 flex flex-wrap gap-2">
        <Button icon={<CheckCircle2 />} disabled={s.busy} onClick={() => decide(true)}>Patient accepts</Button>
        <Button variant="secondary" icon={<XCircle />} disabled={s.busy} onClick={() => decide(false)}>Patient declines</Button>
      </div>
    </Card>
  );
}

function ToInvoice({ e, path }: { e: Estimate; path: string }) {
  const navigate = useNavigate();
  const s = useSubmit([path], "Invoice created");
  if (e.invoiceId) {
    return <Link className="inline-flex items-center gap-2 font-medium text-link hover:underline" to={`/clinic/billing/${e.invoiceId}`}><Receipt className="size-4" /> Open invoice {e.invoiceNumber}</Link>;
  }

  return (
    <Card title="Bill the treatment" icon={<Receipt />} tone="green" description="Creates a draft invoice with the accepted treatments and prices. You can adjust it before issuing.">
      <SubmitError error={s.error} />
      <Button icon={<Receipt />} disabled={s.busy} onClick={() => void s.run(null, async () => {
        const updated = await post<Estimate>(`${path}/invoice`, {});
        if (updated.invoiceId) navigate(`/clinic/billing/${updated.invoiceId}`);
      })}>Create invoice</Button>
    </Card>
  );
}
