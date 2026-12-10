import { Alert, Badge, Button, Card, DataTable, EmptyState, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { ArrowLeft, Bell, ClipboardPlus, Contrast, Download, Eye, FileImage, Glasses, History, ListTodo, Plus, ScanEye, Sun, Toothbrush, ZoomIn, ZoomOut } from "lucide-react";
import { useEffect, useState, type ReactNode } from "react";
import { Link, useParams } from "react-router";
import { api, download, post } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { NewEstimateButton, type PriceItem } from "./Estimates";
import { currentLocale, useT } from "../i18n";
import { LabOrdersCard, OpenLabOrdersCard, PerioCard } from "./DentalExtras";

// ---------- types (pack APIs) ----------

interface ToothState { tooth: number; condition: string; surfaces: string; recordedAt: string }
interface Finding { id: string; tooth: number; surfaces: string; condition: string; note: string | null; recordedAt: string; recordedByName: string | null; enteredInError: boolean; errorReason: string | null }
export interface StageAction { id: string; label: string; requiresESignature: boolean }
interface PlanItem { id: string; tooth: number | null; surfaces: string; procedure: string; note: string | null; stage: string; stageLabel: string; finished: boolean; available: StageAction[]; createdAt: string }
interface RecallItem { id: string; patientId: string; patientName: string | null; mrn: string | null; dueOn: string; reason: string; status: string; overdue: boolean }
interface DentalImage {
  id: string; kind: string; tooth: number | null; takenOn: string; note: string | null; fileName: string; contentType: string; sizeBytes: number; viewable: boolean;
  uploadedAt: string; uploadedByName: string | null; enteredInError: boolean; errorReason: string | null;
}
interface DentalChart {
  patientId: string; patientName: string; mrn: string; teeth: ToothState[]; findings: Finding[]; plan: PlanItem[]; recalls: RecallItem[];
  form: { source: string; version: number | null; conditions: string[]; surfaces: string[]; hasRecall: boolean }; images: DentalImage[] | null; canWrite?: boolean;
}

const DENTAL = "/api/specialty/dental";

export const dateOnly = (d: string) => {
  const [y, m, dd] = d.split("-").map(Number);
  return new Date(y ?? 1970, (m ?? 1) - 1, dd ?? 1).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "numeric" });
};

export function BackLink({ to, label }: { to: string; label: string }) {
  return <Link to={to} className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {label}</Link>;
}

/** Actions on a pack item moved through a published workflow (stage or follow-up). */
export function StepButtons({ actions, path, invalidate, needsComment }: { actions: StageAction[]; path: string; invalidate: string[]; needsComment?: (id: string) => boolean }) {
  const t = useT();
  const [comment, setComment] = useState("");
  const s = useSubmit(invalidate, t("Done"));
  if (actions.length === 0) return null;
  const commentNeeded = actions.some((a) => needsComment?.(a.id));
  return (
    <div className="mt-2 flex flex-wrap items-end gap-2">
      {commentNeeded ? <div className="min-w-56 flex-1"><TextField label={t("Findings at review")} value={comment} onChange={(e) => setComment(e.target.value)} maxLength={2000} /></div> : null}
      {actions.map((a) => (
        <Button key={a.id} variant="secondary" disabled={s.busy} onClick={() => void s.run(null, () => post(`${path}/${a.id}`, { comment: comment || null }))}>{a.label}</Button>
      ))}
      <div className="w-full"><SubmitError error={s.error} /></div>
    </div>
  );
}

// ---------- dental ----------

/** Fill (surface) and swatch colours per finding; text never carries the colour alone — every tooth also has a label. */
const conditionFill: Record<string, string> = {
  caries: "fill-danger-600",
  fracture: "fill-warning-700",
  restoration: "fill-brand-600",
  sound: "fill-success-600",
  other: "fill-accent-500",
};
const conditionSwatch: Record<string, string> = {
  caries: "bg-danger-600", fracture: "bg-warning-700", restoration: "bg-brand-600", sound: "bg-success-600", other: "bg-accent-500", missing: "bg-border-strong",
};

