import { Alert, Badge, Button, Card, DataTable, PageHeader, SelectField, TextAreaField, TextField } from "@healthos/ui-kit";
import { Activity, AlertTriangle, Download, FileSignature, HeartPulse, ListChecks, Plus, Stethoscope } from "lucide-react";
import { useState, type ReactNode } from "react";
import { Link, useParams } from "react-router";
import { download, loginUrl, post } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { InlineAsk } from "./Prescriptions";
import { TrendChart } from "./Trends";
import { BackLink, dateOnly } from "./Specialty";

// ---------- types (general practice pack API) ----------

export interface VitalSigns {
  id: string; takenAt: string; recordedAt: string; recordedByName: string | null; encounterId: string | null;
  systolic: number | null; diastolic: number | null; pulse: number | null; temperature: number | null; temperatureUnit: "C" | "F" | null;
  respiratoryRate: number | null; spo2: number | null; weightKg: number | null; heightCm: number | null; bmi: number | null;
  bloodSugarMgDl: number | null; sugarTiming: string | null; note: string | null; correctsId: string | null; correctionReason: string | null;
  superseded: boolean; flags: string[];
}
interface Certificate {
  id: string; patientId: string; number: string; kind: "sick-leave" | "fitness" | "general"; examinedOn: string; fromDate: string | null; toDate: string | null;
  days: number | null; condition: string | null; purpose: string | null; body: string | null; remarks: string | null; signedAt: string; signedByName: string | null;
  signatureMeaning: string; status: "signed" | "voided"; voidReason: string | null; voidedAt: string | null; patientName?: string | null; mrn?: string | null;
}
export interface Condition {
  id: string; name: string; since: string | null; note: string | null; status: "active" | "resolved" | "entered-in-error"; recordedAt: string; recordedByName: string | null;
  changedAt: string | null; changedByName: string | null; changeReason: string | null;
}
export interface GeneralRecord {
  patientId: string; patientName: string; mrn: string; ageYears: number; sex: string; vitals: VitalSigns[]; certificates: Certificate[];
  canRecordVitals: boolean; canSignCertificates: boolean; conditions?: Condition[] | null; canEditConditions?: boolean;
}
interface ConditionCount { name: string; patients: number }
interface ConditionPatient {
  patientId: string; patientName: string | null; mrn: string | null; condition: string; since: string | null; recordedAt: string;
  lastVitalsAt: string | null; lastSystolic: number | null; lastDiastolic: number | null; lastSugarMgDl: number | null; lastSugarTiming: string | null; lastWeightKg: number | null;
}

/** Common conditions offered as suggestions while typing (any name can be entered). */
const COMMON_CONDITIONS = [
  "Hypertension", "Type 2 diabetes", "Type 1 diabetes", "Prediabetes", "Dyslipidaemia", "Hypothyroidism", "Hyperthyroidism", "Asthma", "COPD", "Allergic rhinitis",
  "Coronary artery disease", "Heart failure", "Atrial fibrillation", "Chronic kidney disease", "Fatty liver disease", "Gastro-oesophageal reflux", "Irritable bowel syndrome",
  "Osteoarthritis", "Rheumatoid arthritis", "Gout", "Low back pain", "Migraine", "Epilepsy", "Depression", "Anxiety", "Insomnia", "Obesity", "Anaemia",
  "Vitamin D deficiency", "Vitamin B12 deficiency", "Polycystic ovary syndrome", "Benign prostatic hyperplasia", "Psoriasis", "Eczema", "Tuberculosis (on treatment)", "Pregnancy",
];

export const GENERAL = "/api/specialty/general";
const SUGAR: Record<string, string> = { fasting: "fasting", random: "random", "post-meal": "after a meal" };
const KIND: Record<string, string> = { "sick-leave": "Sick leave", fitness: "Fitness", general: "In my own words" };

/** A reading, marked when it is outside the usual adult range (never by colour alone). */
function Reading({ value, unit, flagged }: { value: ReactNode; unit?: string; flagged?: boolean }) {
  const t = useT();
  if (value === null || value === undefined || value === "") return <span className="text-text-muted">—</span>;
  return (
    <span className={`relative whitespace-nowrap tabular-nums ${flagged ? "font-semibold text-warning-text" : ""}`}>
      {flagged ? <AlertTriangle className="mr-1 inline h-3.5 w-3.5" aria-hidden="true" /> : null}
      {value}{unit ? <span className="ml-0.5 text-xs font-normal text-text-muted">{unit}</span> : null}
      {flagged ? <span className="sr-only"> ({t("outside the usual range")})</span> : null}
    </span>
  );
}

const bp = (v: VitalSigns) => (v.systolic !== null ? `${v.systolic}/${v.diastolic}` : null);
const temp = (v: VitalSigns) => (v.temperature !== null ? `${v.temperature.toFixed(1)}` : null);
const has = (v: VitalSigns, f: string) => v.flags.includes(f);

