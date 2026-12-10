import { Alert, Badge, Button, Card, TextAreaField, TextField } from "@healthos/ui-kit";
import { useQuery } from "@tanstack/react-query";
import { BadgeCheck, CalendarClock, Camera, Eraser, GraduationCap, PenLine, Save, Trash2, Upload, UserRound, X } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { api, fetchSession, put, type Practitioner } from "../api";
import { shrinkPhoto, SubmitError, uploadImage, useApi, useSubmit } from "../common";
import { useT } from "../i18n";

const API = "/api/clinicos";
export const PROFILES = `${API}/practitioner-profiles`;

export interface PractitionerProfile { practitionerId: string; bio: string | null; qualification: string | null; hasPhoto: boolean; hasSignature: boolean; updatedAt: string | null }

/** The signed-in user (shares the session query the app already made). */
export function useMe() {
  const q = useQuery({ queryKey: ["session"], queryFn: fetchSession, retry: false });
  return q.data?.kind === "authenticated" ? q.data.user : null;
}

/** Profiles of all practitioners, by practitioner id. */
export function usePractitionerProfiles() {
  const q = useApi<PractitionerProfile[]>(PROFILES);
  return new Map((q.data ?? []).map((p) => [p.practitionerId, p]));
}

const initialsOf = (name: string) => name.replace(/^Dr\.?\s+/i, "").split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("");

/** A doctor's photo, or their initials on the brand colour. */
export function DoctorAvatar({ id, name, profile, size = "md", src }: { id: string; name: string; profile?: PractitionerProfile; size?: "sm" | "md" | "lg"; src?: string }) {
  const cls = size === "lg" ? "h-24 w-24 rounded-2xl text-3xl" : size === "sm" ? "h-8 w-8 rounded-full text-xs" : "h-14 w-14 rounded-xl text-lg";
  if (profile?.hasPhoto) {
    return <img src={src ?? `${API}/practitioners/${id}/photo?v=${encodeURIComponent(profile.updatedAt ?? "")}`} alt="" className={`${cls} shrink-0 object-cover ring-2 ring-white shadow`} />;
  }
  return <span className={`${cls} flex shrink-0 items-center justify-center bg-gradient-to-br from-brand-600 to-accent-500 font-semibold text-white shadow`} aria-hidden="true">{initialsOf(name)}</span>;
}

/** The clinic's doctors as cards with photo, qualifications and introduction. */
export function DoctorCards({ list, canManage, onHours, onEdit }: {
  list: Practitioner[]; canManage: boolean; onHours: (p: Practitioner) => void; onEdit: (p: Practitioner) => void;
}) {
  const t = useT();
  const profiles = usePractitionerProfiles();
  const me = useMe();
  if (list.length === 0) return null;
  return (
    <ul className="grid gap-4 sm:grid-cols-2">
      {list.map((p) => {
        const profile = profiles.get(p.id);
        const self = me?.userId === p.userId;
        return (
          <li key={p.id} className="relative flex flex-col overflow-hidden rounded-2xl border border-border bg-surface-raised shadow-[var(--shadow-card)]">
            <div className="h-14 bg-gradient-to-r from-brand-600/90 to-accent-500/80" aria-hidden="true" />
            <div className="-mt-8 flex items-end gap-3 px-4">
              <DoctorAvatar id={p.id} name={p.displayName} profile={profile} />
              <div className="min-w-0 pb-0.5">
                <p className="truncate font-semibold">{p.displayName}{self ? <span className="ml-1.5 text-xs font-normal text-text-muted">({t("you")})</span> : null}</p>
                <p className="truncate text-sm text-text-muted">{p.specialty}</p>
              </div>
              <span className="ml-auto pb-1"><Badge tone={p.active ? "success" : "neutral"}>{p.active ? t("active") : t("inactive")}</Badge></span>
            </div>
            <div className="flex-1 space-y-2 px-4 pt-3 text-sm">
              {profile?.qualification ? <p className="flex items-start gap-1.5"><GraduationCap className="mt-0.5 h-4 w-4 shrink-0 text-text-muted" aria-hidden="true" />{profile.qualification}</p> : null}
              {p.registrationNumber ? <p className="flex items-start gap-1.5 text-text-muted"><BadgeCheck className="mt-0.5 h-4 w-4 shrink-0" aria-hidden="true" />{t("Reg. no.")} {p.registrationNumber}</p> : null}
              {profile?.bio ? <p className="line-clamp-3 text-text-muted">{profile.bio}</p> : <p className="text-text-muted italic">{t("No introduction yet.")}</p>}
              {profile?.hasSignature ? <p className="flex items-center gap-1.5 text-xs text-success-text"><PenLine className="h-3.5 w-3.5" aria-hidden="true" />{t("Signature on file for printed documents")}</p> : null}
            </div>
            <div className="mt-3 flex flex-wrap gap-2 border-t border-border px-4 py-3">
              <Button variant="secondary" icon={<CalendarClock />} onClick={() => onHours(p)}>{t("Working hours")}</Button>
              {canManage || self ? <Button variant="ghost" icon={<UserRound />} onClick={() => onEdit(p)}>{t("Profile")}</Button> : null}
            </div>
          </li>
        );
      })}
    </ul>
  );
}

