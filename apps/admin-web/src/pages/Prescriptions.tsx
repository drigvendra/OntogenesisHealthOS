import { WhatsAppButton } from "./Share";
import { Alert, Badge, Button, Card, EmptyState, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { AlertTriangle, FileDown, Pill, Plus, Trash2 } from "lucide-react";
import { useState } from "react";
import { ApiError, download, loginUrl, post, put } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";

export interface Allergy { id: string; substance: string; reaction: string | null; severity: string; status: string; recordedAt: string; recordedByName: string | null; errorReason: string | null }
export interface RxItem { medicine: string; dose: string; frequency: string; timing: string | null; duration: string; quantity: string | null; instructions: string | null }
export interface Prescription {
  id: string; number: string; encounterId: string; patientId: string; status: "draft" | "signed" | "voided"; items: RxItem[]; advice: string | null; updatedAt: string;
  signedAt: string | null; signedByName: string | null; signatureMeaning: string | null; allergiesReviewed: boolean; signatureSha256: string | null; voidedAt: string | null; voidReason: string | null;
}
interface Template { id: string; name: string; items: RxItem[]; advice: string | null }

const API = "/api/clinicos";
const FREQUENCIES = ["1-0-1", "1-0-0", "0-0-1", "1-1-1", "0-1-0", "1-1-1-1", "SOS", "Once a week", "Single dose"];
const TIMINGS = ["After food", "Before food", "With food", "Empty stomach", "At bedtime"];
const DURATIONS = ["1 day", "3 days", "5 days", "7 days", "10 days", "14 days", "1 month"];
const emptyItem: RxItem = { medicine: "", dose: "", frequency: "", timing: null, duration: "", quantity: null, instructions: null };
/** A button that opens a small inline form asking for one value (a reason or a name) before acting. */
export function InlineAsk({ label, field, confirm, busy, onSubmit, variant = "ghost" }: {
  label: string; field: string; confirm: string; busy: boolean; onSubmit: (value: string) => void; variant?: "ghost" | "secondary";
}) {
  const [open, setOpen] = useState(false);
  const [value, setValue] = useState("");
  if (!open) return <Button variant={variant} onClick={() => setOpen(true)}>{label}</Button>;
  return (
    <form className="flex flex-wrap items-end gap-2" onSubmit={(e) => { e.preventDefault(); onSubmit(value.trim()); setOpen(false); setValue(""); }}>
      <TextField label={field} value={value} onChange={(e) => setValue(e.target.value)} required maxLength={500} autoFocus />
      <Button type="submit" variant="secondary" disabled={busy || !value.trim()}>{confirm}</Button>
      <Button variant="ghost" onClick={() => setOpen(false)}>Cancel</Button>
    </form>
  );
}

const severityTone = (s: string) => (s === "severe" ? "danger" : s === "moderate" ? "warning" : "neutral");

/** Active allergies, shown wherever a clinician works; recording needs clinicos.notes.write. */
export function AllergyCard({ patientId, allergies, invalidate, canEdit }: { patientId: string; allergies: Allergy[]; invalidate: string[]; canEdit: boolean }) {
  const active = allergies.filter((a) => a.status === "active");
  const [substance, setSubstance] = useState("");
  const [reaction, setReaction] = useState("");
  const [severity, setSeverity] = useState("unknown");
  const s = useSubmit(invalidate, "Allergy recorded");
  const err = useSubmit(invalidate, "Marked as entered in error");
  return (
    <Card title="Allergies" icon={<AlertTriangle />} tone="rose">
      {active.length === 0
        ? <p className="text-sm text-text-muted">No allergies recorded. That is not the same as “no known allergies” — ask the patient.</p>
        : (
          <ul className="space-y-2" aria-label="Active allergies">
            {active.map((a) => (
              <li key={a.id} className="flex flex-wrap items-center justify-between gap-2 text-sm">
                <span><Badge tone={severityTone(a.severity)}>{a.severity}</Badge> <strong>{a.substance}</strong>{a.reaction ? ` — ${a.reaction}` : ""}</span>
                {canEdit ? (
                  <InlineAsk label="Entered in error…" field="Reason" confirm="Confirm" busy={err.busy}
                    onSubmit={(reason) => void err.run(null, () => post(`${API}/patients/${patientId}/allergies/${a.id}/entered-in-error`, { reason }))} />
                ) : null}
              </li>
            ))}
          </ul>
        )}
      <SubmitError error={err.error} />
      {canEdit ? (
        <form className="mt-4 grid gap-2 sm:grid-cols-[1fr_1fr_130px_auto] sm:items-end" onSubmit={(e) => void s.run(e, () => post(`${API}/patients/${patientId}/allergies`, { substance, reaction: reaction || null, severity }))
          .then((ok) => { if (ok) { setSubstance(""); setReaction(""); } })}>
          <TextField label="Substance" value={substance} onChange={(e) => setSubstance(e.target.value)} required maxLength={100} placeholder="e.g. Penicillin" />
          <TextField label="Reaction (optional)" value={reaction} onChange={(e) => setReaction(e.target.value)} maxLength={200} />
          <SelectField label="Severity" value={severity} onChange={(e) => setSeverity(e.target.value)}>
            {["unknown", "mild", "moderate", "severe"].map((v) => <option key={v}>{v}</option>)}
          </SelectField>
          <Button type="submit" variant="secondary" icon={<Plus />} disabled={s.busy}>Add</Button>
          <div className="sm:col-span-4"><SubmitError error={s.error} /></div>
        </form>
      ) : null}
    </Card>
  );
}

/** Prescriptions of an encounter: composer with templates, signing by the encounter's practitioner, PDFs and voiding. */
export function PrescriptionSection({ encounterId, open, prescriptions, allergies, canWrite, canSign, isPractitioner, invalidate }: {
  encounterId: string; open: boolean; prescriptions: Prescription[]; allergies: Allergy[]; canWrite: boolean; canSign: boolean; isPractitioner: boolean; invalidate: string[];
}) {
  const draft = prescriptions.find((p) => p.status === "draft");
  const finals = prescriptions.filter((p) => p.status !== "draft");
  return (
    <>
      {canWrite && open ? <Composer key={draft?.id ?? "new"} encounterId={encounterId} draft={draft ?? null} invalidate={invalidate} /> : null}
      {draft && canSign ? (
        isPractitioner
          ? <SignPrescription encounterId={encounterId} allergies={allergies.filter((a) => a.status === "active")} invalidate={invalidate} />
          : <Alert tone="info" title="Waiting for the encounter's practitioner to sign the prescription" />
      ) : null}
      {finals.map((p) => <SignedPrescription key={p.id} encounterId={encounterId} p={p} canVoid={canWrite && isPractitioner && p.status === "signed"} invalidate={invalidate} />)}
    </>
  );
}

function Composer({ encounterId, draft, invalidate }: { encounterId: string; draft: Prescription | null; invalidate: string[] }) {
  const [items, setItems] = useState<RxItem[]>(draft?.items.length ? draft.items : [{ ...emptyItem }]);
  const [advice, setAdvice] = useState(draft?.advice ?? "");
  const templates = useApi<Template[]>(`${API}/prescription-templates`);
  const s = useSubmit(invalidate, "Prescription saved");
  const tpl = useSubmit([`${API}/prescription-templates`], "Template saved");
  const clean = () => items.filter((i) => i.medicine.trim()).map((i) => ({ ...i, dose: i.dose ?? "", frequency: i.frequency ?? "", duration: i.duration ?? "" }));
  return (
    <Card title={draft ? `Prescription ${draft.number} (draft)` : "Prescription"} icon={<Pill />} tone="rose" actions={<Badge tone="warning">Draft · not signed</Badge>}
      description="Written by the clinician. HealthOS does not suggest medicines or check interactions.">
      {templates.data && templates.data.length > 0 ? (
        <div className="mb-4 max-w-sm">
          <SelectField label="Add from a template" value="" hint="Adds its medicines to those already entered; you can change or remove any of them." onChange={(e) => {
            const t = templates.data?.find((x) => x.id === e.target.value);
            if (t) {
              const kept = items.filter((i) => i.medicine.trim());
              const names = new Set(kept.map((i) => i.medicine.trim().toLowerCase()));
              const added = t.items.filter((i) => !names.has(i.medicine.trim().toLowerCase())).map((i) => ({ ...i }));
              setItems([...kept, ...added].slice(0, 20));
              if (t.advice) setAdvice(advice.trim() ? `${advice.trim()}\n${t.advice}` : t.advice);
            }
          }}>
            <option value="">Choose…</option>
            {templates.data.map((t) => <option key={t.id} value={t.id}>{t.name}</option>)}
          </SelectField>
        </div>
      ) : null}
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => put(`${API}/encounters/${encounterId}/prescription`, { items: clean(), advice: advice || null }))}>
        <MedicineRows items={items} setItems={setItems} />
        <TextField label="Advice (optional)" value={advice} onChange={(e) => setAdvice(e.target.value)} maxLength={2000} />
        <SubmitError error={s.error} />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={s.busy}>Save prescription</Button>
          {clean().length > 0 ? (
            <InlineAsk label="Save as template…" field="Template name (e.g. Post-extraction care)" confirm="Save template" busy={tpl.busy}
              onSubmit={(name) => void tpl.run(null, () => post(`${API}/prescription-templates`, { name, items: clean(), advice: advice || null }))} />
          ) : null}
        </div>
        <SubmitError error={tpl.error} />
      </form>
    </Card>
  );
}