// ---------- latest vitals (also shown on the patient record) ----------

export function LatestVitals({ record, compact = false }: { record: GeneralRecord; compact?: boolean }) {
  const t = useT();
  const current = record.vitals.filter((v) => !v.superseded);
  const v = current[0];
  if (!v) return <p className="text-sm text-text-muted">{t("No vital signs recorded yet.")}</p>;
  // Weight and height may come from an earlier visit; show the latest of each.
  const weight = current.find((x) => x.weightKg !== null);
  const sugar = current.find((x) => x.bloodSugarMgDl !== null);
  const tiles: [string, ReactNode][] = [
    [t("Blood pressure"), <Reading value={bp(v)} unit="mmHg" flagged={has(v, "bp-high") || has(v, "bp-low")} />],
    [t("Pulse"), <Reading value={v.pulse} unit="/min" flagged={has(v, "pulse")} />],
    [t("Temperature"), <Reading value={temp(v)} unit={v.temperatureUnit ? `°${v.temperatureUnit}` : undefined} flagged={has(v, "temperature")} />],
    [t("SpO₂"), <Reading value={v.spo2} unit="%" flagged={has(v, "spo2")} />],
    [t("Weight"), <Reading value={weight?.weightKg} unit="kg" />],
    [t("BMI"), <Reading value={(weight?.bmi ?? v.bmi)?.toFixed(1)} />],
    [t("Blood sugar"), sugar ? <span><Reading value={sugar.bloodSugarMgDl} unit="mg/dL" flagged={has(sugar, "sugar-high") || has(sugar, "sugar-low")} />
      <span className="block text-xs text-text-muted">{t(SUGAR[sugar.sugarTiming ?? ""] ?? "")}</span></span> : <Reading value={null} />],
  ];
  return (
    <div>
      <dl className={`grid gap-3 ${compact ? "grid-cols-2 sm:grid-cols-4 xl:grid-cols-2" : "grid-cols-2 sm:grid-cols-4 lg:grid-cols-7"}`}>
        {tiles.map(([label, value]) => (
          <div key={label} className="rounded-lg border border-border bg-surface-raised px-3 py-2">
            <dt className="text-xs font-medium text-text-muted">{label}</dt>
            <dd className="mt-0.5 text-lg">{value}</dd>
          </div>
        ))}
      </dl>
      <p className="mt-2 text-xs text-text-muted">
        {t("Taken {date} by {name}.", { date: formatDate(v.takenAt), name: v.recordedByName ?? "—" })}{" "}
        {t("Marked values are outside the usual adult range: a display aid, not a diagnosis.")}
      </p>
    </div>
  );
}

/** A compact card for the patient record: the latest readings and a link to record more or issue a certificate. */
export function LatestVitalsCard({ patientId }: { patientId: string }) {
  const t = useT();
  const rec = useApi<GeneralRecord>(`${GENERAL}/patients/${patientId}/record`);
  return (
    <Card title={t("Vital signs")} icon={<HeartPulse />} tone="rose"
      actions={<Link to={`/clinic/general/patients/${patientId}`} className="text-sm font-medium text-link hover:underline">{t("Vitals & certificates")}</Link>}>
      <QueryState error={rec.error} isPending={rec.isPending} label={t("vital signs")} />
      {rec.data ? <LatestVitals record={rec.data} compact /> : null}
    </Card>
  );
}

// ---------- the patient's vitals and certificates ----------

export function GeneralRecordPage() {
  const t = useT();
  const { patientId } = useParams();
  const path = `${GENERAL}/patients/${patientId}/record`;
  const rec = useApi<GeneralRecord>(path);
  const r = rec.data;
  return (
    <div className="space-y-6">
      <BackLink to={`/clinic/patients/${patientId}`} label={t("Patient record")} />
      <QueryState error={rec.error} isPending={rec.isPending} label={t("vital signs")} />
      {r ? (
        <>
          <PageHeader icon={<Stethoscope />} tone="rose" title={`${t("Vitals & certificates")} · ${r.patientName}`}
            description={t("{mrn} · {age} yrs · {sex}", { mrn: r.mrn, age: r.ageYears, sex: t(r.sex) })} />
          <ConditionsCard record={r} invalidate={[path]} />
          <Card title={t("Latest readings")} icon={<HeartPulse />} tone="rose"><LatestVitals record={r} /></Card>
          <TrendsCard record={r} />
          {r.canRecordVitals ? <VitalsForm patientId={r.patientId} invalidate={[path]} /> : null}
          <VitalsHistory record={r} invalidate={[path]} />
          <CertificatesCard record={r} invalidate={[path, `${GENERAL}/certificates?days=30`]} />
        </>
      ) : null}
    </div>
  );
}

const TEMP_UNIT_KEY = "healthos.temperatureUnit";