const UPPER = [18, 17, 16, 15, 14, 13, 12, 11, 21, 22, 23, 24, 25, 26, 27, 28];
const LOWER = [48, 47, 46, 45, 44, 43, 42, 41, 31, 32, 33, 34, 35, 36, 37, 38];
const UPPER_PRIMARY = [55, 54, 53, 52, 51, 61, 62, 63, 64, 65];
const LOWER_PRIMARY = [85, 84, 83, 82, 81, 71, 72, 73, 74, 75];

/**
 * One tooth seen from above, with its five surfaces: buccal/labial (outer edge), lingual/palatal (inner edge), mesial (towards
 * the midline), distal and occlusal/incisal (centre). Upper teeth have the buccal surface on top, lower teeth at the bottom,
 * as on a paper chart; the side facing the midline is mesial.
 */
function ToothGlyph({ tooth, state }: { tooth: number; state: ToothState | undefined }) {
  const quadrant = Math.floor(tooth / 10);
  const upper = quadrant === 1 || quadrant === 2 || quadrant === 5 || quadrant === 6;
  const rightSide = quadrant === 1 || quadrant === 4 || quadrant === 5 || quadrant === 8; // patient's right = viewer's left
  const letters = state?.surfaces ?? "";
  const whole = state && !letters && state.condition !== "missing";
  const fill = (letter: string) => (state && (whole || letters.includes(letter)) ? conditionFill[state.condition] ?? "fill-brand-800" : "fill-surface-raised");
  const top = upper ? "B" : "L";
  const bottom = upper ? "L" : "B";
  const left = rightSide ? "D" : "M";
  const right = rightSide ? "M" : "D";
  const stroke = "stroke-border-strong";
  return (
    <svg viewBox="0 0 40 40" className="h-9 w-9" aria-hidden="true">
      <g strokeWidth="1.5" className={stroke} opacity={state?.condition === "missing" ? 0.35 : 1}>
        <polygon points="2,2 38,2 28,12 12,12" className={fill(top)} />
        <polygon points="2,38 38,38 28,28 12,28" className={fill(bottom)} />
        <polygon points="2,2 12,12 12,28 2,38" className={fill(left)} />
        <polygon points="38,2 28,12 28,28 38,38" className={fill(right)} />
        <rect x="12" y="12" width="16" height="16" className={fill("O")} />
      </g>
      {state?.condition === "missing" ? <path d="M6 6 L34 34 M34 6 L6 34" className="stroke-text" strokeWidth="2.5" strokeLinecap="round" /> : null}
    </svg>
  );
}

export function Odontogram({ teeth, selected, onSelect, primary, planned }: {
  teeth: ToothState[]; selected: number | null; onSelect: (t: number) => void; primary: boolean; planned?: Set<number>;
}) {
  const byTooth = new Map(teeth.map((t) => [t.tooth, t]));
  const row = (numbers: number[], label: string, upper: boolean) => (
    <div role="group" aria-label={label} className="flex justify-center gap-0.5 sm:gap-1">
      {numbers.map((n, i) => {
        const state = byTooth.get(n);
        const number = <span className={`text-[11px] font-semibold tabular-nums ${selected === n ? "text-link" : "text-text-muted"}`}>{n}</span>;
        return (
          <button key={n} type="button" onClick={() => onSelect(n)} aria-pressed={selected === n}
            aria-label={`Tooth ${n}${state ? `: ${state.condition}${state.surfaces ? ` (${state.surfaces})` : ""}` : ""}${planned?.has(n) ? ", treatment planned" : ""}`}
            title={state ? `${n}: ${state.condition}${state.surfaces ? ` (${state.surfaces})` : ""}` : String(n)}
            className={`relative flex flex-col items-center gap-0.5 rounded-lg px-0.5 py-1 transition hover:bg-surface-sunken focus-visible:outline-2 focus-visible:outline-brand-600
              ${i === numbers.length / 2 ? "ml-2 sm:ml-4" : ""} ${selected === n ? "bg-brand-50 ring-2 ring-brand-600" : ""}`}>
            {upper ? number : null}
            <ToothGlyph tooth={n} state={state} />
            {upper ? null : number}
            {planned?.has(n) ? <span className={`absolute ${upper ? "bottom-0" : "top-0"} h-1.5 w-1.5 rounded-full bg-accent-500`} aria-hidden="true" /> : null}
          </button>
        );
      })}
    </div>
  );
  return (
    <div className="overflow-x-auto py-2">
      <div className="mx-auto w-max space-y-2">
        <p className="flex justify-between px-1 text-[11px] font-medium uppercase tracking-wide text-text-muted"><span>Patient's right</span><span>Patient's left</span></p>
        {row(primary ? UPPER_PRIMARY : UPPER, "Upper jaw", true)}
        <div className="h-px bg-border-strong" />
        {row(primary ? LOWER_PRIMARY : LOWER, "Lower jaw", false)}
      </div>
    </div>
  );
}