/** Edits a doctor's photo, introduction and qualifications; the doctor alone adds their own signature. */
export function ProfileEditor({ practitioner, onClose }: { practitioner: Practitioner; onClose: () => void }) {
  const t = useT();
  const profiles = usePractitionerProfiles();
  const me = useMe();
  const profile = profiles.get(practitioner.id);
  const self = me?.userId === practitioner.userId;
  const [bio, setBio] = useState(profile?.bio ?? "");
  const [qualification, setQualification] = useState(profile?.qualification ?? "");
  useEffect(() => { setBio(profile?.bio ?? ""); setQualification(profile?.qualification ?? ""); }, [profile?.bio, profile?.qualification]);
  const s = useSubmit([PROFILES], t("Profile saved"));
  const photo = useSubmit([PROFILES], t("Photo saved"));
  const base = `${API}/practitioners/${practitioner.id}`;

  return (
    <Card title={t("Profile of {name}", { name: practitioner.displayName })} icon={<UserRound />} tone="teal"
      description={t("Shown to patients on the online booking page and to colleagues in the calendar.")}
      actions={<button type="button" className="rounded-lg p-1.5 text-text-muted hover:bg-surface-sunken" aria-label={t("Close")} onClick={onClose}><X className="h-4 w-4" /></button>}>
      <div className="space-y-5">
        <div className="flex items-center gap-4">
          <DoctorAvatar id={practitioner.id} name={practitioner.displayName} profile={profile} size="lg" />
          <div className="space-y-2 text-sm">
            <label className="inline-flex cursor-pointer items-center gap-1.5 font-medium text-link hover:underline">
              <Camera className="h-4 w-4" aria-hidden="true" />{profile?.hasPhoto ? t("Change photo") : t("Add photo")}
              <input type="file" accept="image/jpeg,image/png" className="sr-only" disabled={photo.busy}
                onChange={(e) => {
                  const file = e.target.files?.[0];
                  e.target.value = "";
                  if (file) void (async () => { const img = await shrinkPhoto(file, 640); await photo.run(null, () => uploadImage(`${base}/photo`, img)); })();
                }} />
            </label>
            {profile?.hasPhoto ? (
              <button type="button" className="flex items-center gap-1.5 text-text-muted hover:underline" disabled={photo.busy}
                onClick={() => void photo.run(null, () => api(`${base}/photo`, { method: "DELETE" }))}><Trash2 className="h-4 w-4" aria-hidden="true" />{t("Remove photo")}</button>
            ) : null}
            <p className="text-xs text-text-muted">{t("A friendly, well-lit head-and-shoulders photo works best.")}</p>
          </div>
        </div>
        <SubmitError error={photo.error} />

        <form className="space-y-3" onSubmit={(e) => void s.run(e, () => put(`${base}/profile`, { bio: bio || null, qualification: qualification || null }))}>
          <TextField label={t("Qualifications")} value={qualification} onChange={(e) => setQualification(e.target.value)} maxLength={200} placeholder="BDS, MDS (Orthodontics)" />
          <TextAreaField label={t("Introduction for patients")} value={bio} onChange={(e) => setBio(e.target.value)} maxLength={600} rows={4}
            hint={t("{n} of 600 characters. For example: experience, languages spoken, what they treat.", { n: bio.length })} error={s.field("bio")} />
          <SubmitError error={s.error} />
          <Button type="submit" icon={<Save />} disabled={s.busy}>{t("Save profile")}</Button>
        </form>

        <SignatureSection base={base} self={self} hasSignature={!!profile?.hasSignature} version={profile?.updatedAt ?? ""} />
      </div>
    </Card>
  );
}