function VitalsForm({ patientId, invalidate, corrects, onDone }: { patientId: string; invalidate: string[]; corrects?: VitalSigns; onDone?: () => void }) {
  const t = useT();
  const blank = { systolic: "", diastolic: "", pulse: "", temperature: "", respiratoryRate: "", spo2: "", weightKg: "", heightCm: "", bloodSugarMgDl: "", note: "" };
  const fromSet = (v: VitalSigns) => ({
    systolic: v.systolic?.toString() ?? "", diastolic: v.diastolic?.toString() ?? "", pulse: v.pulse?.toString() ?? "", temperature: v.temperature?.toString() ?? "",
    respiratoryRate: v.respiratoryRate?.toString() ?? "", spo2: v.spo2?.toString() ?? "", weightKg: v.weightKg?.toString() ?? "", heightCm: v.heightCm?.toString() ?? "",
    bloodSugarMgDl: v.bloodSugarMgDl?.toString() ?? "", note: v.note ?? "",
  });
  const [f, setF] = useState(corrects ? fromSet(corrects) : blank);
  const [unit, setUnit] = useState<"C" | "F">(corrects?.temperatureUnit ?? (localStorage.getItem(TEMP_UNIT_KEY) === "C" ? "C" : "F"));
  const [timing, setTiming] = useState(corrects?.sugarTiming ?? "random");
  const [reason, setReason] = useState("");
  const s = useSubmit(invalidate, corrects ? t("Readings corrected") : t("Vital signs saved"));
  const set = (k: keyof typeof blank) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value });
  const n = (v: string) => (v.trim() === "" ? null : Number(v.replace(",", ".")));
  const err = (k: string) => s.error?.fieldErrors[k]?.[0];
  const field = (k: keyof typeof blank, label: string, mode: "numeric" | "decimal" = "numeric") => (
    <TextField label={label} inputMode={mode} value={f[k]} onChange={set(k)} error={err(k)} />
  );
  return (
    <Card title={corrects ? t("Correct these readings") : t("Record vital signs")} icon={<Activity />} tone="rose"
      description={corrects ? t("The original readings are kept and marked as corrected.") : t("Fill in what was measured; leave the rest empty.")}>
      <form className="space-y-4" onSubmit={(e) => void s.run(e, async () => {
        await post(`${GENERAL}/patients/${patientId}/vitals`, {
          systolic: n(f.systolic), diastolic: n(f.diastolic), pulse: n(f.pulse), temperature: n(f.temperature), temperatureUnit: f.temperature.trim() ? unit : null,
          respiratoryRate: n(f.respiratoryRate), spo2: n(f.spo2), weightKg: n(f.weightKg), heightCm: n(f.heightCm), bloodSugarMgDl: n(f.bloodSugarMgDl),
          sugarTiming: f.bloodSugarMgDl.trim() ? timing : null, note: f.note.trim() || null,
          correctsId: corrects?.id ?? null, correctionReason: corrects ? reason.trim() : null,
        });
        localStorage.setItem(TEMP_UNIT_KEY, unit);
        setF(blank);
        onDone?.();
      })}>
        <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
          <fieldset className="grid grid-cols-2 gap-2 sm:col-span-2 lg:col-span-1">
            <legend className="sr-only">{t("Blood pressure")}</legend>
            {field("systolic", t("BP upper (mmHg)"))}
            {field("diastolic", t("BP lower (mmHg)"))}
          </fieldset>
          {field("pulse", t("Pulse (/min)"))}
          <div className="grid grid-cols-[1fr_auto] items-end gap-2">
            {field("temperature", t("Temperature"), "decimal")}
            <SelectField label={t("Unit")} value={unit} onChange={(e) => setUnit(e.target.value as "C" | "F")} error={err("temperatureUnit")}>
              <option value="F">°F</option><option value="C">°C</option>
            </SelectField>
          </div>
          {field("spo2", t("SpO₂ (%)"))}
          {field("respiratoryRate", t("Breathing rate (/min)"))}
          {field("weightKg", t("Weight (kg)"), "decimal")}
          {field("heightCm", t("Height (cm)"), "decimal")}
          <div className="grid grid-cols-[1fr_auto] items-end gap-2">
            {field("bloodSugarMgDl", t("Blood sugar (mg/dL)"))}
            <SelectField label={t("When")} value={timing} onChange={(e) => setTiming(e.target.value)} error={err("sugarTiming")}>
              {Object.entries(SUGAR).map(([k, v]) => <option key={k} value={k}>{t(v)}</option>)}
            </SelectField>
          </div>
        </div>
        <TextField label={t("Note (optional)")} value={f.note} onChange={set("note")} maxLength={500} error={err("note")} />
        {corrects ? <TextField label={t("Reason for the correction")} value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={500} error={err("correctionReason")} /> : null}
        <SubmitError error={s.error} />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" icon={<Plus />} disabled={s.busy}>{corrects ? t("Save correction") : t("Save readings")}</Button>
          {onDone ? <Button variant="ghost" onClick={onDone}>{t("Cancel")}</Button> : null}
        </div>
      </form>
    </Card>
  );
}