export function DentalHomePage() {
  const due = useApi<RecallItem[]>(`${DENTAL}/recalls/due?days=30`);
  return (
    <div className="space-y-6">
      <BackLink to="/clinic" label="Clinic" />
      <PageHeader icon={<Toothbrush />} tone="teal" illustration="chair" tips={["Patients due for a check-up", "Lab work in progress", "Open a patient's dental chart"]} title="Dental recalls" description="Patients due for a recall in the next 30 days, and any overdue." />
      <Card title="Recalls due" icon={<Bell />} tone="amber">
        <QueryState error={due.error} isPending={due.isPending} label="recalls" />
        {due.data ? (
          <DataTable caption="Recalls due" rows={due.data} rowKey={(r) => r.id} empty={<EmptyState illustration="tooth" icon={<Bell />} title="No recalls due" />}
            columns={[
              { header: "Patient", cell: (r) => <Link className="font-medium text-link hover:underline" to={`/clinic/dental/patients/${r.patientId}`}>{r.patientName} ({r.mrn})</Link> },
              { header: "Due", cell: (r) => (r.overdue ? <Badge tone="danger">Overdue · {dateOnly(r.dueOn)}</Badge> : dateOnly(r.dueOn)) },
              { header: "Reason", cell: (r) => r.reason },
            ]} />
        ) : null}
      </Card>
      <OpenLabOrdersCard />
    </div>
  );
}

