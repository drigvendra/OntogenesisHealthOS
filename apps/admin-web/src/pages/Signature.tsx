import { Alert, Button, SelectField, TextField } from "@healthos/ui-kit";
import { Eraser, PenLine, ShieldCheck, X } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { post } from "../api";
import { formatDate, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";

export interface SignatureRecord {
  id: string; subjectKind: "consent" | "estimate"; subjectId: string; signerName: string; signerRelation: string; statement: string; imageSha256: string; signedAt: string;
  capturedByName: string | null;
}

/** The patient's signatures, for showing next to the records they were given for. */
export function useSignatures(patientId: string | null) {
  return useApi<SignatureRecord[]>(patientId ? `/api/clinicos/patients/${patientId}/signatures` : null);
}

/** "Signed" badge for a record, with the signer, time and a link to see the signature. */
export function SignedMark({ patientId, sig }: { patientId: string; sig: SignatureRecord }) {
  const t = useT();
  const [show, setShow] = useState(false);
  return (
    <span className="inline-flex flex-col gap-1">
      <button type="button" className="inline-flex items-center gap-1.5 text-xs font-medium text-success-text hover:underline" onClick={() => setShow((s) => !s)} aria-expanded={show}>
        <ShieldCheck className="h-3.5 w-3.5" aria-hidden="true" />{t("Signed by {name}", { name: sig.signerName })}
      </button>
      {show ? (
        <span className="block rounded-lg border border-border bg-white p-2">
          <img src={`/api/clinicos/patients/${patientId}/signatures/${sig.id}/image`} alt={t("Signature of {name}", { name: sig.signerName })} className="h-24 w-auto" />
          <span className="mt-1 block text-[11px] text-slate-600">{formatDate(sig.signedAt)} · {sig.signerRelation} · {t("witnessed by {name}", { name: sig.capturedByName ?? "—" })}</span>
        </span>
      ) : null}
    </span>
  );
}

/**
 * Hand the tablet to the patient: full screen, the statement in large type, the signer's name and relation, and a pad for a
 * finger or stylus. Saves a PNG of the signature with the statement; the record it belongs to is never changed.
 */
export function SignButton({ patientId, subjectKind, subjectId, statement, defaultSigner, invalidate, label }: {
  patientId: string; subjectKind: "consent" | "estimate"; subjectId: string; statement: string; defaultSigner: string; invalidate: string[]; label?: string;
}) {
  const t = useT();
  const [open, setOpen] = useState(false);
  return (
    <>
      <Button variant="secondary" icon={<PenLine />} onClick={() => setOpen(true)}>{label ?? t("Sign on screen")}</Button>
      {open ? <SignaturePad patientId={patientId} subjectKind={subjectKind} subjectId={subjectId} statement={statement} defaultSigner={defaultSigner}
        invalidate={invalidate} onClose={() => setOpen(false)} /> : null}
    </>
  );
}

function SignaturePad({ patientId, subjectKind, subjectId, statement, defaultSigner, invalidate, onClose }: {
  patientId: string; subjectKind: "consent" | "estimate"; subjectId: string; statement: string; defaultSigner: string; invalidate: string[]; onClose: () => void;
}) {
  const t = useT();
  const canvas = useRef<HTMLCanvasElement>(null);
  const drawing = useRef(false);
  const [inked, setInked] = useState(false);
  const [signer, setSigner] = useState(defaultSigner);
  const [relation, setRelation] = useState("patient");
  const s = useSubmit([...invalidate, `/api/clinicos/patients/${patientId}/signatures`], t("Signature saved"));

  useEffect(() => {
    const c = canvas.current;
    const ctx = c?.getContext?.("2d");
    if (!c || !ctx) return;
    const ratio = window.devicePixelRatio || 1;
    c.width = c.clientWidth * ratio;
    c.height = c.clientHeight * ratio;
    ctx.scale(ratio, ratio);
    ctx.lineWidth = 2.5;
    ctx.lineCap = "round";
    ctx.lineJoin = "round";
    ctx.strokeStyle = "#111827";
  }, []);

  const point = (e: React.PointerEvent<HTMLCanvasElement>) => {
    const r = e.currentTarget.getBoundingClientRect();
    return { x: e.clientX - r.left, y: e.clientY - r.top };
  };
  const clear = () => {
    const c = canvas.current;
    c?.getContext?.("2d")?.clearRect(0, 0, c.width, c.height);
    setInked(false);
  };
  const save = () => {
    const c = canvas.current;
    if (!c) return;
    const png = c.toDataURL("image/png").replace(/^data:image\/png;base64,/, "");
    void s.run(null, () => post(`/api/clinicos/patients/${patientId}/signatures`, { subjectKind, subjectId, signerName: signer, signerRelation: relation, statement, pngBase64: png }))
      .then((ok) => { if (ok) onClose(); });
  };

  return (
    <div role="dialog" aria-modal="true" aria-label={t("Sign on screen")} className="fixed inset-0 z-50 flex flex-col bg-white text-slate-900">
      <div className="flex items-center justify-between border-b border-slate-200 px-5 py-3">
        <p className="font-semibold">{t("Please read and sign")}</p>
        <button type="button" className="rounded-lg p-2 hover:bg-slate-100" aria-label={t("Close")} onClick={onClose}><X className="h-5 w-5" /></button>
      </div>
      <div className="mx-auto flex w-full max-w-3xl flex-1 flex-col gap-4 overflow-y-auto p-5">
        <p className="rounded-xl bg-slate-50 p-4 text-lg leading-relaxed">{statement}</p>
        <div className="grid gap-3 sm:grid-cols-2">
          <TextField label={t("Name of the person signing")} value={signer} onChange={(e) => setSigner(e.target.value)} maxLength={100} required />
          <SelectField label={t("Signing as")} value={relation} onChange={(e) => setRelation(e.target.value)}>
            <option value="patient">{t("The patient")}</option><option value="parent">{t("Parent")}</option><option value="guardian">{t("Guardian")}</option><option value="other">{t("Other")}</option>
          </SelectField>
        </div>
        <div>
          <p className="mb-1 text-sm font-medium">{t("Sign in the box with your finger or a stylus")}</p>
          <canvas ref={canvas} aria-label={t("Signature pad")} role="img"
            className="h-56 w-full touch-none rounded-xl border-2 border-dashed border-slate-300 bg-white"
            onPointerDown={(e) => { e.currentTarget.setPointerCapture(e.pointerId); drawing.current = true; const { x, y } = point(e); const g = e.currentTarget.getContext("2d"); g?.beginPath(); g?.moveTo(x, y); }}
            onPointerMove={(e) => { if (!drawing.current) return; const { x, y } = point(e); const g = e.currentTarget.getContext("2d"); g?.lineTo(x, y); g?.stroke(); setInked(true); }}
            onPointerUp={() => { drawing.current = false; }} onPointerLeave={() => { drawing.current = false; }} />
        </div>
        <SubmitError error={s.error} />
        {!inked ? <Alert tone="info" title={t("The signature is saved with the statement above, the time and the staff member who handed over the device.")} /> : null}
      </div>
      <div className="flex justify-between gap-3 border-t border-slate-200 px-5 py-3">
        <Button variant="ghost" icon={<Eraser />} onClick={clear} disabled={!inked}>{t("Clear")}</Button>
        <Button icon={<PenLine />} onClick={save} disabled={!inked || s.busy || signer.trim().length < 2}>{t("Save signature")}</Button>
      </div>
    </div>
  );
}