function VitalsHistory({ record, invalidate }: { record: GeneralRecord; invalidate: string[] }) {
  const t = useT();
  const [correcting, setCorrecting] = useState<VitalSigns | null>(null);
  return (
    <>
      <Card title={t("Readings over time")} icon={<Activity />} tone="rose">
        <div className="-mx-1 min-w-0 overflow-x-auto px-1"><DataTable caption={t("Vital signs history")} rows={record.vitals} rowKey={(v) => v.id} empty={t("No vital signs recorded yet.")}
          columns={[
            { header: t("Taken"), cell: (v) => (
              <span>{formatDate(v.takenAt)}
                {v.superseded ? <> <Badge>{t("corrected")}</Badge></> : null}
                <span className="block text-xs text-text-muted">{v.recordedByName ?? "—"}</span>
                {v.respiratoryRate !== null ? <span className={`relative block text-xs ${has(v, "respiratory-rate") ? "font-semibold text-warning-text" : "text-text-muted"}`}>{t("Breathing {n}/min", { n: v.respiratoryRate })}{has(v, "respiratory-rate") ? <span className="sr-only"> ({t("outside the usual range")})</span> : null}</span> : null}
                {v.note ? <span className="block text-xs text-text-muted">{v.note}</span> : null}
                {v.correctionReason ? <span className="block text-xs text-text-muted">{t("Correction:")} {v.correctionReason}</span> : null}
              </span>
            ) },
            { header: t("BP"), cell: (v) => <Reading value={bp(v)} flagged={has(v, "bp-high") || has(v, "bp-low")} /> },
            { header: t("Pulse"), cell: (v) => <Reading value={v.pulse} flagged={has(v, "pulse")} /> },
            { header: t("Temp."), cell: (v) => <Reading value={temp(v)} unit={v.temperatureUnit ? `°${v.temperatureUnit}` : undefined} flagged={has(v, "temperature")} /> },
            { header: t("SpO₂"), cell: (v) => <Reading value={v.spo2} unit="%" flagged={has(v, "spo2")} /> },
            { header: t("Weight"), cell: (v) => <span><Reading value={v.weightKg} unit="kg" />{v.bmi !== null ? <span className="block text-xs text-text-muted">{t("BMI {n}", { n: v.bmi.toFixed(1) })}</span> : null}</span> },
            { header: t("Sugar"), cell: (v) => v.bloodSugarMgDl === null ? <Reading value={null} />
              : <span><Reading value={v.bloodSugarMgDl} flagged={has(v, "sugar-high") || has(v, "sugar-low")} /> <span className="text-xs text-text-muted">{t(SUGAR[v.sugarTiming ?? ""] ?? "")}</span></span> },
            { header: t("Actions"), cell: (v) => record.canRecordVitals && !v.superseded
              ? <Button variant="ghost" onClick={() => setCorrecting(v)}>{t("Correct…")}</Button> : null },
          ]} /></div>
      </Card>
      {correcting ? <VitalsForm key={correcting.id} patientId={record.patientId} invalidate={invalidate} corrects={correcting} onDone={() => setCorrecting(null)} /> : null}
    </>
  );
}

// ---------- certificates ----------

const describeCertificate = (c: Certificate, t: (s: string, v?: Record<string, string | number>) => string) =>
  c.kind === "sick-leave" ? t("Unfit {from} – {to} ({n} days)", { from: dateOnly(c.fromDate!), to: dateOnly(c.toDate!), n: c.days ?? 0 })
    : c.kind === "fitness" ? t("Fit from {date}", { date: dateOnly(c.fromDate!) }) + (c.purpose ? ` · ${c.purpose}` : "")
      : (c.body ?? "").slice(0, 80) + ((c.body ?? "").length > 80 ? "…" : "");

function CertificatesCard({ record, invalidate }: { record: GeneralRecord; invalidate: string[] }) {
  const t = useT();
  return (
    <Card title={t("Medical certificates")} icon={<FileSignature />} tone="indigo"
      description={t("Signed by the doctor. A signed certificate cannot be changed; void it and issue a new one.")}>
      {record.certificates.length === 0 ? <p className="text-sm text-text-muted">{t("No certificates yet.")}</p> : null}
      <ul className="space-y-3">
        {record.certificates.map((c) => (
          <li key={c.id} className="rounded-lg border border-border p-3">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <p className="font-medium">
                {c.number} · {t(KIND[c.kind] ?? c.kind)} · {describeCertificate(c, t)}{" "}
                {c.status === "voided" ? <Badge tone="danger">{t("Void")}</Badge> : <Badge tone="success">{t("Signed")}</Badge>}
              </p>
              <Button variant="secondary" icon={<Download />} onClick={() => void download(`${GENERAL}/patients/${record.patientId}/certificates/${c.id}/pdf`, `${c.number}.pdf`)}>
                {t("Download PDF")}
              </Button>
            </div>
            <p className="mt-1 text-xs text-text-muted">
              {t("Signed by {name} on {date} — “{meaning}”.", { name: c.signedByName ?? "—", date: formatDate(c.signedAt), meaning: c.signatureMeaning })}
              {c.condition ? ` ${t("Condition:")} ${c.condition}.` : ""}
            </p>
            {c.voidReason ? <p className="mt-2 text-sm text-danger-text">{t("Voided:")} {c.voidReason}</p> : null}
            {record.canSignCertificates && c.status === "signed" ? <VoidCertificate patientId={record.patientId} id={c.id} invalidate={invalidate} /> : null}
          </li>
        ))}
      </ul>
      {record.canSignCertificates ? <IssueCertificate patientId={record.patientId} invalidate={invalidate} /> : null}
    </Card>
  );
}