/** The medicine rows of a prescription or template: medicine with strength, dose, frequency, timing, duration, quantity and instructions. */
function MedicineRows({ items, setItems }: { items: RxItem[]; setItems: (items: RxItem[]) => void }) {
  const set = (i: number, k: keyof RxItem, v: string) => setItems(items.map((it, n) => (n === i ? { ...it, [k]: v || null } : it)));
  return (
    <>
      <datalist id="rx-frequencies">{FREQUENCIES.map((f) => <option key={f} value={f} />)}</datalist>
      <datalist id="rx-durations">{DURATIONS.map((f) => <option key={f} value={f} />)}</datalist>
      <ol className="space-y-3">
        {items.map((it, i) => (
          <li key={i} className="rounded-lg border border-border p-3">
            <div className="grid gap-2 md:grid-cols-[2fr_1fr_1fr_1fr_1fr_80px_auto] md:items-end">
              <TextField label={`Medicine ${i + 1} with strength`} value={it.medicine} onChange={(e) => set(i, "medicine", e.target.value)} placeholder="e.g. Amoxicillin 500 mg capsule" maxLength={200} />
              <TextField label="Dose" value={it.dose} onChange={(e) => set(i, "dose", e.target.value)} placeholder="1 tablet" maxLength={60} />
              <TextField label="Frequency" list="rx-frequencies" value={it.frequency} onChange={(e) => set(i, "frequency", e.target.value)} placeholder="1-0-1" maxLength={40} />
              <SelectField label="When" value={it.timing ?? ""} onChange={(e) => set(i, "timing", e.target.value)}>
                <option value="">—</option>
                {TIMINGS.map((t) => <option key={t}>{t}</option>)}
              </SelectField>
              <TextField label="Duration" list="rx-durations" value={it.duration} onChange={(e) => set(i, "duration", e.target.value)} placeholder="5 days" maxLength={40} />
              <TextField label="Qty" value={it.quantity ?? ""} onChange={(e) => set(i, "quantity", e.target.value)} maxLength={40} />
              <Button variant="ghost" icon={<Trash2 />} aria-label={`Remove medicine ${i + 1}`} disabled={items.length === 1} onClick={() => setItems(items.filter((_, n) => n !== i))} />
            </div>
            <div className="mt-2"><TextField label="Instructions (optional)" value={it.instructions ?? ""} onChange={(e) => set(i, "instructions", e.target.value)} maxLength={300} /></div>
          </li>
        ))}
      </ol>
      <Button variant="secondary" icon={<Plus />} disabled={items.length >= 20} onClick={() => setItems([...items, { ...emptyItem }])}>Add medicine</Button>
    </>
  );
}

