import { Alert, Badge, Button, Card, DataTable, EmptyState, SelectField, TextField } from "@healthos/ui-kit";
import { Activity, Download, FlaskConical, Plus } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { Link } from "react-router";
import { download, post } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { InlineAsk } from "./Prescriptions";
import { dateOnly } from "./Specialty";

const DENTAL = "/api/specialty/dental";

// ---------- periodontal chart ----------

interface PerioSite { depth: number | null; recession: number | null; bleeding: boolean }
interface PerioTooth { tooth: number; missing: boolean; sites: PerioSite[]; mobility: number | null; furcation: number | null }
interface PerioSummary { teethPresent: number; sitesMeasured: number; bleedingSites: number; bleedingPercent: number; sitesDepth4To5: number; sitesDepth6Plus: number; meanDepth: number | null }
interface PerioExam {
  id: string; recordedAt: string; recordedByName: string | null; note: string | null; correctsExamId: string | null; correctionReason: string | null; superseded: boolean;
  teeth: PerioTooth[]; summary: PerioSummary;
}

const UPPER = [18, 17, 16, 15, 14, 13, 12, 11, 21, 22, 23, 24, 25, 26, 27, 28];
const LOWER = [48, 47, 46, 45, 44, 43, 42, 41, 31, 32, 33, 34, 35, 36, 37, 38];
/** Site order sent to the server: DB, B, MB (buccal) then DL, L, ML (lingual/palatal). */
const BUCCAL = [0, 1, 2];
const LINGUAL = [3, 4, 5];
const SITE_NAMES = ["DB", "B", "MB", "DL", "L", "ML"];
const furcationPossible = (t: number) => (t % 10 >= 6 && t % 10 <= 8) || t === 14 || t === 24;
/** On screen each tooth is drawn as seen from the front: for teeth left of the midline the distal site is on the left. */
const ordered = (tooth: number, sites: number[]) => ((Math.floor(tooth / 10) === 1 || Math.floor(tooth / 10) === 4) ? sites : [...sites].reverse());

interface Draft { missing: boolean; depth: string[]; recession: string[]; bleeding: boolean[]; mobility: string; furcation: string }
const emptyDraft = (): Draft => ({ missing: false, depth: Array(6).fill(""), recession: Array(6).fill(""), bleeding: Array(6).fill(false), mobility: "", furcation: "" });
const touched = (d: Draft) => d.missing || d.depth.some(Boolean) || d.recession.some(Boolean) || d.bleeding.some(Boolean) || d.mobility !== "" || d.furcation !== "";

function depthTone(d: number | null) {
  return d === null ? "" : d >= 6 ? "bg-danger-600 text-white" : d >= 4 ? "bg-warning-50 text-warning-text" : "";
}

export function PerioCard({ patientId, canWrite }: { patientId: string; canWrite: boolean }) {
  const t = useT();
  const path = `${DENTAL}/patients/${patientId}/perio`;
  const exams = useApi<PerioExam[]>(path);
  const [entering, setEntering] = useState(false);
  const latest = exams.data?.find((e) => !e.superseded) ?? null;
  return (
    <Card title={t("Periodontal chart")} icon={<Activity />} tone="rose"
      description={t("Probing depth, recession and bleeding at six sites per tooth. Counts help compare visits; they are not a diagnosis.")}
      actions={canWrite && !entering ? <Button variant="secondary" icon={<Plus />} onClick={() => setEntering(true)}>{t("New periodontal chart")}</Button> : null}>
      <QueryState error={exams.error} isPending={exams.isPending} label={t("periodontal charts")} />
      {entering ? <PerioEntry patientId={patientId} invalidate={[path]} onDone={() => setEntering(false)} corrects={null} /> : null}
      {exams.data && exams.data.length === 0 && !entering ? <p className="text-sm text-text-muted">{t("No periodontal chart yet.")}</p> : null}
      {latest ? <PerioView exam={latest} /> : null}
      {exams.data && exams.data.length > 0 ? (
        <div className="mt-4">
          <DataTable caption={t("Periodontal charts over time")} rows={exams.data} rowKey={(e) => e.id} empty={t("No periodontal chart yet.")}
            columns={[
              { header: t("Date"), cell: (e) => <span>{formatDate(e.recordedAt)}{e.superseded ? <> <Badge>{t("corrected")}</Badge></> : null}</span> },
              { header: t("Teeth"), cell: (e) => e.summary.teethPresent },
              { header: t("Bleeding on probing"), cell: (e) => `${e.summary.bleedingPercent}% (${e.summary.bleedingSites}/${e.summary.sitesMeasured})` },
              { header: t("Sites 4–5 mm"), cell: (e) => e.summary.sitesDepth4To5 },
              { header: t("Sites ≥ 6 mm"), cell: (e) => e.summary.sitesDepth6Plus },
              { header: t("Mean depth"), cell: (e) => (e.summary.meanDepth === null ? "—" : `${e.summary.meanDepth} mm`) },
              { header: t("By"), cell: (e) => e.recordedByName ?? "—" },
            ]} />
        </div>
      ) : null}
    </Card>
  );
}