function VoidCertificate({ patientId, id, invalidate }: { patientId: string; id: string; invalidate: string[] }) {
  const t = useT();
  const s = useSubmit(invalidate, t("Certificate voided"));
  return (
    <div className="mt-2">
      <InlineAsk label={t("Void…")} field={t("Reason for voiding")} confirm={t("Void certificate")} busy={s.busy}
        onSubmit={(reason) => void s.run(null, () => post(`${GENERAL}/patients/${patientId}/certificates/${id}/void`, { reason }))} />
      <SubmitError error={s.error} />
    </div>
  );
}

const isoDay = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;

function IssueCertificate({ patientId, invalidate }: { patientId: string; invalidate: string[] }) {
  const t = useT();
  const today = isoDay(new Date());
  const [open, setOpen] = useState(false);
  const [kind, setKind] = useState<Certificate["kind"]>("sick-leave");
  const [examinedOn, setExaminedOn] = useState(today);
  const [from, setFrom] = useState(today);
  const [to, setTo] = useState(isoDay(new Date(Date.now() + 2 * 86_400_000)));
  const [condition, setCondition] = useState("");
  const [purpose, setPurpose] = useState("");
  const [body, setBody] = useState("");
  const [remarks, setRemarks] = useState("");
  const [meaning, setMeaning] = useState("Certified");
  const s = useSubmit(invalidate, t("Certificate signed"));
  const code = s.error?.body && typeof s.error.body === "object" ? (s.error.body as { code?: string }).code : undefined;
  const err = (k: string) => s.error?.fieldErrors[k]?.[0];
  const days = kind === "sick-leave" && from && to ? Math.round((Date.parse(to) - Date.parse(from)) / 86_400_000) + 1 : null;
  if (!open) return <div className="mt-4"><Button icon={<Plus />} onClick={() => setOpen(true)}>{t("Issue a certificate")}</Button></div>;
  return (
    <div className="mt-4 rounded-lg border border-border bg-surface-sunken p-4" role="group" aria-label={t("Issue a certificate")}>
      <h3 className="font-semibold">{t("Issue a certificate")}</h3>
      <p className="mt-1 text-sm text-text-muted">{t("Signing needs a recent multi-factor sign-in. The condition is optional: leave it out if the patient prefers.")}</p>
      {code === "REAUTH_REQUIRED" ? (
        <div className="mt-3"><Alert tone="warning" title={t("Sign in again to sign")}>
          {t("Signing needs a multi-factor sign-in within the last 5 minutes.")}
          <div className="mt-2"><a className="font-medium text-link underline" href={loginUrl(window.location.pathname, true)}>{t("Sign in again")}</a></div>
        </Alert></div>
      ) : null}
      <form className="mt-3 grid gap-3 sm:grid-cols-2" onSubmit={(e) => void s.run(e, async () => {
        await post(`${GENERAL}/patients/${patientId}/certificates`, {
          kind, examinedOn, fromDate: kind === "general" ? null : from, toDate: kind === "sick-leave" ? to : null,
          condition: kind === "general" ? null : condition.trim() || null, purpose: kind === "fitness" ? purpose.trim() || null : null,
          body: kind === "general" ? body.trim() : null, remarks: remarks.trim() || null, signatureMeaning: meaning,
        });
        setOpen(false);
      })}>
        <SelectField label={t("Certificate")} value={kind} onChange={(e) => setKind(e.target.value as Certificate["kind"])} error={err("kind")}>
          {Object.entries(KIND).map(([k, v]) => <option key={k} value={k}>{t(v)}</option>)}
        </SelectField>
        <TextField label={t("Examined on")} type="date" value={examinedOn} max={today} onChange={(e) => setExaminedOn(e.target.value)} error={err("examinedOn")} />
        {kind === "sick-leave" ? (
          <>
            <TextField label={t("Unfit from")} type="date" value={from} onChange={(e) => setFrom(e.target.value)} error={err("fromDate")} />
            <TextField label={t("Unfit until (included)")} type="date" value={to} min={from} onChange={(e) => setTo(e.target.value)} error={err("toDate")}
              hint={days && days > 0 ? t("{n} days", { n: days }) : undefined} />
          </>
        ) : null}
        {kind === "fitness" ? (
          <>
            <TextField label={t("Fit from")} type="date" value={from} onChange={(e) => setFrom(e.target.value)} error={err("fromDate")} />
            <TextField label={t("Fit for (optional, e.g. joining a new job)")} value={purpose} onChange={(e) => setPurpose(e.target.value)} maxLength={200} error={err("purpose")}
              hint={t("Left empty, the certificate says “fit to resume normal duties”.")} />
          </>
        ) : null}
        {kind !== "general" ? (
          <div className="sm:col-span-2">
            <TextField label={t("Condition (optional)")} value={condition} onChange={(e) => setCondition(e.target.value)} maxLength={300} error={err("condition")} />
          </div>
        ) : (
          <div className="sm:col-span-2">
            <TextAreaField label={t("Certificate text")} value={body} onChange={(e) => setBody(e.target.value)} maxLength={2000} rows={4} required error={err("body")} />
          </div>
        )}
        <div className="sm:col-span-2">
          <TextField label={t("Remarks (optional)")} value={remarks} onChange={(e) => setRemarks(e.target.value)} maxLength={500} error={err("remarks")} />
        </div>
        <TextField label={t("What your signature means")} value={meaning} onChange={(e) => setMeaning(e.target.value)} required maxLength={200} />
        <div className="sm:col-span-2"><SubmitError error={s.error} /></div>
        <div className="flex flex-wrap gap-2 sm:col-span-2">
          <Button type="submit" icon={<FileSignature />} disabled={s.busy}>{t("Sign certificate")}</Button>
          <Button variant="ghost" onClick={() => setOpen(false)}>{t("Cancel")}</Button>
        </div>
      </form>
    </div>
  );
}

