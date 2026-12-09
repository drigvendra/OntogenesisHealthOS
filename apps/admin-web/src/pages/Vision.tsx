import { Alert, Badge, Button, Card, DataTable, EmptyState, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { Bell, Download, Eye, FileSignature, Glasses, Plus, ScanEye } from "lucide-react";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { download, loginUrl, post } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { InlineAsk } from "./Prescriptions";
import { BackLink, dateOnly, StepButtons, type StageAction } from "./Specialty";

// ---------- types (vision pack API) ----------

interface EyeMeasurement { eye: string; visualAcuity: string | null; iopMmHg: number | null; iopAboveReference: boolean; sphere: number | null; cylinder: number | null; axis: number | null; add: number | null; details: Record<string, unknown> }
interface EyeExam { id: string; examinedAt: string; examinedByName: string | null; correctsExamId: string | null; correctionReason: string | null; superseded: boolean; right: EyeMeasurement | null; left: EyeMeasurement | null }
interface FollowUpItem { id: string; procedureId: string; patientId: string; patientName: string | null; mrn: string | null; procedureName: string | null; eye: string | null; dueOn: string; state: string; stateLabel: string; closed: boolean; overdue: boolean; reviewNote: string | null; available: StageAction[] }
interface EyeProcedure { id: string; eye: string; name: string; note: string | null; performedAt: string; performedByName: string | null; followUps: FollowUpItem[] }
interface Lens { sphere: number | null; cylinder: number | null; axis: number | null; add: number | null; visualAcuity: string | null; baseCurve?: number | null; diameter?: number | null }
interface SpectaclePrescription {
  id: string; number: string; examId: string; lensType: string; usage: string; pupillaryDistanceMm: number | null; notes: string | null; right: Lens | null; left: Lens | null;
  validUntil: string; signedAt: string; signedByName: string | null; signatureMeaning: string; status: "signed" | "voided"; voidReason: string | null; voidedAt: string | null;
  kind?: "spectacles" | "contact-lenses"; lensBrand?: string | null; replacement?: string | null;
}
interface VisionRecord {
  patientId: string; patientName: string; mrn: string; iopUpperReference: number; formSource: string; exams: EyeExam[]; procedures: EyeProcedure[];
  spectacles: SpectaclePrescription[] | null; canPrescribeSpectacles: boolean;
}

const VISION = "/api/specialty/vision";
const fmt = (n: number | null | undefined, signed = false) => (n === null || n === undefined ? "—" : `${signed && n > 0 ? "+" : ""}${n.toFixed(2)}`);
const eyeName = (eye: string | null, t: (s: string) => string) => (eye === "right" ? t("Right eye (OD)") : eye === "left" ? t("Left eye (OS)") : eye === "both" ? t("Both eyes (OU)") : "—");

// ---------- follow-ups due ----------

export function VisionHomePage() {
  const t = useT();
  const due = useApi<FollowUpItem[]>(`${VISION}/follow-ups/due?days=14`);
  return (
    <div className="space-y-6">
      <BackLink to="/clinic" label={t("Clinic")} />
      <PageHeader icon={<Eye />} tone="blue" illustration="eye" tips={[t("Follow-up visits due"), t("Overdue reviews highlighted")]} title={t("Eye procedure follow-ups")} description={t("Follow-up visits due in the next 14 days, and any overdue.")} />
      <Card title={t("Follow-ups due")} icon={<Bell />} tone="amber">
        <QueryState error={due.error} isPending={due.isPending} label={t("follow-ups")} />
        {due.data ? (
          <DataTable caption={t("Follow-ups due")} rows={due.data} rowKey={(f) => f.id} empty={<EmptyState illustration="eye" icon={<Bell />} title={t("No follow-ups due")} />}
            columns={[
              { header: t("Patient"), cell: (f) => <Link className="font-medium text-link hover:underline" to={`/clinic/vision/patients/${f.patientId}`}>{f.patientName} ({f.mrn})</Link> },
              { header: t("Procedure"), cell: (f) => `${f.procedureName} · ${eyeName(f.eye, t)}` },
              { header: t("Due"), cell: (f) => (f.overdue ? <Badge tone="danger">{t("Overdue")} · {dateOnly(f.dueOn)}</Badge> : dateOnly(f.dueOn)) },
              { header: t("Stage"), cell: (f) => f.stateLabel },
            ]} />
        ) : null}
      </Card>
    </div>
  );
}

// ---------- eye record ----------

function EyeCell({ m, reference }: { m: EyeMeasurement | null; reference: number }) {
  const t = useT();
  if (!m) return <span className="text-text-muted">{t("not examined")}</span>;
  return (
    <div className="space-y-0.5 text-xs">
      <div>{t("VA")} <strong>{m.visualAcuity ?? "—"}</strong></div>
      <div>{t("IOP")} <strong>{m.iopMmHg ?? "—"}</strong>{m.iopMmHg !== null ? " mmHg" : ""} {m.iopAboveReference ? <Badge tone="warning">{t("above {n}", { n: reference })}</Badge> : null}</div>
      <div>Rx {fmt(m.sphere, true)} / {fmt(m.cylinder, true)}{m.axis ? ` × ${m.axis}°` : ""}{m.add !== null ? ` add ${fmt(m.add, true)}` : ""}</div>
    </div>
  );
}

export function VisionRecordPage() {
  const t = useT();
  const { patientId } = useParams();
  const path = `${VISION}/patients/${patientId}/record`;
  const rec = useApi<VisionRecord>(path);
  const r = rec.data;
  return (
    <div className="space-y-6">
      <BackLink to={`/clinic/patients/${patientId}`} label={t("Patient record")} />
      <QueryState error={rec.error} isPending={rec.isPending} label={t("eye record")} />
      {r ? (
        <>
          <PageHeader icon={<Eye />} tone="blue" title={`${t("Eye record")} · ${r.patientName}`}
            description={t("{mrn} · exam form: {source}. Right eye (OD) is always shown first.", { mrn: r.mrn, source: r.formSource })} />
          <ExamForm patientId={r.patientId} invalidate={[path]} />
          <Card title={t("Examinations")} icon={<Glasses />} tone="blue"
            description={t("IOP above {n} mmHg is highlighted as above the reference range (display aid only, not a diagnosis).", { n: r.iopUpperReference })}>
            <DataTable caption={t("Eye examinations")} rows={r.exams} rowKey={(e) => e.id} empty={t("No examinations yet.")}
              columns={[
                { header: t("Date"), cell: (e) => <span>{formatDate(e.examinedAt)}{e.superseded ? <> <Badge>{t("corrected")}</Badge></> : null}{e.correctionReason ? <span className="block text-xs text-text-muted">{t("Correction:")} {e.correctionReason}</span> : null}</span> },
                { header: t("Right eye (OD)"), cell: (e) => <EyeCell m={e.right} reference={r.iopUpperReference} /> },
                { header: t("Left eye (OS)"), cell: (e) => <EyeCell m={e.left} reference={r.iopUpperReference} /> },
                { header: t("Examiner"), cell: (e) => e.examinedByName ?? "—" },
              ]} />
          </Card>
          <SpectaclesCard record={r} invalidate={[path]} />
          <Card title={t("Procedures and follow-ups")} icon={<ScanEye />} tone="blue">
            {r.procedures.length === 0 ? <p className="text-sm text-text-muted">{t("No procedures recorded.")}</p> : null}
            <ul className="space-y-4">
              {r.procedures.map((p) => (
                <li key={p.id} className="rounded-lg border border-border p-3 text-sm">
                  <p className="font-medium">{p.name} · <Badge tone="info">{eyeName(p.eye, t)}</Badge> <span className="font-normal text-text-muted">{formatDate(p.performedAt)} · {p.performedByName ?? "—"}</span></p>
                  <ul className="mt-2 space-y-2">
                    {p.followUps.map((f) => (
                      <li key={f.id} className="rounded-md bg-surface-sunken p-2">
                        <span>{t("Follow-up {date}", { date: dateOnly(f.dueOn) })} · </span>
                        <Badge tone={f.closed ? "success" : f.overdue ? "danger" : "neutral"}>{f.stateLabel}</Badge>
                        {f.reviewNote ? <span className="ml-2 text-text-muted">{f.reviewNote}</span> : null}
                        <StepButtons actions={f.available} path={`${VISION}/patients/${r.patientId}/follow-ups/${f.id}/actions`} invalidate={[path]} needsComment={(id) => id === "review"} />
                      </li>
                    ))}
                  </ul>
                </li>
              ))}
            </ul>
            <ProcedureForm patientId={r.patientId} invalidate={[path]} />
          </Card>
        </>
      ) : null}
    </div>
  );
}

// ---------- spectacle prescriptions ----------

function LensTable({ rx }: { rx: SpectaclePrescription }) {
  const t = useT();
  const cl = rx.kind === "contact-lenses";
  const mm = (n: number | null | undefined) => (n === null || n === undefined ? "—" : n.toFixed(1));
  const row = (label: string, l: Lens | null) => (
    <tr>
      <th scope="row" className="py-1 pr-3 text-left font-medium">{label}</th>
      <td className="px-2 text-right tabular-nums">{fmt(l?.sphere, true)}</td>
      <td className="px-2 text-right tabular-nums">{fmt(l?.cylinder, true)}</td>
      <td className="px-2 text-right tabular-nums">{l?.axis ? `${l.axis}°` : "—"}</td>
      <td className="px-2 text-right tabular-nums">{fmt(l?.add, true)}</td>
      {cl ? <><td className="px-2 text-right tabular-nums">{mm(l?.baseCurve)}</td><td className="px-2 text-right tabular-nums">{mm(l?.diameter)}</td></>
        : <td className="px-2 text-center">{l?.visualAcuity ?? "—"}</td>}
    </tr>
  );
  return (
    <div className="overflow-x-auto">
      <table className="min-w-full text-sm">
        <caption className="sr-only">{t("Lens powers for {number}", { number: rx.number })}</caption>
        <thead className="text-xs text-text-muted">
          <tr><th scope="col" className="text-left">{t("Eye")}</th><th scope="col" className="px-2 text-right">{t("Sphere")}</th><th scope="col" className="px-2 text-right">{t("Cylinder")}</th>
            <th scope="col" className="px-2 text-right">{t("Axis")}</th><th scope="col" className="px-2 text-right">{t("Add")}</th>
            {cl ? <><th scope="col" className="px-2 text-right">{t("BC (mm)")}</th><th scope="col" className="px-2 text-right">{t("DIA (mm)")}</th></> : <th scope="col" className="px-2">{t("VA")}</th>}</tr>
        </thead>
        <tbody>{row(t("Right eye (OD)"), rx.right)}{row(t("Left eye (OS)"), rx.left)}</tbody>
      </table>
    </div>
  );
}

const lensTypeLabel: Record<string, string> = { "single-vision": "Single vision", bifocal: "Bifocal", progressive: "Progressive" };
const usageLabel: Record<string, string> = { distance: "Distance", near: "Near (reading)", constant: "Constant wear" };
const clTypeLabel: Record<string, string> = { soft: "Soft", "soft-toric": "Soft toric", rigid: "Rigid gas-permeable" };
const wearLabel: Record<string, string> = { "daily-wear": "Daily wear", "extended-wear": "Extended wear" };
const replacementLabel: Record<string, string> = { daily: "Daily", "two-weekly": "Every two weeks", monthly: "Monthly", quarterly: "Every three months", yearly: "Yearly" };
const describe = (rx: SpectaclePrescription, t: (s: string) => string) => (rx.kind === "contact-lenses"
  ? `${t("Contact lenses")}: ${t(clTypeLabel[rx.lensType] ?? rx.lensType)}, ${t(wearLabel[rx.usage] ?? rx.usage)}, ${t(replacementLabel[rx.replacement ?? ""] ?? rx.replacement ?? "")}${rx.lensBrand ? ` · ${rx.lensBrand}` : ""}`
  : `${t(lensTypeLabel[rx.lensType] ?? rx.lensType)}, ${t(usageLabel[rx.usage] ?? rx.usage)}`);

function SpectaclesCard({ record, invalidate }: { record: VisionRecord; invalidate: string[] }) {
  const t = useT();
  const list = record.spectacles ?? [];
  const current = record.exams.filter((e) => !e.superseded && (e.right?.sphere !== null && e.right?.sphere !== undefined || e.right?.cylinder != null || e.left?.sphere != null || e.left?.cylinder != null));
  return (
    <Card title={t("Spectacle and contact lens prescriptions")} icon={<FileSignature />} tone="indigo"
      description={t("Written from an examination and signed by the prescriber. A signed prescription cannot be changed; void it and write a new one.")}>
      {list.length === 0 ? <p className="text-sm text-text-muted">{t("No spectacle prescriptions yet.")}</p> : null}
      <ul className="space-y-4">
        {list.map((rx) => (
          <li key={rx.id} className="rounded-lg border border-border p-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <p className="font-medium">
                {rx.number} · {describe(rx, t)}{" "}
                {rx.status === "voided" ? <Badge tone="danger">{t("Void")}</Badge> : <Badge tone="success">{t("Signed")}</Badge>}
              </p>
              <Button variant="secondary" icon={<Download />} onClick={() => void download(`${VISION}/patients/${record.patientId}/spectacles/${rx.id}/pdf`, `${rx.number}.pdf`)}>
                {t("Download PDF")}
              </Button>
            </div>
            <p className="mt-1 text-xs text-text-muted">
              {t("Signed by {name} on {date} — “{meaning}”. Valid until {until}.", { name: rx.signedByName ?? "—", date: formatDate(rx.signedAt), meaning: rx.signatureMeaning, until: dateOnly(rx.validUntil) })}
              {rx.pupillaryDistanceMm !== null ? ` ${t("PD {pd} mm.", { pd: rx.pupillaryDistanceMm })}` : ""}
            </p>
            <div className="mt-2"><LensTable rx={rx} /></div>
            {rx.notes ? <p className="mt-2 text-sm">{rx.notes}</p> : null}
            {rx.voidReason ? <p className="mt-2 text-sm text-danger-text">{t("Voided:")} {rx.voidReason}</p> : null}
            {record.canPrescribeSpectacles && rx.status === "signed" ? (
              <VoidSpectacles patientId={record.patientId} id={rx.id} invalidate={invalidate} />
            ) : null}
          </li>
        ))}
      </ul>
      {record.canPrescribeSpectacles ? (
        current.length > 0
          ? <WriteSpectacles patientId={record.patientId} exams={current} invalidate={invalidate} />
          : <p className="mt-4 text-sm text-text-muted">{t("Record an examination with sphere or cylinder to write a spectacle prescription.")}</p>
      ) : null}
    </Card>
  );
}

function VoidSpectacles({ patientId, id, invalidate }: { patientId: string; id: string; invalidate: string[] }) {
  const t = useT();
  const s = useSubmit(invalidate, t("Prescription voided"));
  return (
    <div className="mt-2">
      <InlineAsk label={t("Void…")} field={t("Reason for voiding")} confirm={t("Void prescription")} busy={s.busy}
        onSubmit={(reason) => void s.run(null, () => post(`${VISION}/patients/${patientId}/spectacles/${id}/void`, { reason }))} />
      <SubmitError error={s.error} />
    </div>
  );
}

function WriteSpectacles({ patientId, exams, invalidate }: { patientId: string; exams: EyeExam[]; invalidate: string[] }) {
  const t = useT();
  const [kind, setKind] = useState<"spectacles" | "contact-lenses">("spectacles");
  const [examId, setExamId] = useState(exams[0]!.id);
  const [clType, setClType] = useState("soft");
  const [wear, setWear] = useState("daily-wear");
  const [replacement, setReplacement] = useState("monthly");
  const [brand, setBrand] = useState("");
  const blankEye = { sphere: "", cylinder: "", axis: "", add: "", baseCurve: "", diameter: "" };
  const fromExam = (m: EyeMeasurement | null | undefined) => (m && (m.sphere !== null || m.cylinder !== null)
    ? { ...blankEye, sphere: m.sphere?.toString() ?? "", cylinder: m.cylinder?.toString() ?? "", axis: m.axis?.toString() ?? "", add: m.add?.toString() ?? "", baseCurve: "8.6", diameter: "14.2" }
    : blankEye);
  const [clRight, setClRight] = useState(() => fromExam(exams[0]?.right));
  const [clLeft, setClLeft] = useState(() => fromExam(exams[0]?.left));
  const [lensType, setLensType] = useState("single-vision");
  const [usage, setUsage] = useState("distance");
  const [pd, setPd] = useState("");
  const [notes, setNotes] = useState("");
  const [meaning, setMeaning] = useState("Prescribed");
  const s = useSubmit(invalidate, t("Spectacle prescription signed"));
  const code = s.error?.body && typeof s.error.body === "object" ? (s.error.body as { code?: string }).code : undefined;
  const exam = exams.find((e) => e.id === examId);
  const contacts = kind === "contact-lenses";
  const n = (v: string) => (v.trim() === "" ? null : Number(v));
  const clEye = (e: typeof blankEye) => (e.sphere.trim() === "" && e.cylinder.trim() === "" ? null
    : { sphere: n(e.sphere), cylinder: n(e.cylinder), axis: n(e.axis), add: n(e.add), baseCurve: n(e.baseCurve), diameter: n(e.diameter) });
  const needsAdd = !contacts && lensType !== "single-vision" && [exam?.right, exam?.left].some((m) => m && (m.sphere !== null || m.cylinder !== null) && m.add === null);
  return (
    <div className="mt-4 rounded-lg border border-border bg-surface-sunken p-4" role="group" aria-label={t("Write a spectacle prescription")}>
      <h3 className="font-semibold">{t("Write a spectacle prescription")}</h3>
      <p className="mt-1 text-sm text-text-muted">{t("The powers are taken from the examination you choose, exactly as recorded. Signing needs a recent multi-factor sign-in.")}</p>
      {code === "REAUTH_REQUIRED" ? (
        <div className="mt-3"><Alert tone="warning" title={t("Sign in again to sign")}>
          {t("Signing needs a multi-factor sign-in within the last 5 minutes.")}
          <div className="mt-2"><a className="font-medium text-link underline" href={loginUrl(window.location.pathname, true)}>{t("Sign in again")}</a></div>
        </Alert></div>
      ) : null}
      <form className="mt-3 grid gap-3 sm:grid-cols-2"
        onSubmit={(e) => void s.run(e, () => post(`${VISION}/patients/${patientId}/spectacles`, contacts ? {
          kind, examId, lensType: clType, usage: wear, replacement, lensBrand: brand.trim() || null, right: clEye(clRight), left: clEye(clLeft),
          notes: notes.trim() || null, signatureMeaning: meaning,
        } : {
          examId, lensType, usage, pupillaryDistanceMm: pd.trim() ? Number(pd) : null, notes: notes.trim() || null, signatureMeaning: meaning,
        }))}>
        <SelectField label={t("Prescription for")} value={kind} onChange={(e) => setKind(e.target.value as "spectacles" | "contact-lenses")}>
          <option value="spectacles">{t("Spectacles")}</option><option value="contact-lenses">{t("Contact lenses")}</option>
        </SelectField>
        <SelectField label={t("Examination")} value={examId} onChange={(e) => { setExamId(e.target.value); const ex = exams.find((x) => x.id === e.target.value); setClRight(fromExam(ex?.right)); setClLeft(fromExam(ex?.left)); }}>
          {exams.map((e) => <option key={e.id} value={e.id}>{formatDate(e.examinedAt)} · {e.examinedByName ?? "—"}</option>)}
        </SelectField>
        {contacts ? (
          <>
            <SelectField label={t("Lens type")} value={clType} onChange={(e) => setClType(e.target.value)}>
              {Object.entries(clTypeLabel).map(([k, v]) => <option key={k} value={k}>{t(v)}</option>)}
            </SelectField>
            <SelectField label={t("Wear")} value={wear} onChange={(e) => setWear(e.target.value)}>
              {Object.entries(wearLabel).map(([k, v]) => <option key={k} value={k}>{t(v)}</option>)}
            </SelectField>
            <SelectField label={t("Replacement")} value={replacement} onChange={(e) => setReplacement(e.target.value)}>
              {Object.entries(replacementLabel).map(([k, v]) => <option key={k} value={k}>{t(v)}</option>)}
            </SelectField>
            <TextField label={t("Brand or lens name (optional)")} value={brand} onChange={(e) => setBrand(e.target.value)} maxLength={100} />
            <ContactEye legend={t("Right eye (OD)")} value={clRight} set={setClRight} errors={s.error?.fieldErrors} side="right" />
            <ContactEye legend={t("Left eye (OS)")} value={clLeft} set={setClLeft} errors={s.error?.fieldErrors} side="left" />
          </>
        ) : (
          <>
        <SelectField label={t("Lens type")} value={lensType} onChange={(e) => setLensType(e.target.value)}>
          {Object.entries(lensTypeLabel).map(([k, v]) => <option key={k} value={k}>{t(v)}</option>)}
        </SelectField>
        <SelectField label={t("Use")} value={usage} onChange={(e) => setUsage(e.target.value)}>
          {Object.entries(usageLabel).map(([k, v]) => <option key={k} value={k}>{t(v)}</option>)}
        </SelectField>
        <TextField label={t("Pupillary distance (mm, optional)")} inputMode="decimal" value={pd} onChange={(e) => setPd(e.target.value)} error={s.error?.fieldErrors.pupillaryDistanceMm?.[0]} />
          </>
        )}
        <div className="sm:col-span-2">
          <TextField label={t("Notes (optional, e.g. anti-reflective coating)")} value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={500} error={s.error?.fieldErrors.notes?.[0]} />
        </div>
        {exam && !contacts ? <div className="sm:col-span-2 rounded-md border border-border bg-surface-raised p-3">
          <LensTable rx={{ id: "preview", number: t("preview"), examId, lensType, usage, pupillaryDistanceMm: null, notes: null, validUntil: "", signedAt: "", signedByName: null, signatureMeaning: "",
            status: "signed", voidReason: null, voidedAt: null,
            right: exam.right ? { sphere: exam.right.sphere, cylinder: exam.right.cylinder, axis: exam.right.axis, add: exam.right.add, visualAcuity: exam.right.visualAcuity } : null,
            left: exam.left ? { sphere: exam.left.sphere, cylinder: exam.left.cylinder, axis: exam.left.axis, add: exam.left.add, visualAcuity: exam.left.visualAcuity } : null }} />
        </div> : null}
        {needsAdd ? <div className="sm:col-span-2"><Alert tone="warning" title={t("Near addition missing")}>{t("Bifocal and progressive lenses need an Add for each eye. Record it in a new examination first.")}</Alert></div> : null}
        <TextField label={t("Meaning of your signature")} value={meaning} onChange={(e) => setMeaning(e.target.value)} required maxLength={200} />
        <div className="flex items-end"><Button type="submit" icon={<FileSignature />} disabled={s.busy || needsAdd}>{t("Sign prescription")}</Button></div>
        <div className="sm:col-span-2">{code !== "REAUTH_REQUIRED" ? <SubmitError error={s.error} /> : null}</div>
      </form>
    </div>
  );
}

function ContactEye({ legend, side, value, set, errors }: {
  legend: string; side: "right" | "left"; value: { sphere: string; cylinder: string; axis: string; add: string; baseCurve: string; diameter: string };
  set: (v: { sphere: string; cylinder: string; axis: string; add: string; baseCurve: string; diameter: string }) => void; errors?: Record<string, string[]>;
}) {
  const t = useT();
  const f = (k: keyof typeof value, label: string) => (
    <TextField label={label} inputMode="decimal" value={value[k]} onChange={(e) => set({ ...value, [k]: e.target.value })} error={errors?.[`${side}.${k}`]?.[0]} />
  );
  return (
    <fieldset className="rounded-lg border border-border p-3">
      <legend className="px-1 text-sm font-semibold">{legend}</legend>
      <div className="grid grid-cols-3 gap-2">
        {f("sphere", t("Sphere (D)"))}{f("cylinder", t("Cylinder (D)"))}{f("axis", t("Axis (°)"))}
        {f("add", t("Add (D)"))}{f("baseCurve", t("Base curve (mm)"))}{f("diameter", t("Diameter (mm)"))}
      </div>
    </fieldset>
  );
}

// ---------- recording ----------

interface EyeFields { include: boolean; va: string; iop: string; method: string; dilated: boolean; sphere: string; cylinder: string; axis: string; add: string }
const emptyEye: EyeFields = { include: true, va: "", iop: "", method: "Goldmann", dilated: false, sphere: "", cylinder: "", axis: "", add: "" };

function toEntry(eye: "right" | "left", f: EyeFields) {
  const num = (s: string) => (s.trim() === "" ? null : Number(s));
  const values: Record<string, unknown> = {};
  if (f.va.trim()) values.visualAcuity = f.va.trim();
  if (f.iop.trim()) { values.iop = Number(f.iop); values.iopMethod = f.method; }
  if (f.dilated) values.dilated = true;
  return { eye, values, sphere: num(f.sphere), cylinder: num(f.cylinder), axis: num(f.axis), add: num(f.add) };
}

function ExamForm({ patientId, invalidate }: { patientId: string; invalidate: string[] }) {
  const t = useT();
  const [right, setRight] = useState<EyeFields>(emptyEye);
  const [left, setLeft] = useState<EyeFields>(emptyEye);
  const s = useSubmit(invalidate, t("Examination recorded"));
  const eyes = [right.include ? toEntry("right", right) : null, left.include ? toEntry("left", left) : null].filter(Boolean);
  return (
    <Card title={t("Record an examination")} icon={<Glasses />} tone="blue" description={t("Each eye is recorded separately. Refraction in 0.25 D steps; an axis is needed with a cylinder.")}>
      <form className="space-y-4" onSubmit={(e) => void s.run(e, () => post(`${VISION}/patients/${patientId}/exams`, { eyes }))}>
        <div className="grid gap-4 md:grid-cols-2">
          <EyeFieldset legend={t("Right eye (OD)")} f={right} set={setRight} />
          <EyeFieldset legend={t("Left eye (OS)")} f={left} set={setLeft} />
        </div>
        {s.error && Object.keys(s.error.fieldErrors).length ? (
          <Alert tone="danger" title={s.error.message}>{Object.entries(s.error.fieldErrors).map(([k, v]) => `${k}: ${v.join(", ")}`).join("; ")}</Alert>
        ) : <SubmitError error={s.error} />}
        <Button type="submit" disabled={s.busy || eyes.length === 0}>{t("Record examination")}</Button>
      </form>
    </Card>
  );
}

function EyeFieldset({ legend, f, set }: { legend: string; f: EyeFields; set: (f: EyeFields) => void }) {
  const t = useT();
  const field = (k: keyof EyeFields) => (e: { target: { value: string } }) => set({ ...f, [k]: e.target.value });
  return (
    <fieldset className="rounded-lg border border-border p-3">
      <legend className="px-1 text-sm font-semibold">{legend}</legend>
      <label className="mb-2 flex items-center gap-2 text-sm"><input type="checkbox" checked={f.include} onChange={(e) => set({ ...f, include: e.target.checked })} /> {t("Examined")}</label>
      {f.include ? (
        <div className="grid grid-cols-2 gap-2">
          <TextField label={t("Visual acuity")} value={f.va} onChange={field("va")} placeholder="6/6" maxLength={20} />
          <TextField label={t("IOP (mmHg)")} inputMode="decimal" value={f.iop} onChange={field("iop")} />
          {f.iop ? <SelectField label={t("IOP method")} value={f.method} onChange={field("method")}>{["Goldmann", "non-contact", "rebound"].map((m) => <option key={m}>{m}</option>)}</SelectField> : null}
          <TextField label={t("Sphere (D)")} inputMode="decimal" value={f.sphere} onChange={field("sphere")} />
          <TextField label={t("Cylinder (D)")} inputMode="decimal" value={f.cylinder} onChange={field("cylinder")} />
          <TextField label={t("Axis (°)")} inputMode="numeric" value={f.axis} onChange={field("axis")} />
          <TextField label={t("Add (D)")} inputMode="decimal" value={f.add} onChange={field("add")} />
          <label className="col-span-2 flex items-center gap-2 text-sm"><input type="checkbox" checked={f.dilated} onChange={(e) => set({ ...f, dilated: e.target.checked })} /> {t("Pupil dilated")}</label>
        </div>
      ) : null}
    </fieldset>
  );
}

function ProcedureForm({ patientId, invalidate }: { patientId: string; invalidate: string[] }) {
  const t = useT();
  const [eye, setEye] = useState("right");
  const [name, setName] = useState("");
  const s = useSubmit(invalidate, t("Procedure recorded; follow-ups scheduled"));
  return (
    <form className="mt-4 grid gap-2 rounded-lg border border-dashed border-border p-3 sm:grid-cols-[140px_1fr_auto] sm:items-end"
      onSubmit={(e) => void s.run(e, () => post(`${VISION}/patients/${patientId}/procedures`, { eye, name }))}>
      <SelectField label={t("Eye")} value={eye} onChange={(e) => setEye(e.target.value)}>
        <option value="right">{t("Right (OD)")}</option><option value="left">{t("Left (OS)")}</option><option value="both">{t("Both (OU)")}</option>
      </SelectField>
      <TextField label={t("Procedure performed")} value={name} onChange={(e) => setName(e.target.value)} required maxLength={100} />
      <Button type="submit" variant="secondary" icon={<Plus />} disabled={s.busy}>{t("Record")}</Button>
      <div className="sm:col-span-3"><SubmitError error={s.error} /></div>
    </form>
  );
}