function PerioView({ exam }: { exam: PerioExam }) {
  const t = useT();
  const byTooth = new Map(exam.teeth.map((x) => [x.tooth, x]));
  const arch = (teeth: number[], label: string) => (
    <table className="w-full min-w-[720px] border-collapse text-center text-xs">
      <caption className="sr-only">{label}</caption>
      <thead><tr><th scope="col" className="w-20 text-left">{t("Tooth")}</th>{teeth.map((n) => <th key={n} scope="col" className="px-0.5">{n}</th>)}</tr></thead>
      <tbody>
        {[{ name: t("Buccal"), sites: BUCCAL }, { name: t("Lingual"), sites: LINGUAL }].map((side) => (
          <tr key={side.name}>
            <th scope="row" className="text-left font-medium">{side.name}</th>
            {teeth.map((n) => {
              const x = byTooth.get(n);
              if (!x) return <td key={n} className="text-text-muted">·</td>;
              if (x.missing) return <td key={n} className="text-text-muted">{t("missing")}</td>;
              return (
                <td key={n} className="px-0.5">
                  <span className="inline-flex gap-px">
                    {ordered(n, side.sites).map((i) => {
                      const s = x.sites[i]!;
                      return (
                        <span key={i} className={`w-4 rounded-sm ${depthTone(s.depth)}`} title={`${SITE_NAMES[i]}: ${s.depth ?? "—"} mm${s.bleeding ? `, ${t("bleeding")}` : ""}`}>
                          {s.depth ?? "–"}{s.bleeding ? <span className="text-danger-text" aria-label={t("bleeding")}>•</span> : null}
                        </span>
                      );
                    })}
                  </span>
                </td>
              );
            })}
          </tr>
        ))}
      </tbody>
    </table>
  );
  return (
    <div className="space-y-2">
      <p className="text-sm">
        {t("Latest chart {date} by {name}.", { date: formatDate(exam.recordedAt), name: exam.recordedByName ?? "—" })}{" "}
        <Badge tone="info">{t("Bleeding {pct}%", { pct: exam.summary.bleedingPercent })}</Badge>{" "}
        {exam.summary.sitesDepth6Plus ? <Badge tone="danger">{t("{n} sites ≥ 6 mm", { n: exam.summary.sitesDepth6Plus })}</Badge> : null}
      </p>
      {exam.note ? <p className="text-sm text-text-muted">{exam.note}</p> : null}
      <div className="overflow-x-auto">{arch(UPPER, t("Upper teeth"))}{arch(LOWER, t("Lower teeth"))}</div>
      <p className="text-xs text-text-muted">{t("Depth in mm; • bleeding on probing; amber 4–5 mm, red 6 mm or more.")}</p>
    </div>
  );
}