// ---------- the clinic's certificate register ----------

export function GeneralHomePage() {
  const t = useT();
  const [days, setDays] = useState(30);
  const list = useApi<Certificate[]>(`${GENERAL}/certificates?days=${days}`);
  return (
    <div className="space-y-6">
      <PageHeader icon={<Stethoscope />} tone="rose" title={t("Vitals & certificates")}
        description={t("Open a patient's record to record vital signs, conditions or a medical certificate. Here: the conditions across your clinic and every certificate signed.")} />
      <ConditionsOverview />
      <Card title={t("Certificate register")} icon={<FileSignature />} tone="indigo"
        actions={<div className="w-40"><SelectField label={t("Period")} value={String(days)} onChange={(e) => setDays(Number(e.target.value))}>
          <option value="7">{t("Last 7 days")}</option><option value="30">{t("Last 30 days")}</option><option value="90">{t("Last 90 days")}</option><option value="366">{t("Last 12 months")}</option>
        </SelectField></div>}>
        <QueryState error={list.error} isPending={list.isPending} label={t("certificates")} />
        {list.data ? (
          <DataTable caption={t("Certificate register")} rows={list.data} rowKey={(c) => c.id} empty={t("No certificates in this period.")}
            columns={[
              { header: t("Number"), cell: (c) => <span className="whitespace-nowrap tabular-nums">{c.number}</span> },
              { header: t("Patient"), cell: (c) => <Link className="font-medium text-link hover:underline" to={`/clinic/general/patients/${c.patientId}`}>{c.patientName ?? "—"}</Link> },
              { header: t("Certificate"), cell: (c) => <span>{t(KIND[c.kind] ?? c.kind)}<span className="block text-xs text-text-muted">{describeCertificate(c, t)}</span></span> },
              { header: t("Signed"), cell: (c) => <span className="whitespace-nowrap">{formatDate(c.signedAt)}<span className="block text-xs text-text-muted">{c.signedByName ?? "—"}</span></span> },
              { header: t("Status"), cell: (c) => c.status === "voided" ? <Badge tone="danger">{t("Void")}</Badge> : <Badge tone="success">{t("Signed")}</Badge> },
            ]} />
        ) : null}
      </Card>
    </div>
  );
}

// ---------- diagnosis list ----------

/** Active conditions as chips for the patient header (empty when there are none). */
export function ConditionChips({ patientId }: { patientId: string }) {
  const t = useT();
  const rec = useApi<GeneralRecord>(`${GENERAL}/patients/${patientId}/record`);
  const active = (rec.data?.conditions ?? []).filter((c) => c.status === "active");
  return (
    <>
      {active.map((c) => (
        <li key={c.id} className="inline-flex items-center gap-1.5 rounded-full bg-blue-50 px-3 py-1 text-xs font-semibold text-blue-700">
          <span className="sr-only">{t("Condition:")} </span>{c.name}{c.since ? <span className="font-normal"> · {c.since}</span> : null}
        </li>
      ))}
    </>
  );
}