function SignPrescription({ encounterId, allergies, invalidate }: { encounterId: string; allergies: Allergy[]; invalidate: string[] }) {
  const [meaning, setMeaning] = useState("Prescribed");
  const [reviewed, setReviewed] = useState(false);
  const s = useSubmit(invalidate, "Prescription signed");
  const code = s.error?.body && typeof s.error.body === "object" ? (s.error.body as { code?: string }).code : undefined;
  return (
    <div className="rounded-lg border border-border bg-surface-sunken p-4" role="group" aria-label="Sign prescription">
      <h3 className="font-semibold">Sign the prescription</h3>
      <p className="mt-1 text-sm text-text-muted">Save first. Once signed it cannot be changed; it can only be voided.</p>
      {code === "REAUTH_REQUIRED" ? (
        <div className="mt-3"><Alert tone="warning" title="Sign in again to sign">
          Signing needs a multi-factor sign-in within the last 5 minutes.
          <div className="mt-2"><a className="font-medium text-link underline" href={loginUrl(window.location.pathname, true)}>Sign in again</a></div>
        </Alert></div>
      ) : null}
      <form className="mt-3 space-y-3" onSubmit={(e) => void s.run(e, () => post(`${API}/encounters/${encounterId}/prescription/sign`, { signatureMeaning: meaning, allergiesReviewed: reviewed }))}>
        {allergies.length > 0 ? (
          <label className="flex items-start gap-2 rounded-md border border-danger-600 p-3 text-sm">
            <input type="checkbox" className="mt-1" checked={reviewed} onChange={(e) => setReviewed(e.target.checked)} />
            <span>I have reviewed the patient's allergies: <strong>{allergies.map((a) => a.substance).join(", ")}</strong></span>
          </label>
        ) : null}
        <div className="flex flex-wrap items-end gap-3">
          <div className="min-w-56 flex-1"><TextField label="Meaning of signature" value={meaning} onChange={(e) => setMeaning(e.target.value)} required maxLength={200} /></div>
          <Button type="submit" disabled={s.busy || (allergies.length > 0 && !reviewed)}>Sign</Button>
        </div>
        {code !== "REAUTH_REQUIRED" ? <SubmitError error={s.error} /> : null}
      </form>
    </div>
  );
}

