import { Alert, Button, Illustration, LogoMark, TextField } from "@healthos/ui-kit";
import { useQuery } from "@tanstack/react-query";
import { CalendarCheck, Clock, MapPin, Phone, Stethoscope } from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { ApiError, api, post } from "../api";
import { currentLocale, LanguageSwitcher, useT } from "../i18n";

interface Practitioner { id: string; name: string; specialty: string }
interface SlotDay { day: string; practitionerId: string; slots: string[] }
interface BookingPage { clinicName: string; address: string | null; phone: string | null; hasLogo: boolean; timeZone: string; slotMinutes: number; practitioners: Practitioner[]; days: SlotDay[] }
interface Receipt { reference: string; startsAt: string; practitionerName: string }

/**
 * The clinic's public online booking page (no sign-in): pick a practitioner, a day and a free time, leave a name and mobile
 * number; the clinic confirms by phone. Times are shown in the clinic's time zone.
 */
export function PublicBookingPage({ code }: { code: string }) {
  const t = useT();
  const base = `/api/public/clinics/${encodeURIComponent(code)}/booking`;
  const page = useQuery({ queryKey: [base], queryFn: () => api<BookingPage>(base), retry: false });
  const p = page.data;
  const [practitioner, setPractitioner] = useState<string | null>(null);
  const [day, setDay] = useState<string | null>(null);
  const [slot, setSlot] = useState<string | null>(null);
  const [form, setForm] = useState({ name: "", phone: "", reason: "", consent: false, website: "" });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [receipt, setReceipt] = useState<Receipt | null>(null);

  const fmtDay = (d: string) => {
    const [y, m, dd] = d.split("-").map(Number);
    return new Date(y!, m! - 1, dd!).toLocaleDateString(currentLocale(), { weekday: "short", day: "numeric", month: "short" });
  };
  const fmtWhen = (iso: string) => new Date(iso).toLocaleDateString(currentLocale(), { weekday: "short", day: "numeric", month: "short", timeZone: p?.timeZone });
  const fmtTime = (iso: string) => new Date(iso).toLocaleTimeString(currentLocale(), { hour: "numeric", minute: "2-digit", timeZone: p?.timeZone });
  const chosen = practitioner ?? p?.practitioners[0]?.id ?? null;
  const days = useMemo(() => (p?.days ?? []).filter((d) => d.practitionerId === chosen), [p, chosen]);
  const chosenDay = days.find((d) => d.day === day) ?? days[0];

  if (page.isPending) return <Shell><p role="status" className="text-center text-text-muted">{t("Loading…")}</p></Shell>;
  if (page.error || !p) {
    return (
      <Shell>
        <div className="flex flex-col items-center text-center">
          <Illustration name="calendar" className="h-32 w-44" />
          <h1 className="mt-2 text-xl font-semibold">{t("Online booking is not available")}</h1>
          <p className="mt-1 text-text-muted">{t("Please call the clinic to book an appointment.")}</p>
        </div>
      </Shell>
    );
  }

  if (receipt) {
    return (
      <Shell>
        <div className="flex flex-col items-center text-center">
          <Illustration name="done" className="h-28 w-40" />
          <h1 className="mt-2 text-2xl font-semibold">{t("Request sent")}</h1>
          <p className="mt-2 text-text-muted">{t("{clinic} will call you to confirm your appointment.", { clinic: p.clinicName })}</p>
          <div className="mt-5 w-full rounded-xl border border-border bg-surface-raised p-4 text-left text-sm">
            <p><span className="text-text-muted">{t("Reference")}</span> <strong className="font-mono">{receipt.reference}</strong></p>
            <p className="mt-1"><span className="text-text-muted">{t("Requested time")}</span> <strong>{fmtWhen(receipt.startsAt)} · {fmtTime(receipt.startsAt)}</strong></p>
            <p className="mt-1"><span className="text-text-muted">{t("With")}</span> <strong>{receipt.practitionerName}</strong></p>
          </div>
          <p className="mt-4 text-xs text-text-muted">{t("Your appointment is booked only when the clinic confirms it.")}</p>
        </div>
      </Shell>
    );
  }

  return (
    <Shell>
      <header className="mb-6 flex items-start gap-4">
        <span className="flex h-14 w-14 shrink-0 items-center justify-center rounded-2xl bg-brand-600 text-lg font-bold text-white" aria-hidden="true">
          {p.clinicName.split(/\s+/).slice(0, 2).map((w) => w[0]).join("")}
        </span>
        <div>
          <h1 className="text-2xl font-semibold tracking-tight">{p.clinicName}</h1>
          <p className="mt-1 flex flex-wrap gap-x-4 gap-y-1 text-sm text-text-muted">
            {p.address ? <span className="inline-flex items-center gap-1"><MapPin className="h-3.5 w-3.5" aria-hidden="true" />{p.address}</span> : null}
            {p.phone ? <a className="inline-flex items-center gap-1 text-link" href={`tel:${p.phone.replace(/\s/g, "")}`}><Phone className="h-3.5 w-3.5" aria-hidden="true" />{p.phone}</a> : null}
          </p>
        </div>
      </header>

      {p.practitioners.length === 0 ? (
        <Alert tone="info" title={t("No free times online right now")}>{t("Please call the clinic to book an appointment.")}</Alert>
      ) : (
        <form className="space-y-6" onSubmit={(e) => {
          e.preventDefault();
          if (!slot || !chosen) { setError(t("Choose a time.")); return; }
          setBusy(true);
          setError(null);
          void post<Receipt>(`${base}/requests`, { practitionerId: chosen, startsAt: slot, name: form.name, phone: form.phone, reason: form.reason || null, consent: form.consent, website: form.website })
            .then(setReceipt)
            .catch((err: unknown) => { setError(err instanceof ApiError ? err.message : t("Something went wrong. Try again.")); void page.refetch(); })
            .finally(() => setBusy(false));
        }}>
          {p.practitioners.length > 1 ? (
            <fieldset>
              <legend className="mb-2 flex items-center gap-2 font-semibold"><Stethoscope className="h-4 w-4 text-link" aria-hidden="true" />{t("Who would you like to see?")}</legend>
              <div className="grid gap-2 sm:grid-cols-2">
                {p.practitioners.map((x) => (
                  <label key={x.id} className={`flex cursor-pointer items-center gap-3 rounded-xl border p-3 ${chosen === x.id ? "border-brand-600 bg-brand-50" : "border-border bg-surface-raised"}`}>
                    <input type="radio" name="practitioner" className="accent-brand-600" checked={chosen === x.id} onChange={() => { setPractitioner(x.id); setDay(null); setSlot(null); }} />
                    <span><span className="block font-medium">{x.name}</span><span className="text-xs text-text-muted">{x.specialty}</span></span>
                  </label>
                ))}
              </div>
            </fieldset>
          ) : null}

          <fieldset>
            <legend className="mb-2 flex items-center gap-2 font-semibold"><CalendarCheck className="h-4 w-4 text-link" aria-hidden="true" />{t("Choose a day")}</legend>
            {days.length === 0 ? <p className="text-sm text-text-muted">{t("No free times in the coming days. Please call the clinic.")}</p> : (
              <div className="flex gap-2 overflow-x-auto pb-1">
                {days.map((d) => (
                  <button key={d.day} type="button" aria-pressed={chosenDay?.day === d.day} onClick={() => { setDay(d.day); setSlot(null); }}
                    className={`shrink-0 rounded-xl border px-3 py-2 text-sm font-medium ${chosenDay?.day === d.day ? "border-brand-600 bg-brand-600 text-white" : "border-border bg-surface-raised"}`}>
                    {fmtDay(d.day)}<span className="block text-[11px] font-normal opacity-80">{t("{n} free", { n: d.slots.length })}</span>
                  </button>
                ))}
              </div>
            )}
          </fieldset>

          {chosenDay ? (
            <fieldset>
              <legend className="mb-2 flex items-center gap-2 font-semibold"><Clock className="h-4 w-4 text-link" aria-hidden="true" />{t("Choose a time")}</legend>
              <div className="grid grid-cols-3 gap-2 sm:grid-cols-5">
                {chosenDay.slots.map((s) => (
                  <button key={s} type="button" aria-pressed={slot === s} onClick={() => setSlot(s)}
                    className={`rounded-lg border px-2 py-2 text-sm tabular-nums ${slot === s ? "border-brand-600 bg-brand-600 text-white" : "border-border bg-surface-raised hover:border-brand-600"}`}>
                    {fmtTime(s)}
                  </button>
                ))}
              </div>
            </fieldset>
          ) : null}

          <fieldset className="space-y-3 rounded-xl border border-border bg-surface-raised p-4">
            <legend className="px-1 font-semibold">{t("Your details")}</legend>
            <TextField label={t("Your name")} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} required maxLength={100} autoComplete="name" />
            <TextField label={t("Mobile number")} type="tel" inputMode="tel" value={form.phone} onChange={(e) => setForm({ ...form, phone: e.target.value })} required maxLength={20} autoComplete="tel" placeholder="98765 43210" />
            <TextField label={t("Reason (optional)")} value={form.reason} onChange={(e) => setForm({ ...form, reason: e.target.value })} maxLength={200} placeholder={t("e.g. toothache, check-up")} />
            {/* Honeypot for automated form fillers; hidden from people and assistive technology. */}
            <div className="hidden" aria-hidden="true"><label>Website<input tabIndex={-1} autoComplete="off" value={form.website} onChange={(e) => setForm({ ...form, website: e.target.value })} /></label></div>
            <label className="flex items-start gap-2 text-sm">
              <input type="checkbox" className="mt-1 accent-brand-600" checked={form.consent} onChange={(e) => setForm({ ...form, consent: e.target.checked })} required />
              <span>{t("I agree that {clinic} may contact me on this number about my appointment.", { clinic: p.clinicName })}</span>
            </label>
          </fieldset>

          {error ? <Alert tone="danger" title={error} /> : null}
          <Button type="submit" className="w-full py-3 text-base" disabled={busy || !slot}>
            {slot ? t("Request {time}", { time: `${fmtWhen(slot)} · ${fmtTime(slot)}` }) : t("Choose a time")}
          </Button>
          <p className="text-center text-xs text-text-muted">{t("Your appointment is booked only when the clinic confirms it.")}</p>
        </form>
      )}
    </Shell>
  );
}

function Shell({ children }: { children: ReactNode }) {
  return (
    <div className="min-h-screen bg-surface font-sans text-text">
      <div className="h-1.5 bg-gradient-to-r from-brand-600 to-accent-500" />
      <main className="mx-auto w-full max-w-xl px-4 py-8">
        <div className="mb-6 flex justify-end"><LanguageSwitcher /></div>
        {children}
        <p className="mt-10 flex items-center justify-center gap-2 text-xs text-text-muted"><LogoMark size={16} /> HealthOS</p>
      </main>
    </div>
  );
}