function ConditionsCard({ record, invalidate }: { record: GeneralRecord; invalidate: string[] }) {
  const t = useT();
  const all = record.conditions ?? [];
  const active = all.filter((c) => c.status === "active");
  const past = all.filter((c) => c.status !== "active");
  const [name, setName] = useState("");
  const [since, setSince] = useState("");
  const [note, setNote] = useState("");
  const add = useSubmit(invalidate, t("Condition added"));
  const change = useSubmit(invalidate, t("Condition updated"));
  const status = (id: string, value: Condition["status"], reason?: string) =>
    void change.run(null, () => post(`${GENERAL}/patients/${record.patientId}/conditions/${id}/status`, { status: value, reason: reason ?? null }));
  return (
    <Card title={t("Conditions")} icon={<ListChecks />} tone="blue"
      description={t("The patient's diagnosis list, as recorded by the doctor. Entries are never deleted: mark them resolved, or entered in error.")}>
      {active.length === 0 ? <p className="text-sm text-text-muted">{t("No active conditions recorded.")}</p> : null}
      <ul className="divide-y divide-border">
        {active.map((c) => (
          <li key={c.id} className="flex flex-wrap items-center justify-between gap-2 py-2">
            <span>
              <span className="font-medium">{c.name}</span>{c.since ? <span className="text-text-muted"> · {t("since {when}", { when: c.since })}</span> : null}
              {c.note ? <span className="block text-sm text-text-muted">{c.note}</span> : null}
              <span className="block text-xs text-text-muted">{t("Recorded {date} by {name}", { date: formatDate(c.recordedAt), name: c.recordedByName ?? "—" })}</span>
            </span>
            {record.canEditConditions ? (
              <span className="flex flex-wrap items-end gap-2">
                <Button variant="secondary" disabled={change.busy} onClick={() => status(c.id, "resolved")}>{t("Resolved")}</Button>
                <InlineAsk label={t("Entered in error…")} field={t("Why is this entry wrong?")} confirm={t("Mark as error")} busy={change.busy}
                  onSubmit={(reason) => status(c.id, "entered-in-error", reason)} />
              </span>
            ) : null}
          </li>
        ))}
      </ul>
      <SubmitError error={change.error} />
      {past.length > 0 ? (
        <details className="mt-3 text-sm">
          <summary className="cursor-pointer font-medium text-link">{t("Past conditions and corrections ({n})", { n: past.length })}</summary>
          <ul className="mt-2 space-y-1">
            {past.map((c) => (
              <li key={c.id} className="flex flex-wrap items-center gap-2">
                <span className={c.status === "entered-in-error" ? "text-text-muted line-through" : ""}>{c.name}</span>
                <Badge tone={c.status === "resolved" ? "success" : "neutral"}>{c.status === "resolved" ? t("Resolved") : t("Entered in error")}</Badge>
                {c.changeReason ? <span className="text-xs text-text-muted">{c.changeReason}</span> : null}
                {record.canEditConditions && c.status === "resolved"
                  ? <Button variant="ghost" disabled={change.busy} onClick={() => status(c.id, "active")}>{t("Active again")}</Button> : null}
              </li>
            ))}
          </ul>
        </details>
      ) : null}
      {record.canEditConditions ? (
        <form className="mt-4 grid gap-3 border-t border-border pt-4 sm:grid-cols-[2fr_1fr_2fr_auto] sm:items-end"
          onSubmit={(e) => void add.run(e, async () => {
            await post(`${GENERAL}/patients/${record.patientId}/conditions`, { name: name.trim(), since: since.trim() || null, note: note.trim() || null });
            setName(""); setSince(""); setNote("");
          })}>
          <datalist id="common-conditions">{COMMON_CONDITIONS.map((c) => <option key={c} value={c} />)}</datalist>
          <TextField label={t("Condition")} list="common-conditions" value={name} onChange={(e) => setName(e.target.value)} required maxLength={200} error={add.error?.fieldErrors.name?.[0]} />
          <TextField label={t("Since (optional)")} value={since} onChange={(e) => setSince(e.target.value)} placeholder="2019" maxLength={40} />
          <TextField label={t("Note (optional)")} value={note} onChange={(e) => setNote(e.target.value)} maxLength={500} />
          <Button type="submit" icon={<Plus />} disabled={add.busy || !name.trim()}>{t("Add")}</Button>
          <div className="sm:col-span-4"><SubmitError error={add.error} /></div>
        </form>
      ) : null}
    </Card>
  );
}

// ---------- trends ----------