export function DentalChartPage() {
  const { patientId } = useParams();
  const path = `${DENTAL}/patients/${patientId}/chart`;
  const chart = useApi<DentalChart>(path);
  const [selected, setSelected] = useState<number | null>(null);
  const [primary, setPrimary] = useState(false);
  const c = chart.data;
  return (
    <div className="space-y-6">
      <BackLink to={`/clinic/patients/${patientId}`} label="Patient record" />
      <QueryState error={chart.error} isPending={chart.isPending} label="dental chart" />
      {c ? (
        <>
          <PageHeader icon={<Toothbrush />} tone="teal" title={`Dental chart · ${c.patientName}`} description={`${c.mrn} · FDI notation · finding form: ${c.form.source}${c.form.version ? ` v${c.form.version}` : ""}`} />
          <div className="grid gap-6 xl:grid-cols-[1fr_360px]">
            <div className="space-y-6">
              <Card title="Odontogram" icon={<Toothbrush />} tone="teal" actions={<Button variant="secondary" onClick={() => setPrimary(!primary)}>{primary ? "Permanent teeth" : "Primary teeth"}</Button>}>
                <Odontogram teeth={c.teeth} selected={selected} onSelect={setSelected} primary={primary}
                  planned={new Set(c.plan.filter((p) => !p.finished && p.tooth !== null).map((p) => p.tooth!))} />
                <ul className="mt-3 flex flex-wrap justify-center gap-x-4 gap-y-2 text-xs text-text-muted" aria-label="Legend">
                  {Object.keys(conditionSwatch).map((k) => <li key={k} className="flex items-center gap-1.5"><span className={`inline-block size-3 rounded-sm ${conditionSwatch[k]}`} aria-hidden="true" /> {k}</li>)}
                  <li className="flex items-center gap-1.5"><span className="inline-block size-2 rounded-full bg-accent-500" aria-hidden="true" /> treatment planned</li>
                </ul>
              </Card>
              <Card title="Findings" icon={<History />} tone="slate" description="Findings are permanent. A mistake is marked as entered in error, never deleted.">
                <DataTable caption="Findings" rows={c.findings} rowKey={(f) => f.id} empty="No findings recorded."
                  columns={[
                    { header: "Tooth", cell: (f) => <span className={f.enteredInError ? "line-through" : ""}>{f.tooth}{f.surfaces ? ` ${f.surfaces}` : ""}</span> },
                    { header: "Finding", cell: (f) => (f.enteredInError ? <span><Badge>entered in error</Badge> {f.condition}</span> : <span>{f.condition}{f.note ? ` — ${f.note}` : ""}</span>) },
                    { header: "Recorded", cell: (f) => `${formatDate(f.recordedAt)} · ${f.recordedByName ?? "—"}` },
                    { header: "Action", cell: (f) => (f.enteredInError ? f.errorReason : <MarkInError path={`${DENTAL}/patients/${c.patientId}/findings/${f.id}/entered-in-error`} invalidate={[path]} />) },
                  ]} />
              </Card>
              <Card title="Treatment plan" icon={<ListTodo />} tone="amber" actions={<PlanEstimate chart={c} />}>
                {c.plan.length === 0 ? <p className="text-sm text-text-muted">No planned treatment.</p> : null}
                <ul className="space-y-3">
                  {c.plan.map((i) => (
                    <li key={i.id} className="rounded-lg border border-border p-3 text-sm">
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <span className="font-medium">{i.procedure}{i.tooth ? ` · tooth ${i.tooth}${i.surfaces ? ` ${i.surfaces}` : ""}` : ""}</span>
                        <Badge tone={i.finished ? "success" : "info"}>{i.stageLabel}</Badge>
                      </div>
                      {i.note ? <p className="mt-1 text-text-muted">{i.note}</p> : null}
                      <StepButtons actions={i.available} path={`${DENTAL}/patients/${c.patientId}/plan/${i.id}/actions`} invalidate={[path]} />
                    </li>
                  ))}
                </ul>
                <PlanItemForm patientId={c.patientId} tooth={selected} invalidate={[path]} />
              </Card>
            </div>
            <div className="space-y-6">
              <FindingForm chart={c} tooth={selected} invalidate={[path]} />
              <DentalImages chart={c} tooth={selected} invalidate={[path]} />
              <RecallsCard chart={c} invalidate={[path]} />
            </div>
          </div>
          <PerioCard patientId={c.patientId} canWrite={c.canWrite !== false} />
          <LabOrdersCard patientId={c.patientId} canWrite={c.canWrite !== false} plan={c.plan} />
        </>
      ) : null}
    </div>
  );
}

/** Prices the open treatment plan: each item becomes an estimate line, matched to the price list by name. */
function PlanEstimate({ chart }: { chart: DentalChart }) {
  const prices = useApi<PriceItem[]>("/api/clinicos/price-list");
  const open = chart.plan.filter((i) => !i.finished);
  if (open.length === 0 || !prices.data) return null;
  const byName = new Map(prices.data.map((p) => [p.name.trim().toLowerCase(), p]));
  const lines = open.map((i) => {
    const p = byName.get(i.procedure.trim().toLowerCase());
    return { priceItemId: p?.id ?? null, description: i.procedure, tooth: i.tooth, quantity: 1, unitPriceMinor: p ? null : 0 };
  });
  return <NewEstimateButton patientId={chart.patientId} lines={lines} label="Estimate open treatment" />;
}

