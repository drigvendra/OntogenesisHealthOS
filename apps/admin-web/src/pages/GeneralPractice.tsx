import { Alert, Badge, Button, Card, DataTable, PageHeader, SelectField, TextAreaField, TextField } from "@healthos/ui-kit";
import { Activity, AlertTriangle, Download, FileSignature, HeartPulse, Plus, Stethoscope } from "lucide-react";
import { useState, type ReactNode } from "react";
import { Link, useParams } from "react-router";
import { download, loginUrl, post } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { InlineAsk } from "./Prescriptions";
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
export interface GeneralRecord {
  patientId: string; patientName: string; mrn: string; ageYears: number; sex: string; vitals: VitalSigns[]; certificates: Certificate[];
  canRecordVitals: boolean; canSignCertificates: boolean;
}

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
          <Card title={t("Latest readings")} icon={<HeartPulse />} tone="rose"><LatestVitals record={r} /></Card>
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
        description={t("Open a patient's record to record vital signs or issue a medical certificate. Every certificate the clinic signed is listed here.")} />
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
