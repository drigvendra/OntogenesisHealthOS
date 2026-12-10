import { Alert, Badge, Button, Card, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { ArrowLeft, CalendarRange, ChevronLeft, ChevronRight, Clock, Plus, Save, Trash2, X } from "lucide-react";
import { useMemo, useState } from "react";
import { Link } from "react-router";
import { api, ApiError, post, put, type Appointment, type ClinicCapabilities, type PatientSummary } from "../api";
import { QueryState, SubmitError, useApi, useSubmit } from "../common";
import { currentLocale, useT } from "../i18n";
import { DoctorAvatar, usePractitionerProfiles } from "./Practitioners";

export interface Session { weekday: number; starts: string; ends: string }
export interface TimeOff { id: string; startsOn: string; endsOn: string; reason: string | null }
export interface WorkingHours { practitionerId: string; sessions: Session[]; timeOff: TimeOff[] }
interface CalendarPractitioner { id: string; displayName: string; specialty: string; sessions: Session[]; timeOff: TimeOff[] }
export interface CalendarWeek { weekStart: string; timeZone: string; days: string[]; practitioners: CalendarPractitioner[]; appointments: Appointment[] }

const API = "/api/clinicos";
const DAY_NAMES = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];
const FIRST_HOUR = 7;
const LAST_HOUR = 21;
const SLOT = 30; // minutes per grid row
const ROW_PX = 28;

const hhmm = (t: string) => t.slice(0, 5);
const toMinutes = (t: string) => Number(t.slice(0, 2)) * 60 + Number(t.slice(3, 5));
const isoWeekday = (date: string) => ((new Date(`${date}T12:00:00Z`).getUTCDay() + 6) % 7) + 1;
const addDays = (date: string, n: number) => { const d = new Date(`${date}T12:00:00Z`); d.setUTCDate(d.getUTCDate() + n); return d.toISOString().slice(0, 10); };
const statusTone = (s: string) => (s === "completed" ? "success" : s === "checked-in" ? "info" : s === "cancelled" || s === "no-show" ? "neutral" : "warning");