function MarkInError({ path, invalidate }: { path: string; invalidate: string[] }) {
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState("");
  const s = useSubmit(invalidate, "Marked as entered in error");
  if (!open) return <Button variant="ghost" onClick={() => setOpen(true)}>Entered in error…</Button>;
  return (
    <form className="flex items-end gap-2" onSubmit={(e) => void s.run(e, () => post(path, { reason }))}>
      <TextField label="Reason" value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={500} />
      <Button type="submit" variant="secondary" disabled={s.busy}>Confirm</Button>
      <SubmitError error={s.error} />
    </form>
  );
}

function FindingForm({ chart, tooth, invalidate }: { chart: DentalChart; tooth: number | null; invalidate: string[] }) {
  const [condition, setCondition] = useState(chart.form.conditions[0] ?? "");
  const [surfaces, setSurfaces] = useState<string[]>([]);
  const [note, setNote] = useState("");
  const [recall, setRecall] = useState("");
  const s = useSubmit(invalidate, "Finding recorded");
  return (
    <Card title={tooth ? `Record a finding · tooth ${tooth}` : "Record a finding"} icon={<ClipboardPlus />} tone="teal" description="Select a tooth on the chart first. Options come from your organization's dental-finding form.">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(`${DENTAL}/patients/${chart.patientId}/findings`, {
        values: {
          tooth, finding: condition, ...(surfaces.length ? { surface: surfaces } : {}), ...(note ? { findingNote: note } : {}), ...(recall ? { recallMonths: Number(recall) } : {}),
        },
      }))}>
        <SelectField label="Finding" value={condition} onChange={(e) => setCondition(e.target.value)}>
          {chart.form.conditions.map((o) => <option key={o} value={o}>{o}</option>)}
        </SelectField>
        {chart.form.surfaces.length ? (
          <fieldset>
            <legend className="text-sm font-medium">Surfaces</legend>
            <div className="mt-1 flex flex-wrap gap-3 text-sm">
              {chart.form.surfaces.map((o) => (
                <label key={o} className="flex items-center gap-1">
                  <input type="checkbox" checked={surfaces.includes(o)} onChange={(e) => setSurfaces(e.target.checked ? [...surfaces, o] : surfaces.filter((x) => x !== o))} /> {o}
                </label>
              ))}
            </div>
          </fieldset>
        ) : null}
        {condition === "other" ? <TextField label="Describe the finding" value={note} onChange={(e) => setNote(e.target.value)} required maxLength={300} /> : null}
        {chart.form.hasRecall ? <TextField label="Recall in (months, optional)" type="number" min={1} max={36} value={recall} onChange={(e) => setRecall(e.target.value)} /> : null}
        {s.error && Object.keys(s.error.fieldErrors).length ? (
          <Alert tone="danger" title={s.error.message}>{Object.entries(s.error.fieldErrors).map(([k, v]) => `${k}: ${v.join(", ")}`).join("; ")}</Alert>
        ) : <SubmitError error={s.error} />}
        <Button type="submit" disabled={s.busy || tooth === null}>Record</Button>
      </form>
    </Card>
  );
}

function PlanItemForm({ patientId, tooth, invalidate }: { patientId: string; tooth: number | null; invalidate: string[] }) {
  const [procedure, setProcedure] = useState("");
  const s = useSubmit(invalidate, "Added to the plan");
  return (
    <form className="mt-4 flex flex-wrap items-end gap-2 rounded-lg border border-dashed border-border p-3"
      onSubmit={(e) => void s.run(e, () => post(`${DENTAL}/patients/${patientId}/plan`, { tooth, procedure }))}>
      <div className="min-w-56 flex-1"><TextField label={`Plan a procedure${tooth ? ` for tooth ${tooth}` : ""}`} value={procedure} onChange={(e) => setProcedure(e.target.value)} required maxLength={100} /></div>
      <Button type="submit" variant="secondary" icon={<Plus />} disabled={s.busy}>Add</Button>
      <div className="w-full"><SubmitError error={s.error} /></div>
    </form>
  );
}