function TrendsCard({ record }: { record: GeneralRecord }) {
  const t = useT();
  const sets = record.vitals.filter((v) => !v.superseded);
  const at = (v: VitalSigns) => Date.parse(v.takenAt);
  const bpSets = sets.filter((v) => v.systolic !== null);
  const weights = sets.filter((v) => v.weightKg !== null);
  const sugars = sets.filter((v) => v.bloodSugarMgDl !== null);
  if (bpSets.length < 2 && weights.length < 2 && sugars.length < 2) return null;
  const adult = record.ageYears >= 18;
  return (
    <Card title={t("Trends")} icon={<Activity />} tone="rose"
      description={t("Each dot is a reading; point at it for the value and date. Dashed lines mark where readings start being marked for adults.")}>
      <div className="grid gap-6 md:grid-cols-2">
        {bpSets.length >= 2 ? <TrendChart title={t("Blood pressure")} unit="mmHg"
          series={[
            { name: t("upper"), tone: "rose", points: bpSets.map((v) => ({ at: at(v), value: v.systolic! })) },
            { name: t("lower"), tone: "blue", points: bpSets.map((v) => ({ at: at(v), value: v.diastolic! })) },
          ]}
          references={adult ? [{ value: 140, label: "140" }, { value: 90, label: "90" }] : []} /> : null}
        {weights.length >= 2 ? <TrendChart title={t("Weight")} unit="kg" series={[{ name: t("Weight"), tone: "teal", points: weights.map((v) => ({ at: at(v), value: v.weightKg! })) }]} /> : null}
        {sugars.length >= 2 ? <TrendChart title={t("Blood sugar")} unit="mg/dL"
          series={[{ name: t("Blood sugar"), tone: "violet", points: sugars.map((v) => ({ at: at(v), value: v.bloodSugarMgDl!, note: t(SUGAR[v.sugarTiming ?? ""] ?? "") })) }]}
          references={adult ? [{ value: 126, label: t("126 fasting") }, { value: 200, label: "200" }] : []} /> : null}
      </div>
    </Card>
  );
}

// ---------- conditions across the clinic ----------

export function ConditionsOverview() {
  const t = useT();
  const summary = useApi<ConditionCount[]>(`${GENERAL}/conditions`);
  const [selected, setSelected] = useState<string | null>(null);
  const patients = useApi<ConditionPatient[]>(selected ? `${GENERAL}/conditions/patients?name=${encodeURIComponent(selected)}` : null);
  return (
    <Card title={t("Conditions in your clinic")} icon={<ListChecks />} tone="blue"
      description={t("How many patients have each condition on their active list. Choose one to see those patients, least recently measured first.")}>
      <QueryState error={summary.error} isPending={summary.isPending} label={t("conditions")} />
      {summary.data && summary.data.length === 0 ? <p className="text-sm text-text-muted">{t("No conditions recorded yet. Add them from a patient's Vitals & certificates page.")}</p> : null}
      <div role="group" aria-label={t("Conditions")} className="flex flex-wrap gap-2">
        {(summary.data ?? []).map((c) => {
          const on = selected === c.name;
          return (
            <button key={c.name} type="button" aria-pressed={on} onClick={() => setSelected(on ? null : c.name)}
              className={`inline-flex items-center gap-2 rounded-full border px-3 py-1.5 text-sm font-medium ${on ? "border-brand-600 bg-brand-600 text-white" : "border-border bg-surface-raised hover:bg-surface-sunken"}`}>
              {c.name}<span className={`rounded-full px-1.5 text-xs tabular-nums ${on ? "bg-white/20" : "bg-surface-sunken text-text-muted"}`}>{c.patients}</span>
            </button>
          );
        })}
      </div>
      {selected ? (
        <div className="mt-4">
          <QueryState error={patients.error} isPending={patients.isPending} label={t("patients")} />
          {patients.data ? (
            <DataTable caption={t("Patients with {name}", { name: selected })} rows={patients.data} rowKey={(p) => p.patientId} empty={t("No patients.")}
              columns={[
                { header: t("Patient"), cell: (p) => <Link className="font-medium text-link hover:underline" to={`/clinic/general/patients/${p.patientId}`}>{p.patientName ?? "—"}<span className="block text-xs font-normal text-text-muted">{p.mrn}{p.since ? ` · ${t("since {when}", { when: p.since })}` : ""}</span></Link> },
                { header: t("Last measured"), cell: (p) => p.lastVitalsAt ? <span className="whitespace-nowrap">{formatDate(p.lastVitalsAt)}</span> : <span className="text-text-muted">{t("Never")}</span> },
                { header: t("BP"), cell: (p) => <Reading value={p.lastSystolic !== null ? `${p.lastSystolic}/${p.lastDiastolic}` : null} /> },
                { header: t("Sugar"), cell: (p) => p.lastSugarMgDl === null ? <Reading value={null} /> : <span><Reading value={p.lastSugarMgDl} /> <span className="text-xs text-text-muted">{t(SUGAR[p.lastSugarTiming ?? ""] ?? "")}</span></span> },
                { header: t("Weight"), cell: (p) => <Reading value={p.lastWeightKg} unit="kg" /> },
              ]} />
          ) : null}
        </div>
      ) : null}
    </Card>
  );
}
