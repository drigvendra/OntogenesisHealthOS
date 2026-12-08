import { Alert, Badge, Button, Card, TextAreaField, TextField } from "@healthos/ui-kit";
import { GitMerge, Undo2, X } from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { post, type Patient, type PatientSummary } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";

export interface MergedRecord { mergeId: string; patientId: string; mrn: string; name: string; mergedAt: string; reason: string }
interface MergePreview { survivor: PatientSummary; merged: PatientSummary; differences: string[]; mergedRecordCounts: Record<string, number>; problems: string[] }

const API = "/api/clinicos";

/** Shown on a record that was merged into another one: it is read-only and points to the surviving record. */
export function MergedNotice({ patient }: { patient: Patient }) {
  if (!patient.mergedIntoId) return null;
  return (
    <Alert tone="warning" title={`This record was merged into ${patient.mergedIntoMrn ?? "another record"}`}>
      Its history is shown on the surviving record, and nothing new can be added here.{" "}
      <Link className="font-medium text-brand-700 hover:underline" to={`/clinic/patients/${patient.mergedIntoId}`}>Open {patient.mergedIntoMrn}</Link>
    </Alert>
  );
}

/** Records merged into this patient, with undo for members allowed to merge. */
export function MergedRecordsCard({ patient, path, canMerge }: { patient: Patient; path: string; canMerge: boolean }) {
  const records = patient.mergedRecords ?? [];
  const [undoing, setUndoing] = useState<string | null>(null);
  const [reason, setReason] = useState("");
  const s = useSubmit([path], "Merge undone");
  if (records.length === 0 && !canMerge) return null;
  return (
    <Card title="Merged records" icon={<GitMerge />}
      description={records.length ? "Their appointments, visits, bills, allergies and consents appear on this record. Nothing was changed in them." : undefined}
      actions={canMerge && !patient.mergedIntoId ? <MergeButton patient={patient} path={path} /> : undefined}>
      {records.length === 0 ? <p className="text-sm text-text-muted">No records merged into this one.</p> : (
        <ul className="space-y-3">
          {records.map((r) => (
            <li key={r.mergeId} className="text-sm">
              <Link className="font-medium text-brand-700 hover:underline" to={`/clinic/patients/${r.patientId}`}>{r.mrn}</Link> {r.name}
              <span className="block text-xs text-text-muted">Merged {formatDate(r.mergedAt)} · {r.reason}</span>
              {canMerge && undoing !== r.mergeId ? <button type="button" className="mt-1 text-xs text-brand-700 hover:underline" onClick={() => { setUndoing(r.mergeId); setReason(""); }}>Undo merge</button> : null}
              {undoing === r.mergeId ? (
                <form className="mt-2 space-y-2" onSubmit={(e) => void s.run(e, async () => { await post(`${API}/patient-merges/${r.mergeId}/undo`, { reason }); setUndoing(null); })}>
                  <TextField label="Why undo this merge?" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} required />
                  <p className="text-xs text-text-muted">Anything added to this record since the merge stays here.</p>
                  <SubmitError error={s.error} />
                  <div className="flex gap-2">
                    <Button type="submit" variant="danger" icon={<Undo2 />} disabled={s.busy || !reason.trim()}>Undo merge</Button>
                    <Button variant="secondary" onClick={() => setUndoing(null)}>Cancel</Button>
                  </div>
                </form>
              ) : null}
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

function MergeButton({ patient, path }: { patient: Patient; path: string }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button variant="secondary" icon={<GitMerge />} onClick={() => setOpen(true)}>Merge a duplicate</Button>
      {open ? <MergeDialog patient={patient} path={path} onClose={() => setOpen(false)} /> : null}
    </>
  );
}

function MergeDialog({ patient, path, onClose }: { patient: Patient; path: string; onClose: () => void }) {
  const [q, setQ] = useState(`${patient.givenName} ${patient.familyName}`);
  const [chosen, setChosen] = useState<PatientSummary | null>(null);
  const [reason, setReason] = useState("");
  const results = useApi<PatientSummary[]>(!chosen && q.trim().length >= 2 ? `${API}/patients?q=${encodeURIComponent(q.trim())}` : null);
  const preview = useApi<MergePreview>(chosen ? `${API}/patients/${patient.id}/merge-preview?mergedId=${chosen.id}` : null);
  const s = useSubmit([path], "Records merged");
  const p = preview.data;
  const candidates = (results.data ?? []).filter((r) => r.id !== patient.id);
  return (
    <div role="dialog" aria-modal="true" aria-label="Merge a duplicate record" className="fixed inset-0 z-50 flex items-start justify-center overflow-y-auto bg-black/40 p-4">
      <div className="mt-10 w-full max-w-2xl rounded-xl bg-surface-raised p-5 shadow-xl">
        <div className="mb-4 flex items-start justify-between gap-3">
          <div>
            <h2 className="text-lg font-semibold">Merge a duplicate into {patient.mrn}</h2>
            <p className="text-sm text-text-muted">{patient.givenName} {patient.familyName} stays the patient's record. The duplicate is linked to it; nothing in either record is changed or deleted, and the merge can be undone.</p>
          </div>
          <Button variant="secondary" icon={<X />} aria-label="Close" onClick={onClose} />
        </div>
        {!chosen ? (
          <div>
            <TextField label="Find the duplicate" value={q} onChange={(e) => setQ(e.target.value)} hint="Name, MRN or date of birth (YYYY-MM-DD)" autoFocus />
            <ul className="mt-2 divide-y divide-border rounded-lg border border-border" aria-label="Possible duplicates">
              {candidates.map((r) => (
                <li key={r.id}><button type="button" className="w-full px-3 py-2 text-left text-sm hover:bg-surface-sunken" onClick={() => setChosen(r)}>
                  {r.givenName} {r.familyName} <span className="text-text-muted">· {r.mrn} · born {r.dateOfBirth} · {r.sex}</span></button></li>
              ))}
              {results.data && candidates.length === 0 ? <li className="px-3 py-2 text-sm text-text-muted">No other records found.</li> : null}
            </ul>
          </div>
        ) : (
          <div className="space-y-4">
            <QueryState error={preview.error} isPending={preview.isPending} label="comparison" />
            {p ? (
              <>
                <table className="w-full text-sm">
                  <caption className="sr-only">Comparison</caption>
                  <thead><tr className="text-left text-text-muted"><th className="py-1 font-medium">Detail</th><th className="py-1 font-medium">Keeps ({p.survivor.mrn})</th><th className="py-1 font-medium">Duplicate ({p.merged.mrn})</th></tr></thead>
                  <tbody>
                    {([["Given name", "givenName", "given name"], ["Family name", "familyName", "family name"], ["Date of birth", "dateOfBirth", "date of birth"], ["Sex", "sex", "sex"]] as const).map(([label, key, diff]) => (
                      <tr key={key} className={p.differences.includes(diff) ? "bg-warning-50" : ""}>
                        <th scope="row" className="py-1 text-left font-normal">{label}</th><td>{p.survivor[key]}</td><td>{p.merged[key]}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
                {p.differences.length ? <p className="text-sm">Different: {p.differences.join(", ")}. The surviving record's details are kept; correct them afterwards if needed.</p> : null}
                <div className="flex flex-wrap gap-2 text-sm" aria-label="Records on the duplicate">
                  {Object.entries(p.mergedRecordCounts).map(([k, n]) => <Badge key={k} tone={n ? "info" : "neutral"}>{n} {k}</Badge>)}
                </div>
                {p.problems.length ? <Alert tone="danger" title="These records cannot be merged yet"><ul className="list-disc pl-5">{p.problems.map((x) => <li key={x}>{x}</li>)}</ul></Alert> : null}
                <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => { await post(`${API}/patients/${patient.id}/merge`, { mergedId: chosen.id, reason }); onClose(); })}>
                  <TextAreaField label="Reason for the merge" value={reason} onChange={(e) => setReason(e.target.value)} rows={2} maxLength={500} required />
                  <SubmitError error={s.error} />
                  <div className="flex gap-2">
                    <Button type="submit" icon={<GitMerge />} disabled={s.busy || !reason.trim() || p.problems.length > 0}>Merge {p.merged.mrn} into {p.survivor.mrn}</Button>
                    <Button variant="secondary" onClick={() => setChosen(null)}>Choose another</Button>
                  </div>
                </form>
              </>
            ) : null}
          </div>
        )}
      </div>
    </div>
  );
}