function RecallsCard({ chart, invalidate }: { chart: DentalChart; invalidate: string[] }) {
  const [reason, setReason] = useState("Routine check-up");
  const [months, setMonths] = useState("");
  const s = useSubmit(invalidate, "Recall scheduled");
  const close = useSubmit(invalidate, "Recall closed");
  return (
    <Card title="Recalls" icon={<Bell />} tone="amber">
      <ul className="space-y-2 text-sm">
        {chart.recalls.length === 0 ? <li className="text-text-muted">No recalls.</li> : null}
        {chart.recalls.map((r) => (
          <li key={r.id} className="flex items-center justify-between gap-2">
            <span>{dateOnly(r.dueOn)} · {r.reason} {r.status !== "open" ? <Badge>{r.status}</Badge> : r.overdue ? <Badge tone="danger">overdue</Badge> : null}</span>
            {r.status === "open" ? <Button variant="ghost" disabled={close.busy} onClick={() => void close.run(null, () => post(`${DENTAL}/patients/${chart.patientId}/recalls/${r.id}/close`, { cancelled: false }))}>Done</Button> : null}
          </li>
        ))}
      </ul>
      <SubmitError error={close.error} />
      <form className="mt-3 space-y-2" onSubmit={(e) => void s.run(e, () => post(`${DENTAL}/patients/${chart.patientId}/recalls`, { reason, months: months ? Number(months) : null }))}>
        <TextField label="Reason" value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={300} />
        <TextField label="In (months)" type="number" min={1} max={60} value={months} onChange={(e) => setMonths(e.target.value)} hint="Empty = clinic default" />
        <SubmitError error={s.error} />
        <Button type="submit" variant="secondary" disabled={s.busy}>Schedule recall</Button>
      </form>
    </Card>
  );
}

/** Links from the ClinicOS patient record to the specialty records the clinic has switched on. */
export function SpecialtyLinks({ patientId, dental, vision }: { patientId: string; dental: boolean; vision: boolean }): ReactNode {
  if (!dental && !vision) return null;
  return (
    <Card title="Specialty records" icon={<ClipboardPlus />} tone="teal">
      <div className="flex flex-wrap gap-3">
        {dental ? <Link className="inline-flex items-center gap-2 font-medium text-link hover:underline" to={`/clinic/dental/patients/${patientId}`}><Toothbrush className="size-4" /> Dental chart</Link> : null}
        {vision ? <Link className="inline-flex items-center gap-2 font-medium text-link hover:underline" to={`/clinic/vision/patients/${patientId}`}><Eye className="size-4" /> Eye record</Link> : null}
      </div>
    </Card>
  );
}

// ---------- dental images ----------

const IMAGE_KINDS: [string, string][] = [
  ["xray-iopa", "X-ray: IOPA"], ["xray-bitewing", "X-ray: bitewing"], ["xray-opg", "X-ray: OPG"], ["xray-cbct", "CBCT"],
  ["photo-intraoral", "Photo: intra-oral"], ["photo-extraoral", "Photo: extra-oral"], ["other", "Other"],
];
const kindName = (k: string) => IMAGE_KINDS.find(([v]) => v === k)?.[1] ?? k;

/** Fetches an image through the API (cookies + anti-forgery header) and shows it from a local object URL. */
function useImageUrl(url: string | null) {
  const [src, setSrc] = useState<string | null>(null);
  useEffect(() => {
    if (!url) return undefined;
    let made: string | null = null;
    void fetch(url, { headers: { "X-CSRF": "1" }, credentials: "same-origin" })
      .then(async (r) => { if (r.ok) { made = URL.createObjectURL(await r.blob()); setSrc(made); } })
      .catch(() => undefined);
    return () => { if (made) URL.revokeObjectURL(made); };
  }, [url]);
  return src;
}

function Thumb({ url, alt }: { url: string; alt: string }) {
  const src = useImageUrl(url);
  return src ? <img src={src} alt={alt} className="h-24 w-full rounded object-cover" /> : <div className="skeleton h-24 w-full rounded" aria-hidden="true" />;
}