function SignatureSection({ base, self, hasSignature, version }: { base: string; self: boolean; hasSignature: boolean; version: string }) {
  const t = useT();
  const s = useSubmit([PROFILES], t("Signature saved"));
  const [drawing, setDrawing] = useState(false);
  return (
    <section className="space-y-3 rounded-xl border border-border bg-surface-sunken/50 p-4" aria-label={t("Signature for printed documents")}>
      <h3 className="flex items-center gap-2 font-semibold"><PenLine className="h-4 w-4" aria-hidden="true" />{t("Signature for printed documents")}</h3>
      <p className="text-sm text-text-muted">{t("Printed above the electronic signature statement on prescriptions and visit summaries this doctor signs from now on. Documents already issued do not change.")}</p>
      {hasSignature ? <img src={`${base}/signature?v=${encodeURIComponent(version)}`} alt={t("Current signature")} className="h-16 rounded-lg bg-white p-2 ring-1 ring-border" /> : null}
      {self ? (
        <>
          {drawing ? <SignatureDraw onCancel={() => setDrawing(false)} onSave={(png) => void s.run(null, () => uploadImage(`${base}/signature`, png, "signature.png")).then((ok) => { if (ok) setDrawing(false); })} busy={s.busy} /> : (
            <div className="flex flex-wrap gap-2">
              <Button variant="secondary" icon={<PenLine />} onClick={() => setDrawing(true)}>{hasSignature ? t("Draw again") : t("Draw my signature")}</Button>
              <label className="inline-flex cursor-pointer items-center gap-2 rounded-lg border border-border bg-surface-raised px-4 py-2 text-sm font-medium hover:bg-surface-sunken">
                <Upload className="h-4 w-4" aria-hidden="true" />{t("Upload a scan")}
                <input type="file" accept="image/png,image/jpeg" className="sr-only" disabled={s.busy}
                  onChange={(e) => { const file = e.target.files?.[0]; e.target.value = ""; if (file) void s.run(null, () => uploadImage(`${base}/signature`, file, file.name)); }} />
              </label>
              {hasSignature ? <Button variant="ghost" icon={<Trash2 />} disabled={s.busy} onClick={() => void s.run(null, () => api(`${base}/signature`, { method: "DELETE" }))}>{t("Remove")}</Button> : null}
            </div>
          )}
        </>
      ) : (
        <>
          <Alert tone="info" title={t("Only the doctor can add their own signature.")}>{t("They can do it from this page when signed in.")}</Alert>
          {hasSignature ? <Button variant="ghost" icon={<Trash2 />} disabled={s.busy} onClick={() => void s.run(null, () => api(`${base}/signature`, { method: "DELETE" }))}>{t("Remove signature")}</Button> : null}
        </>
      )}
      <SubmitError error={s.error} />
    </section>
  );
}

/** A small drawing box for the doctor's own signature; saved as a transparent PNG. */
function SignatureDraw({ onSave, onCancel, busy }: { onSave: (png: Blob) => void; onCancel: () => void; busy: boolean }) {
  const t = useT();
  const canvas = useRef<HTMLCanvasElement>(null);
  const down = useRef(false);
  const [inked, setInked] = useState(false);
  useEffect(() => {
    const c = canvas.current;
    const g = c?.getContext?.("2d");
    if (!c || !g) return;
    const ratio = window.devicePixelRatio || 1;
    c.width = c.clientWidth * ratio;
    c.height = c.clientHeight * ratio;
    g.scale(ratio, ratio);
    Object.assign(g, { lineWidth: 2.2, lineCap: "round", lineJoin: "round", strokeStyle: "#0f172a" });
  }, []);
  const at = (e: React.PointerEvent<HTMLCanvasElement>) => { const r = e.currentTarget.getBoundingClientRect(); return [e.clientX - r.left, e.clientY - r.top] as const; };
  return (
    <div className="space-y-2">
      <canvas ref={canvas} role="img" aria-label={t("Signature pad")} className="h-36 w-full touch-none rounded-lg border-2 border-dashed border-border bg-white"
        onPointerDown={(e) => { e.currentTarget.setPointerCapture(e.pointerId); down.current = true; const g = e.currentTarget.getContext("2d"); const [x, y] = at(e); g?.beginPath(); g?.moveTo(x, y); }}
        onPointerMove={(e) => { if (!down.current) return; const g = e.currentTarget.getContext("2d"); const [x, y] = at(e); g?.lineTo(x, y); g?.stroke(); setInked(true); }}
        onPointerUp={() => { down.current = false; }} onPointerLeave={() => { down.current = false; }} />
      <div className="flex gap-2">
        <Button icon={<Save />} disabled={!inked || busy} onClick={() => canvas.current?.toBlob((b) => { if (b) onSave(b); }, "image/png")}>{t("Save signature")}</Button>
        <Button variant="ghost" icon={<Eraser />} disabled={!inked} onClick={() => { const c = canvas.current; c?.getContext?.("2d")?.clearRect(0, 0, c.width, c.height); setInked(false); }}>{t("Clear")}</Button>
        <Button variant="ghost" onClick={onCancel}>{t("Cancel")}</Button>
      </div>
    </div>
  );
}