function PerioEntry({ patientId, invalidate, onDone, corrects }: { patientId: string; invalidate: string[]; onDone: () => void; corrects: string | null }) {
  const t = useT();
  const [arch, setArch] = useState<"upper" | "lower">("upper");
  const [drafts, setDrafts] = useState<Record<number, Draft>>({});
  const [note, setNote] = useState("");
  const s = useSubmit(invalidate, t("Periodontal chart recorded"));
  const teeth = arch === "upper" ? UPPER : LOWER;
  const get = (n: number) => drafts[n] ?? emptyDraft();
  const set = (n: number, d: Draft) => setDrafts((all) => ({ ...all, [n]: d }));
  const charted = useMemo(() => Object.entries(drafts).filter(([, d]) => touched(d)).map(([n]) => Number(n)), [drafts]);
  const num = (v: string) => (v.trim() === "" ? null : Number(v));
  const body = () => ({
    note: note.trim() || null, correctsExamId: corrects,
    teeth: charted.map((n) => {
      const d = get(n);
      return d.missing ? { tooth: n, missing: true, sites: [], mobility: null, furcation: null } : {
        tooth: n, missing: false, mobility: num(d.mobility), furcation: num(d.furcation),
        sites: d.depth.map((_, i) => ({ depth: num(d.depth[i]!), recession: num(d.recession[i]!), bleeding: d.bleeding[i]! })),
      };
    }),
  });
  const cell = (n: number, i: number, kind: "depth" | "recession") => (
    <input key={`${kind}${i}`} inputMode="numeric" className="w-6 rounded border border-border bg-surface-raised px-0.5 text-center text-xs"
      aria-label={t("Tooth {tooth} {site} {kind}", { tooth: n, site: SITE_NAMES[i]!, kind: kind === "depth" ? t("depth") : t("recession") })}
      value={get(n)[kind][i]} onChange={(e) => { const d = get(n); const v = [...d[kind]]; v[i] = e.target.value.replace(/[^0-9-]/g, "").slice(0, 3); set(n, { ...d, [kind]: v }); }} />
  );
  const bop = (n: number, i: number) => (
    <input key={`b${i}`} type="checkbox" className="size-3" aria-label={t("Tooth {tooth} {site} bleeding", { tooth: n, site: SITE_NAMES[i]! })}
      checked={get(n).bleeding[i]} onChange={(e) => { const d = get(n); const v = [...d.bleeding]; v[i] = e.target.checked; set(n, { ...d, bleeding: v }); }} />
  );
  const rows: { label: string; render: (n: number) => ReactNode }[] = [
    { label: t("Missing"), render: (n) => <input type="checkbox" aria-label={t("Tooth {tooth} missing", { tooth: n })} checked={get(n).missing} onChange={(e) => set(n, { ...emptyDraft(), missing: e.target.checked })} /> },
    { label: t("Buccal depth"), render: (n) => ordered(n, BUCCAL).map((i) => cell(n, i, "depth")) },
    { label: t("Buccal bleeding"), render: (n) => ordered(n, BUCCAL).map((i) => bop(n, i)) },
    { label: t("Buccal recession"), render: (n) => ordered(n, BUCCAL).map((i) => cell(n, i, "recession")) },
    { label: t("Lingual depth"), render: (n) => ordered(n, LINGUAL).map((i) => cell(n, i, "depth")) },
    { label: t("Lingual bleeding"), render: (n) => ordered(n, LINGUAL).map((i) => bop(n, i)) },
    { label: t("Lingual recession"), render: (n) => ordered(n, LINGUAL).map((i) => cell(n, i, "recession")) },
    { label: t("Mobility"), render: (n) => (
      <select aria-label={t("Tooth {tooth} mobility", { tooth: n })} className="rounded border border-border bg-surface-raised text-xs" value={get(n).mobility}
        onChange={(e) => set(n, { ...get(n), mobility: e.target.value })}><option value="">–</option>{[0, 1, 2, 3].map((v) => <option key={v}>{v}</option>)}</select>) },
    { label: t("Furcation"), render: (n) => (furcationPossible(n) ? (
      <select aria-label={t("Tooth {tooth} furcation", { tooth: n })} className="rounded border border-border bg-surface-raised text-xs" value={get(n).furcation}
        onChange={(e) => set(n, { ...get(n), furcation: e.target.value })}><option value="">–</option>{[0, 1, 2, 3].map((v) => <option key={v}>{v}</option>)}</select>) : null) },
  ];
  return (
    <form className="mb-4 space-y-3 rounded-lg border border-border bg-surface-sunken p-3" aria-label={t("New periodontal chart")}
      onSubmit={(e) => void s.run(e, () => post(`${DENTAL}/patients/${patientId}/perio`, body()).then((r) => { onDone(); return r; }))}>
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label={t("Arch")}>
        <Button type="button" variant={arch === "upper" ? "primary" : "secondary"} aria-pressed={arch === "upper"} onClick={() => setArch("upper")}>{t("Upper teeth")}</Button>
        <Button type="button" variant={arch === "lower" ? "primary" : "secondary"} aria-pressed={arch === "lower"} onClick={() => setArch("lower")}>{t("Lower teeth")}</Button>
        <span className="text-sm text-text-muted">{t("{n} teeth charted. Only teeth you fill in are saved.", { n: charted.length })}</span>
      </div>
      <div className="overflow-x-auto">
        <table className="min-w-[900px] border-collapse text-center text-xs">
          <thead><tr><th scope="col" className="w-28 text-left">{t("Tooth")}</th>{teeth.map((n) => <th key={n} scope="col" className="px-1">{n}</th>)}</tr></thead>
          <tbody>
            {rows.map((r) => (
              <tr key={r.label} className="border-t border-border">
                <th scope="row" className="py-1 text-left font-medium">{r.label}</th>
                {teeth.map((n) => <td key={n} className="px-1 py-1"><span className="inline-flex gap-px">{get(n).missing && r.label !== t("Missing") ? null : r.render(n)}</span></td>)}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <TextField label={t("Note (optional)")} value={note} onChange={(e) => setNote(e.target.value)} maxLength={1000} />
      {s.error && Object.keys(s.error.fieldErrors).length ? (
        <Alert tone="danger" title={s.error.message}>{Object.entries(s.error.fieldErrors).map(([k, v]) => `${k.replace("tooth", t("Tooth") + " ")}: ${v.join(" ")}`).join("; ")}</Alert>
      ) : <SubmitError error={s.error} />}
      <div className="flex gap-2">
        <Button type="submit" disabled={s.busy || charted.length === 0}>{t("Save periodontal chart")}</Button>
        <Button type="button" variant="ghost" onClick={onDone}>{t("Cancel")}</Button>
      </div>
    </form>
  );
}

// ---------- lab orders ----------

interface LabOrder {
  id: string; number: string; patientId: string; patientName: string | null; mrn: string | null; treatmentItemId: string | null; labName: string; workType: string; teeth: number[];
  shade: string | null; material: string | null; instructions: string | null; dueOn: string | null; overdue: boolean; status: string; createdAt: string; createdByName: string | null;
  sentAt: string | null; receivedAt: string | null; fittedAt: string | null; cancelledAt: string | null; cancelReason: string | null; actions: string[];
}
interface LabOptions { labs: string[]; workTypes: string[] }

const statusTone = (s: string) => (s === "fitted" ? "success" : s === "cancelled" ? "danger" : s === "received" ? "info" : "neutral") as "success" | "danger" | "info" | "neutral";
const actionLabel: Record<string, string> = { send: "Mark sent to lab", receive: "Mark received", fit: "Mark fitted" };
const statusLabel: Record<string, string> = { ordered: "Ordered", sent: "With the lab", received: "Received", fitted: "Fitted", cancelled: "Cancelled" };

export function LabOrdersCard({ patientId, canWrite, plan }: { patientId: string; canWrite: boolean; plan: { id: string; procedure: string; tooth: number | null; finished: boolean }[] }) {
  const t = useT();
  const path = `${DENTAL}/patients/${patientId}/lab-orders`;
  const orders = useApi<LabOrder[]>(path);
  const [adding, setAdding] = useState(false);
  return (
    <Card title={t("Lab work")} icon={<FlaskConical />} tone="violet" description={t("Crowns, bridges, dentures and appliances made by a dental laboratory, from order to fitting.")}
      actions={canWrite && !adding ? <Button variant="secondary" icon={<Plus />} onClick={() => setAdding(true)}>{t("Order lab work")}</Button> : null}>
      <QueryState error={orders.error} isPending={orders.isPending} label={t("lab orders")} />
      {adding ? <LabOrderForm patientId={patientId} plan={plan.filter((p) => !p.finished)} invalidate={[path, `${DENTAL}/lab-orders/open`]} onDone={() => setAdding(false)} /> : null}
      {orders.data && orders.data.length === 0 && !adding ? <p className="text-sm text-text-muted">{t("No lab work ordered.")}</p> : null}
      <ul className="space-y-3">
        {(orders.data ?? []).map((o) => <LabOrderItem key={o.id} order={o} canWrite={canWrite} invalidate={[path, `${DENTAL}/lab-orders/open`]} />)}
      </ul>
    </Card>
  );
}

function LabOrderItem({ order: o, canWrite, invalidate }: { order: LabOrder; canWrite: boolean; invalidate: string[] }) {
  const t = useT();
  const s = useSubmit(invalidate, t("Lab order updated"));
  const base = `${DENTAL}/patients/${o.patientId}/lab-orders/${o.id}`;
  return (
    <li className="rounded-lg border border-border p-3 text-sm">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <p className="font-medium">{o.number} · {o.workType}{o.teeth.length ? ` · ${t("teeth")} ${o.teeth.join(", ")}` : ""} <Badge tone={statusTone(o.status)}>{t(statusLabel[o.status] ?? o.status)}</Badge>
          {o.overdue ? <> <Badge tone="danger">{t("Overdue")}</Badge></> : null}</p>
        <Button variant="ghost" icon={<Download />} onClick={() => void download(`${base}/slip.pdf`, `${o.number}.pdf`)}>{t("Lab slip")}</Button>
      </div>
      <p className="mt-1 text-text-muted">
        {o.labName}{o.shade ? ` · ${t("shade")} ${o.shade}` : ""}{o.material ? ` · ${o.material}` : ""}{o.dueOn ? ` · ${t("needed by {date}", { date: dateOnly(o.dueOn) })}` : ""}
      </p>
      {o.instructions ? <p className="mt-1">{o.instructions}</p> : null}
      {o.cancelReason ? <p className="mt-1 text-danger-text">{t("Cancelled:")} {o.cancelReason}</p> : null}
      {canWrite && o.actions.length ? (
        <div className="mt-2 flex flex-wrap items-center gap-2">
          {o.actions.filter((a) => a !== "cancel").map((a) => (
            <Button key={a} variant="secondary" disabled={s.busy} onClick={() => void s.run(null, () => post(`${base}/${a}`, {}))}>{t(actionLabel[a] ?? a)}</Button>
          ))}
          {o.actions.includes("cancel") ? (
            <InlineAsk label={t("Cancel order…")} field={t("Reason for cancelling")} confirm={t("Cancel order")} busy={s.busy}
              onSubmit={(reason) => void s.run(null, () => post(`${base}/cancel`, { reason }))} />
          ) : null}
        </div>
      ) : null}
      <SubmitError error={s.error} />
    </li>
  );
}

function LabOrderForm({ patientId, plan, invalidate, onDone }: { patientId: string; plan: { id: string; procedure: string; tooth: number | null }[]; invalidate: string[]; onDone: () => void }) {
  const t = useT();
  const options = useApi<LabOptions>(`${DENTAL}/lab-orders/options`);
  const [lab, setLab] = useState("");
  const [work, setWork] = useState("Crown");
  const [teeth, setTeeth] = useState("");
  const [shade, setShade] = useState("");
  const [material, setMaterial] = useState("");
  const [due, setDue] = useState("");
  const [instructions, setInstructions] = useState("");
  const [item, setItem] = useState("");
  const s = useSubmit(invalidate, t("Lab work ordered"));
  const fe = s.error?.fieldErrors ?? {};
  return (
    <form className="mb-4 grid gap-3 rounded-lg border border-border bg-surface-sunken p-3 sm:grid-cols-2" aria-label={t("Order lab work")}
      onSubmit={(e) => void s.run(e, () => post(`${DENTAL}/patients/${patientId}/lab-orders`, {
        labName: lab, workType: work, teeth: teeth.split(/[\s,]+/).filter(Boolean).map(Number), shade: shade || null, material: material || null,
        instructions: instructions || null, dueOn: due || null, treatmentItemId: item || null,
      }).then((r) => { onDone(); return r; }))}>
      <div>
        <TextField label={t("Laboratory")} value={lab} onChange={(e) => setLab(e.target.value)} required maxLength={200} list="dental-labs" error={fe.labName?.[0]} />
        <datalist id="dental-labs">{(options.data?.labs ?? []).map((l) => <option key={l} value={l} />)}</datalist>
        {options.data && options.data.labs.length === 0 ? <p className="mt-1 text-xs text-text-muted">{t("Tip: list your labs in Configuration (specialty.dental.labs) to pick them here.")}</p> : null}
      </div>
      <div>
        <TextField label={t("Work")} value={work} onChange={(e) => setWork(e.target.value)} required maxLength={100} list="dental-work-types" error={fe.workType?.[0]} />
        <datalist id="dental-work-types">{(options.data?.workTypes ?? []).map((w) => <option key={w} value={w} />)}</datalist>
      </div>
      <TextField label={t("Teeth (FDI, e.g. 36, 37)")} value={teeth} onChange={(e) => setTeeth(e.target.value)} error={fe.teeth?.[0]} />
      <TextField label={t("Shade (optional)")} value={shade} onChange={(e) => setShade(e.target.value)} maxLength={30} error={fe.shade?.[0]} />
      <TextField label={t("Material (optional)")} value={material} onChange={(e) => setMaterial(e.target.value)} maxLength={100} />
      <TextField label={t("Needed by (optional)")} type="date" value={due} onChange={(e) => setDue(e.target.value)} error={fe.dueOn?.[0]} />
      {plan.length ? (
        <SelectField label={t("For planned treatment (optional)")} value={item} onChange={(e) => setItem(e.target.value)}>
          <option value="">—</option>
          {plan.map((p) => <option key={p.id} value={p.id}>{p.procedure}{p.tooth ? ` · ${p.tooth}` : ""}</option>)}
        </SelectField>
      ) : null}
      <div className="sm:col-span-2">
        <TextField label={t("Instructions (optional)")} value={instructions} onChange={(e) => setInstructions(e.target.value)} maxLength={1000} />
      </div>
      <div className="sm:col-span-2"><SubmitError error={s.error} /></div>
      <div className="flex gap-2 sm:col-span-2">
        <Button type="submit" icon={<FlaskConical />} disabled={s.busy}>{t("Order lab work")}</Button>
        <Button type="button" variant="ghost" onClick={onDone}>{t("Cancel")}</Button>
      </div>
    </form>
  );
}

/** All lab work still open in the clinic, soonest due first (for the dental overview page). */
export function OpenLabOrdersCard() {
  const t = useT();
  const open = useApi<LabOrder[]>(`${DENTAL}/lab-orders/open`);
  return (
    <Card title={t("Lab work in progress")} icon={<FlaskConical />} tone="violet">
      <QueryState error={open.error} isPending={open.isPending} label={t("lab orders")} />
      {open.data ? (
        <DataTable caption={t("Lab work in progress")} rows={open.data} rowKey={(o) => o.id} empty={<EmptyState illustration="tooth" icon={<FlaskConical />} title={t("No lab work in progress")} />}
          columns={[
            { header: t("Patient"), cell: (o) => <Link className="font-medium text-link hover:underline" to={`/clinic/dental/patients/${o.patientId}`}>{o.patientName} ({o.mrn})</Link> },
            { header: t("Work"), cell: (o) => `${o.number} · ${o.workType}` },
            { header: t("Laboratory"), cell: (o) => o.labName },
            { header: t("Status"), cell: (o) => <Badge tone={statusTone(o.status)}>{t(statusLabel[o.status] ?? o.status)}</Badge> },
            { header: t("Needed by"), cell: (o) => (o.dueOn ? (o.overdue ? <Badge tone="danger">{t("Overdue")} · {dateOnly(o.dueOn)}</Badge> : dateOnly(o.dueOn)) : "—") },
          ]} />
      ) : null}
    </Card>
  );
}