function DentalImages({ chart, tooth, invalidate }: { chart: DentalChart; tooth: number | null; invalidate: string[] }) {
  const [onlyTooth, setOnlyTooth] = useState(false);
  const [kind, setKind] = useState("xray-iopa");
  const [takenOn, setTakenOn] = useState("");
  const [open, setOpen] = useState<DentalImage | null>(null);
  const s = useSubmit(invalidate, "Image added");
  const base = `${DENTAL}/patients/${chart.patientId}/images`;
  const images = (chart.images ?? []).filter((i) => !onlyTooth || tooth === null || i.tooth === tooth);
  return (
    <Card title="Images" icon={<FileImage />} tone="blue" description="X-rays and photos. JPEG and PNG are shown here; DICOM files are kept for your imaging software.">
      <form className="space-y-2" onSubmit={(e) => e.preventDefault()}>
        <div className="grid grid-cols-2 gap-2">
          <SelectField label="Kind" value={kind} onChange={(e) => setKind(e.target.value)}>{IMAGE_KINDS.map(([v, l]) => <option key={v} value={v}>{l}</option>)}</SelectField>
          <TextField label="Taken on" type="date" value={takenOn} onChange={(e) => setTakenOn(e.target.value)} hint="Empty = today" />
        </div>
        <label className="block text-sm font-medium">
          {tooth ? `Upload for tooth ${tooth}` : "Upload (select a tooth first to link it)"}
          <input type="file" accept=".jpg,.jpeg,.png,.dcm,image/png,image/jpeg,application/dicom" className="mt-1.5 block w-full text-sm" disabled={s.busy}
            onChange={(e) => {
              const file = e.target.files?.[0];
              if (!file) return;
              const form = new FormData();
              form.append("file", file);
              form.append("kind", kind);
              if (tooth) form.append("tooth", String(tooth));
              if (takenOn) form.append("takenOn", takenOn);
              e.target.value = "";
              void s.run(null, () => api(base, { method: "POST", body: form }));
            }} />
        </label>
        <SubmitError error={s.error} />
      </form>
      {tooth ? <label className="mt-3 flex items-center gap-2 text-sm"><input type="checkbox" checked={onlyTooth} onChange={(e) => setOnlyTooth(e.target.checked)} /> Only tooth {tooth}</label> : null}
      {images.length === 0 ? <p className="mt-3 text-sm text-text-muted">No images yet.</p> : (
        <ul className="mt-3 grid grid-cols-2 gap-2" aria-label="Images">
          {images.map((i) => (
            <li key={i.id}>
              <button type="button" onClick={() => setOpen(i)} className={`w-full rounded-lg border border-border p-1 text-left text-xs hover:border-brand-600 ${i.enteredInError ? "opacity-50" : ""}`}
                aria-label={`${kindName(i.kind)}${i.tooth ? `, tooth ${i.tooth}` : ""}, ${dateOnly(i.takenOn)}`}>
                {i.viewable ? <Thumb url={`${base}/${i.id}/content`} alt="" /> : <div className="flex h-24 items-center justify-center rounded bg-surface-sunken font-mono text-text-muted">DICOM</div>}
                <span className="mt-1 block font-medium">{kindName(i.kind)}{i.tooth ? ` · ${i.tooth}` : ""}</span>
                <span className="block text-text-muted">{dateOnly(i.takenOn)}{i.enteredInError ? " · entered in error" : ""}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
      {open ? <ImageViewer image={open} url={`${base}/${open.id}/content`} errorPath={`${base}/${open.id}/entered-in-error`} invalidate={invalidate} onClose={() => setOpen(null)} /> : null}
    </Card>
  );
}

/** Viewer with zoom, brightness, contrast and invert (useful for reading radiographs). Adjustments never change the stored file. */
function ImageViewer({ image, url, errorPath, invalidate, onClose }: { image: DentalImage; url: string; errorPath: string; invalidate: string[]; onClose: () => void }) {
  const src = useImageUrl(image.viewable ? url : null);
  const [zoom, setZoom] = useState(1);
  const [brightness, setBrightness] = useState(100);
  const [contrast, setContrast] = useState(100);
  const [invert, setInvert] = useState(false);
  const err = useSubmit(invalidate, "Marked as entered in error");
  const [reason, setReason] = useState("");
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape") onClose(); };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  return (
    <div role="dialog" aria-modal="true" aria-label={`${kindName(image.kind)} viewer`} className="fixed inset-0 z-50 flex flex-col bg-black/90 p-4 text-white">
      <div className="flex flex-wrap items-center gap-3">
        <p className="mr-auto font-medium">{kindName(image.kind)}{image.tooth ? ` · tooth ${image.tooth}` : ""} · {dateOnly(image.takenOn)}{image.note ? ` · ${image.note}` : ""}</p>
        {image.viewable ? (
          <>
            <button type="button" className="rounded p-1 hover:bg-white/10" aria-label="Zoom out" onClick={() => setZoom(Math.max(0.5, zoom - 0.25))}><ZoomOut className="size-5" /></button>
            <span className="w-12 text-center text-sm tabular-nums">{Math.round(zoom * 100)}%</span>
            <button type="button" className="rounded p-1 hover:bg-white/10" aria-label="Zoom in" onClick={() => setZoom(Math.min(4, zoom + 0.25))}><ZoomIn className="size-5" /></button>
            <label className="flex items-center gap-1 text-sm"><Sun className="size-4" aria-hidden="true" /><span className="sr-only">Brightness</span>
              <input type="range" min={40} max={200} value={brightness} onChange={(e) => setBrightness(Number(e.target.value))} /></label>
            <label className="flex items-center gap-1 text-sm"><Contrast className="size-4" aria-hidden="true" /><span className="sr-only">Contrast</span>
              <input type="range" min={40} max={250} value={contrast} onChange={(e) => setContrast(Number(e.target.value))} /></label>
            <label className="flex items-center gap-1 text-sm"><input type="checkbox" checked={invert} onChange={(e) => setInvert(e.target.checked)} /> Invert</label>
          </>
        ) : null}
        <button type="button" className="inline-flex items-center gap-1 rounded px-2 py-1 text-sm hover:bg-white/10" onClick={() => void download(url, image.fileName)}><Download className="size-4" /> Download</button>
        <button type="button" className="rounded px-2 py-1 text-sm hover:bg-white/10" onClick={onClose}>Close</button>
      </div>
      <div className="mt-3 flex-1 overflow-auto">
        {image.viewable ? (
          src ? <img src={src} alt={`${kindName(image.kind)}${image.tooth ? ` of tooth ${image.tooth}` : ""}`} className="mx-auto origin-top"
            style={{ transform: `scale(${zoom})`, filter: `brightness(${brightness}%) contrast(${contrast}%)${invert ? " invert(1)" : ""}` }} />
            : <p className="text-center">Loading…</p>
        ) : <p className="mx-auto max-w-md text-center">This is a DICOM file. Download it and open it in your imaging software.</p>}
      </div>
      {!image.enteredInError ? (
        <form className="mt-3 flex flex-wrap items-end gap-2 text-sm" onSubmit={(e) => void err.run(e, () => post(errorPath, { reason })).then((ok) => ok && onClose())}>
          <label className="flex flex-col">Mark as entered in error — reason
            <input className="mt-1 rounded bg-white/10 px-2 py-1 text-white" value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={300} />
          </label>
          <button type="submit" className="rounded bg-white/15 px-3 py-1 hover:bg-white/25" disabled={err.busy || !reason.trim()}>Confirm</button>
          {err.error ? <span className="text-red-300">{err.error.message}</span> : null}
        </form>
      ) : <p className="mt-3 text-sm text-white/70">Entered in error: {image.errorReason}</p>}
    </div>
  );
}