/** Date and minutes-of-day of an instant in the clinic's time zone. */
function zoned(iso: string, timeZone: string): { date: string; minutes: number } {
  const parts = Object.fromEntries(new Intl.DateTimeFormat("en-CA", { timeZone, year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", hourCycle: "h23" })
    .formatToParts(new Date(iso)).map((p) => [p.type, p.value]));
  return { date: `${parts.year}-${parts.month}-${parts.day}`, minutes: Number(parts.hour) * 60 + Number(parts.minute) };
}

/** The instant of a clinic-local date and time (handles any IANA zone, including DST). */
export function clinicInstant(date: string, minutes: number, timeZone: string): string {
  const guess = Date.UTC(Number(date.slice(0, 4)), Number(date.slice(5, 7)) - 1, Number(date.slice(8, 10)), Math.floor(minutes / 60), minutes % 60);
  const local = zoned(new Date(guess).toISOString(), timeZone);
  const asUtc = Date.UTC(Number(local.date.slice(0, 4)), Number(local.date.slice(5, 7)) - 1, Number(local.date.slice(8, 10)), Math.floor(local.minutes / 60), local.minutes % 60);
  return new Date(guess - (asUtc - guess)).toISOString();
}

const timeLabel = (m: number) => `${String(Math.floor(m / 60)).padStart(2, "0")}:${String(m % 60).padStart(2, "0")}`;
const dayTitle = (date: string) => new Date(`${date}T12:00:00Z`).toLocaleDateString(currentLocale(), { weekday: "short", day: "numeric", month: "short", timeZone: "UTC" });

export function CalendarPage() {
  const t = useT();
  const caps = useApi<ClinicCapabilities>(`${API}/me`).data;
  const [anchor, setAnchor] = useState<string | null>(null);
  const [practitionerId, setPractitionerId] = useState("");
  const all = useApi<CalendarWeek>(`${API}/calendar${anchor ? `?week=${anchor}` : ""}`);
  const profiles = usePractitionerProfiles();
  const chosen = practitionerId || all.data?.practitioners[0]?.id || "";
  const [slot, setSlot] = useState<{ date: string; minutes: number } | null>(null);
  const week = all.data;
  const practitioner = week?.practitioners.find((p) => p.id === chosen);

  return (
    <div className="space-y-6">
      <Link to="/clinic" className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {t("Clinic")}</Link>
      <PageHeader icon={<CalendarRange />} tone="violet" illustration="calendar" tips={[t("Week view for each practitioner"), t("Click a free slot to book"), t("Working hours and time off shown")]} title={t("Calendar")}
        description={t("A practitioner's week. Shaded time is outside working hours; choose a free slot to book.")} />
      <QueryState error={all.error} isPending={all.isPending} label={t("calendar")} />
      {week ? (
        <>
          <div className="flex flex-wrap items-end gap-3">
            {week.practitioners.length > 0 && week.practitioners.length <= 8 ? (
              <div role="group" aria-label={t("Practitioner")} className="flex flex-wrap gap-2">
                {week.practitioners.map((p) => (
                  <button key={p.id} type="button" aria-pressed={chosen === p.id} onClick={() => { setPractitionerId(p.id); setSlot(null); }}
                    className={`flex items-center gap-2 rounded-full border py-1 pl-1 pr-3 text-sm transition ${chosen === p.id ? "border-brand-600 bg-brand-50 font-semibold" : "border-border bg-surface-raised hover:border-brand-600"}`}>
                    <DoctorAvatar id={p.id} name={p.displayName} profile={profiles.get(p.id)} size="sm" />
                    <span className="text-left leading-tight">{p.displayName}<span className="block text-[11px] font-normal text-text-muted">{p.specialty}</span></span>
                  </button>
                ))}
              </div>
            ) : (
              <SelectField label={t("Practitioner")} value={chosen} onChange={(e) => { setPractitionerId(e.target.value); setSlot(null); }}>
                {week.practitioners.map((p) => <option key={p.id} value={p.id}>{p.displayName} · {p.specialty}</option>)}
              </SelectField>
            )}
            <div className="flex items-center gap-1">
              <Button variant="secondary" icon={<ChevronLeft />} aria-label={t("Previous week")} onClick={() => { setAnchor(addDays(week.weekStart, -7)); setSlot(null); }} />
              <Button variant="secondary" onClick={() => { setAnchor(null); setSlot(null); }}>{t("This week")}</Button>
              <Button variant="secondary" icon={<ChevronRight />} aria-label={t("Next week")} onClick={() => { setAnchor(addDays(week.weekStart, 7)); setSlot(null); }} />
            </div>
            <p className="text-sm text-text-muted">{t("Week of {date} · times in {zone}", { date: dayTitle(week.weekStart), zone: week.timeZone })}</p>
          </div>
          {week.practitioners.length === 0 ? <Alert tone="info" title={t("No active practitioners")}>{t("Add practitioners under Clinic → Practitioners.")}</Alert> : null}
          {practitioner ? (
            <div className="grid gap-6 xl:grid-cols-[1fr_340px]">
              <WeekGrid week={week} practitioner={practitioner} selected={slot}
                onPick={caps?.manageAppointments ? setSlot : undefined} />
              {slot && caps?.manageAppointments
                ? <QuickBook key={`${slot.date}${slot.minutes}`} slot={slot} week={week} practitioner={practitioner} onClose={() => setSlot(null)} />
                : <WeekSummary week={week} practitioner={practitioner} />}
            </div>
          ) : null}
        </>
      ) : null}
    </div>
  );
}

function WeekGrid({ week, practitioner, selected, onPick }: {
  week: CalendarWeek; practitioner: CalendarPractitioner; selected: { date: string; minutes: number } | null; onPick?: (s: { date: string; minutes: number }) => void;
}) {
  const rows = useMemo(() => Array.from({ length: ((LAST_HOUR - FIRST_HOUR) * 60) / SLOT }, (_, i) => FIRST_HOUR * 60 + i * SLOT), []);
  const appts = week.appointments.filter((a) => a.practitionerId === practitioner.id && a.status !== "cancelled");
  const noHours = practitioner.sessions.length === 0;
  const working = (date: string, m: number) =>
    noHours || practitioner.sessions.some((s) => s.weekday === isoWeekday(date) && toMinutes(s.starts) <= m && m < toMinutes(s.ends));
  const offOn = (date: string) => practitioner.timeOff.find((t) => t.startsOn <= date && date <= t.endsOn);

  return (
    <Card title={practitioner.displayName} icon={<CalendarRange />} tone="violet"
      description={noHours ? "No working hours set: every time is bookable. Set hours on the Practitioners page." : undefined}>
      <div className="overflow-x-auto">
        <div className="grid min-w-[760px]" style={{ gridTemplateColumns: `56px repeat(7, minmax(96px, 1fr))` }} role="group" aria-label={`Week of ${week.weekStart}`}>
          <div />
          {week.days.map((d) => {
            const off = offOn(d);
            return (
              <div key={d} className="border-b border-border px-1 pb-1 text-center text-xs font-medium">
                {dayTitle(d)}{off ? <span className="block font-normal text-warning-text">Time off{off.reason ? `: ${off.reason}` : ""}</span> : null}
              </div>
            );
          })}
          <div className="relative" style={{ height: rows.length * ROW_PX }}>
            {rows.filter((m) => m % 60 === 0).map((m) => (
              <span key={m} className="absolute right-1 -translate-y-1/2 text-[11px] text-text-muted" style={{ top: ((m - FIRST_HOUR * 60) / SLOT) * ROW_PX }}>{timeLabel(m)}</span>
            ))}
          </div>
          {week.days.map((d) => {
            const off = offOn(d);
            const dayAppts = appts.map((a) => ({ a, s: zoned(a.startsAt, week.timeZone), e: zoned(a.endsAt, week.timeZone) })).filter((x) => x.s.date === d);
            return (
              <div key={d} className="relative border-l border-border" style={{ height: rows.length * ROW_PX }}>
                {rows.map((m) => {
                  const free = working(d, m) && !off;
                  const isSelected = selected?.date === d && selected.minutes === m;
                  return (
                    <button key={m} type="button" disabled={!onPick}
                      onClick={() => onPick?.({ date: d, minutes: m })}
                      aria-label={`${dayTitle(d)} ${timeLabel(m)}${free ? "" : ", outside working hours"}`}
                      className={`block w-full border-b border-border/60 ${free ? "bg-surface-raised hover:bg-brand-50" : "bg-surface-sunken [background-image:repeating-linear-gradient(135deg,transparent,transparent_6px,var(--color-border)_6px,var(--color-border)_7px)]"} ${isSelected ? "ring-2 ring-inset ring-brand-600" : ""}`}
                      style={{ height: ROW_PX }} />
                  );
                })}
                {dayAppts.map(({ a, s, e }) => {
                  const top = ((s.minutes - FIRST_HOUR * 60) / SLOT) * ROW_PX;
                  const end = e.date === d ? e.minutes : LAST_HOUR * 60;
                  const height = Math.max(((end - s.minutes) / SLOT) * ROW_PX - 2, 18);
                  if (s.minutes >= LAST_HOUR * 60 || end <= FIRST_HOUR * 60) return null;
                  return (
                    <Link key={a.id} to={`/clinic/patients/${a.patientId}`} title={`${a.patientName} · ${timeLabel(s.minutes)}–${timeLabel(e.minutes)}${a.reason ? ` · ${a.reason}` : ""}`}
                      className="absolute inset-x-0.5 overflow-hidden rounded-md border border-brand-600/40 bg-brand-100 px-1 py-0.5 text-[11px] leading-tight text-brand-900 shadow-sm hover:border-brand-600"
                      style={{ top: Math.max(top, 0) + 1, height }}>
                      <span className="block font-medium">{timeLabel(s.minutes)} {a.patientName}</span>
                      <span className="block truncate">{a.status !== "booked" ? a.status : a.reason ?? a.mrn}</span>
                    </Link>
                  );
                })}
              </div>
            );
          })}
        </div>
      </div>
    </Card>
  );
}

function WeekSummary({ week, practitioner }: { week: CalendarWeek; practitioner: CalendarPractitioner }) {
  const appts = week.appointments.filter((a) => a.practitionerId === practitioner.id);
  const by = (s: string) => appts.filter((a) => a.status === s).length;
  return (
    <Card title="This week" icon={<Clock />} tone="amber">
      <ul className="space-y-1 text-sm">
        <li>{appts.length} appointments · {by("completed")} completed · {by("cancelled")} cancelled · {by("no-show")} no-shows</li>
      </ul>
      <h3 className="mt-4 text-sm font-semibold">Working hours</h3>
      {practitioner.sessions.length === 0 ? <p className="text-sm text-text-muted">Not set.</p> : (
        <ul className="mt-1 space-y-0.5 text-sm">
          {DAY_NAMES.map((name, i) => {
            const s = practitioner.sessions.filter((x) => x.weekday === i + 1);
            return <li key={name}><span className="inline-block w-24 text-text-muted">{name}</span>{s.length ? s.map((x) => `${hhmm(x.starts)}–${hhmm(x.ends)}`).join(", ") : "—"}</li>;
          })}
        </ul>
      )}
      <p className="mt-4 text-xs text-text-muted">Choose a slot in the grid to book it.</p>
    </Card>
  );
}

function QuickBook({ slot, week, practitioner, onClose }: { slot: { date: string; minutes: number }; week: CalendarWeek; practitioner: CalendarPractitioner; onClose: () => void }) {
  const [q, setQ] = useState("");
  const [patient, setPatient] = useState<PatientSummary | null>(null);
  const [minutes, setMinutes] = useState("");
  const [reason, setReason] = useState("");
  const [outside, setOutside] = useState<string | null>(null);
  const [outsideReason, setOutsideReason] = useState("");
  const results = useApi<PatientSummary[]>(q.trim().length >= 2 && !patient ? `${API}/patients?q=${encodeURIComponent(q.trim())}` : null);
  const s = useSubmit([`${API}/calendar`, `${API}/calendar?week=${week.weekStart}`], "Appointment booked");
  const submit = () => void s.run(null, async () => {
    try {
      await post(`${API}/appointments`, {
        patientId: patient!.id, practitionerId: practitioner.id, startsAt: clinicInstant(slot.date, slot.minutes, week.timeZone),
        minutes: minutes ? Number(minutes) : null, reason: reason || null, outsideHoursReason: outside ? outsideReason : null,
      });
      onClose();
    } catch (err) {
      const body = err instanceof ApiError ? (err.body as { code?: string } | undefined) : undefined;
      if (body?.code === "OUTSIDE_HOURS" && !outside) { setOutside(err instanceof Error ? err.message : "Outside working hours."); return; }
      throw err;
    }
  });
  return (
    <Card title="Book" icon={<Plus />} tone="teal" actions={<Button variant="secondary" icon={<X />} aria-label="Close" onClick={onClose} />}
      description={`${dayTitle(slot.date)} at ${timeLabel(slot.minutes)} with ${practitioner.displayName}`}>
      <form className="space-y-3" onSubmit={(e) => { e.preventDefault(); submit(); }}>
        {patient ? (
          <div className="flex items-center justify-between rounded-lg border border-border p-2 text-sm">
            <span>{patient.givenName} {patient.familyName} <span className="text-text-muted">({patient.mrn})</span></span>
            <button type="button" className="text-link hover:underline" onClick={() => { setPatient(null); setQ(""); }}>Change</button>
          </div>
        ) : (
          <div>
            <TextField label="Patient" value={q} onChange={(e) => setQ(e.target.value)} hint="Name, MRN or date of birth (YYYY-MM-DD)" autoFocus />
            {results.data?.length ? (
              <ul className="mt-1 max-h-48 overflow-auto rounded-lg border border-border" aria-label="Matching patients">
                {results.data.map((p) => (
                  <li key={p.id}><button type="button" className="w-full px-2 py-1.5 text-left text-sm hover:bg-surface-sunken" onClick={() => setPatient(p)}>
                    {p.givenName} {p.familyName} <span className="text-text-muted">· {p.mrn} · {p.dateOfBirth}</span></button></li>
                ))}
              </ul>
            ) : results.data && q.trim().length >= 2 ? <p className="mt-1 text-xs text-text-muted">No patient found. Register them on the Patients page.</p> : null}
          </div>
        )}
        <TextField label="Length (minutes)" type="number" min={5} max={480} value={minutes} onChange={(e) => setMinutes(e.target.value)} hint="Empty = clinic default" />
        <TextField label="Reason (optional)" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={500} />
        {outside ? (
          <Alert tone="warning" title="Outside working hours">
            <p>{outside}</p>
            <TextField label="Why book anyway?" value={outsideReason} onChange={(e) => setOutsideReason(e.target.value)} maxLength={300} required />
          </Alert>
        ) : null}
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Plus />} disabled={s.busy || !patient || (!!outside && !outsideReason.trim())}>{outside ? "Book anyway" : "Book"}</Button>
      </form>
    </Card>
  );
}

/** Weekly sessions (breaks are the gaps between them) and time off for one practitioner. */
export function WorkingHoursEditor({ practitionerId, name, canEdit, onClose }: { practitionerId: string; name: string; canEdit: boolean; onClose: () => void }) {
  const path = `${API}/practitioners/${practitionerId}/hours`;
  const hours = useApi<WorkingHours>(path);
  const [sessions, setSessions] = useState<Session[] | null>(null);
  const current = sessions ?? hours.data?.sessions.map((s) => ({ ...s, starts: hhmm(s.starts), ends: hhmm(s.ends) })) ?? [];
  const save = useSubmit([path, `${API}/calendar`], "Working hours saved");
  const [off, setOff] = useState({ startsOn: "", endsOn: "", reason: "" });
  const addOff = useSubmit([path, `${API}/calendar`], "Time off added");
  const removeOff = useSubmit([path, `${API}/calendar`], "Time off removed");
  const edit = (i: number, patch: Partial<Session>) => setSessions(current.map((s, j) => (j === i ? { ...s, ...patch } : s)));
  const addSession = (weekday: number) => {
    const last = current.filter((s) => s.weekday === weekday).at(-1);
    setSessions([...current, last ? { weekday, starts: last.ends < "14:00" ? "14:00" : last.ends, ends: last.ends < "14:00" ? "18:00" : "20:00" } : { weekday, starts: "09:00", ends: "13:00" }]);
  };
  const copyMonday = () => {
    const monday = current.filter((s) => s.weekday === 1);
    setSessions([...monday, ...[2, 3, 4, 5, 6].flatMap((w) => monday.map((s) => ({ ...s, weekday: w })))]);
  };

  return (
    <Card title={`Working hours · ${name}`} icon={<Clock />} tone="amber" actions={<Button variant="secondary" icon={<X />} aria-label="Close" onClick={onClose} />}
      description="Times are clinic local time. Leave a gap between sessions for breaks. Booking outside these hours needs a reason.">
      <QueryState error={hours.error} isPending={hours.isPending} label="working hours" />
      {hours.data ? (
        <div className="space-y-4">
          <form className="space-y-2" onSubmit={(e) => void save.run(e, async () => { await put(path, { sessions: current }); setSessions(null); })}>
            {DAY_NAMES.map((dayName, i) => {
              const weekday = i + 1;
              const rows = current.map((s, idx) => ({ s, idx })).filter((x) => x.s.weekday === weekday);
              return (
                <fieldset key={dayName} className="flex flex-wrap items-center gap-2 border-b border-border pb-2">
                  <legend className="sr-only">{dayName}</legend>
                  <span className="w-24 text-sm font-medium">{dayName}</span>
                  {rows.length === 0 ? <span className="text-sm text-text-muted">Not working</span> : null}
                  {rows.map(({ s, idx }) => (
                    <span key={idx} className="flex items-center gap-1 rounded-lg border border-border px-1.5 py-1">
                      <input type="time" aria-label={`${dayName} session start`} value={s.starts} disabled={!canEdit} onChange={(e) => edit(idx, { starts: e.target.value })} className="bg-transparent text-sm" />
                      <span aria-hidden>–</span>
                      <input type="time" aria-label={`${dayName} session end`} value={s.ends} disabled={!canEdit} onChange={(e) => edit(idx, { ends: e.target.value })} className="bg-transparent text-sm" />
                      {canEdit ? <button type="button" aria-label={`Remove ${dayName} session ${s.starts}`} className="text-text-muted hover:text-danger-text" onClick={() => setSessions(current.filter((_, j) => j !== idx))}><Trash2 className="size-4" /></button> : null}
                    </span>
                  ))}
                  {canEdit ? <button type="button" className="text-sm text-link hover:underline" onClick={() => addSession(weekday)}>{rows.length ? "+ session" : "+ add hours"}</button> : null}
                </fieldset>
              );
            })}
            <SubmitError error={save.error} />
            {canEdit ? (
              <div className="flex flex-wrap gap-2">
                <Button type="submit" icon={<Save />} disabled={save.busy || sessions === null}>Save hours</Button>
                <Button type="button" variant="secondary" disabled={!current.some((s) => s.weekday === 1)} onClick={copyMonday}>Copy Monday to Tuesday–Saturday</Button>
              </div>
            ) : null}
          </form>

          <div>
            <h3 className="text-sm font-semibold">Time off</h3>
            {hours.data.timeOff.length === 0 ? <p className="text-sm text-text-muted">None planned.</p> : (
              <ul className="mt-1 space-y-1">
                {hours.data.timeOff.map((t) => (
                  <li key={t.id} className="flex items-center justify-between gap-2 text-sm">
                    <span>{t.startsOn === t.endsOn ? t.startsOn : `${t.startsOn} → ${t.endsOn}`}{t.reason ? ` · ${t.reason}` : ""}</span>
                    {canEdit ? <Button variant="secondary" icon={<Trash2 />} aria-label={`Remove time off ${t.startsOn}`} disabled={removeOff.busy}
                      onClick={() => void removeOff.run(null, () => api(`${path.replace("/hours", "")}/time-off/${t.id}`, { method: "DELETE" }))} /> : null}
                  </li>
                ))}
              </ul>
            )}
            <SubmitError error={removeOff.error} />
            {canEdit ? (
              <form className="mt-2 grid gap-2 sm:grid-cols-[1fr_1fr_1fr_auto] sm:items-end"
                onSubmit={(e) => void addOff.run(e, async () => {
                  await post(`${API}/practitioners/${practitionerId}/time-off`, { startsOn: off.startsOn, endsOn: off.endsOn || off.startsOn, reason: off.reason || null });
                  setOff({ startsOn: "", endsOn: "", reason: "" });
                })}>
                <TextField label="From" type="date" value={off.startsOn} onChange={(e) => setOff({ ...off, startsOn: e.target.value })} required />
                <TextField label="To" type="date" value={off.endsOn} onChange={(e) => setOff({ ...off, endsOn: e.target.value })} hint="Empty = one day" />
                <TextField label="Note" value={off.reason} onChange={(e) => setOff({ ...off, reason: e.target.value })} maxLength={200} />
                <Button type="submit" icon={<Plus />} disabled={addOff.busy}>Add</Button>
              </form>
            ) : null}
            <SubmitError error={addOff.error} />
          </div>
          <Badge>{current.length} sessions a week</Badge>
        </div>
      ) : null}
    </Card>
  );
}