function SignedPrescription({ encounterId, p, canVoid, invalidate }: { encounterId: string; p: Prescription; canVoid: boolean; invalidate: string[] }) {
  const v = useSubmit(invalidate, "Prescription voided");
  const [pdfError, setPdfError] = useState<string | null>(null);
  return (
    <Card title={`Prescription ${p.number}`} icon={<Pill />} tone="rose"
      actions={p.status === "voided" ? <Badge tone="danger">Voided</Badge> : <span className="flex items-center gap-2"><Badge tone="success">Signed</Badge><WhatsAppButton patientId={p.patientId} kind="prescription" id={p.id} /></span>}
      description={`Signed by ${p.signedByName ?? "—"} on ${formatDate(p.signedAt)} — “${p.signatureMeaning}”${p.allergiesReviewed ? " · allergies reviewed" : ""}${p.voidReason ? ` · voided: ${p.voidReason}` : ""}`}>
      <table className="w-full text-sm">
        <caption className="sr-only">Medicines</caption>
        <thead><tr className="border-b border-border text-left text-text-muted"><th className="py-1 font-medium">Medicine</th><th className="py-1 font-medium">Dose</th><th className="py-1 font-medium">Frequency</th><th className="py-1 font-medium">When</th><th className="py-1 font-medium">Duration</th></tr></thead>
        <tbody>
          {p.items.map((i, n) => (
            <tr key={n} className="border-b border-border">
              <td className="py-1"><span className={p.status === "voided" ? "line-through" : ""}>{i.medicine}</span>{i.instructions ? <span className="block text-xs text-text-muted">{i.instructions}</span> : null}</td>
              <td className="py-1">{i.dose}</td><td className="py-1">{i.frequency}</td><td className="py-1">{i.timing ?? "—"}</td><td className="py-1">{i.duration}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {p.advice ? <p className="mt-2 text-sm"><span className="font-medium">Advice:</span> {p.advice}</p> : null}
      <div className="mt-3 flex flex-wrap gap-2">
        <Button variant="secondary" icon={<FileDown />} onClick={() => void download(`${API}/encounters/${encounterId}/prescriptions/${p.id}/pdf`, `${p.number}.pdf`)
          .then(() => setPdfError(null)).catch((e: unknown) => setPdfError(e instanceof ApiError ? e.message : "The PDF could not be produced."))}>Download PDF</Button>
        {canVoid ? (
          <InlineAsk label="Void…" field="Reason it is void" confirm="Void prescription" busy={v.busy}
            onSubmit={(reason) => void v.run(null, () => post(`${API}/encounters/${encounterId}/prescriptions/${p.id}/void`, { reason }))} />
        ) : null}
      </div>
      {pdfError ? <div className="mt-2"><Alert tone="warning" title={pdfError} /></div> : null}
      <SubmitError error={v.error} />
    </Card>
  );
}

// ---------- the clinic's prescription templates ----------

/**
 * Prescription templates: starting points the clinic's doctors write themselves (HealthOS ships none and suggests no
 * medicine or dose). Using one fills the prescription composer; the doctor still reviews and signs every prescription.
 */
export function PrescriptionTemplatesPage() {
  const templates = useApi<Template[]>(`${API}/prescription-templates`);
  const [creating, setCreating] = useState(false);
  return (
    <div className="space-y-6">
      <PageHeader icon={<Pill />} tone="rose" title="Prescription templates"
        description="Your clinic's own starting points for common prescriptions. In a visit, choose “Add from a template”: the medicines are added for the doctor to check, change and sign. HealthOS does not suggest medicines or doses." />
      {creating ? <NewTemplate onDone={() => setCreating(false)} /> : <Button icon={<Plus />} onClick={() => setCreating(true)}>New template</Button>}
      <QueryState error={templates.error} isPending={templates.isPending} label="templates" />
      {templates.data && templates.data.length === 0
        ? <EmptyState icon={<Pill />} title="No templates yet" description="Create one here, or write a prescription in a visit and choose “Save as template…”." /> : null}
      <div className="grid gap-4 lg:grid-cols-2">
        {(templates.data ?? []).map((t) => <TemplateCard key={t.id} template={t} />)}
      </div>
    </div>
  );
}

function TemplateCard({ template: t }: { template: Template }) {
  const s = useSubmit([`${API}/prescription-templates`], "Template retired");
  return (
    <Card title={t.name} icon={<Pill />} tone="rose"
      actions={<InlineAsk label="Retire…" field="Type the template name to retire it" confirm="Retire" busy={s.busy}
        onSubmit={(name) => { if (name.trim().toLowerCase() === t.name.trim().toLowerCase()) void s.run(null, () => post(`${API}/prescription-templates/${t.id}/retire`, {})); }} />}>
      <ol className="list-decimal space-y-1 pl-5 text-sm">
        {t.items.map((i, n) => (
          <li key={n}><span className="font-medium">{i.medicine}</span> · {[i.dose, i.frequency, i.timing, i.duration].filter(Boolean).join(" · ")}{i.instructions ? <span className="text-text-muted"> · {i.instructions}</span> : null}</li>
        ))}
      </ol>
      {t.advice ? <p className="mt-2 text-sm text-text-muted">{t.advice}</p> : null}
      <SubmitError error={s.error} />
    </Card>
  );
}

function NewTemplate({ onDone }: { onDone: () => void }) {
  const [name, setName] = useState("");
  const [items, setItems] = useState<RxItem[]>([{ ...emptyItem }]);
  const [advice, setAdvice] = useState("");
  const s = useSubmit([`${API}/prescription-templates`], "Template saved");
  const clean = () => items.filter((i) => i.medicine.trim()).map((i) => ({ ...i, dose: i.dose ?? "", frequency: i.frequency ?? "", duration: i.duration ?? "" }));
  return (
    <Card title="New template" icon={<Plus />} tone="rose">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => {
        await post(`${API}/prescription-templates`, { name: name.trim(), items: clean(), advice: advice.trim() || null });
        onDone();
      })}>
        <div className="max-w-md"><TextField label="Template name (e.g. Fever, adult)" value={name} onChange={(e) => setName(e.target.value)} required maxLength={100} /></div>
        <MedicineRows items={items} setItems={setItems} />
        <TextField label="Advice (optional)" value={advice} onChange={(e) => setAdvice(e.target.value)} maxLength={2000} />
        <SubmitError error={s.error} />
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={s.busy || !name.trim() || clean().length === 0}>Save template</Button>
          <Button variant="ghost" onClick={onDone}>Cancel</Button>
        </div>
      </form>
    </Card>
  );
}
