import { Alert, Button, IconTile, PageHeader, StatCard, toneSolid, useToast, type Tone } from "@healthos/ui-kit";
import {
  Baby, BedDouble, Briefcase, Building2, Check, Clock, ConciergeBell, Eye, FlaskConical, GripVertical, HeartPulse, Layers, MapPin, Package,
  Pencil, Pill, Plus, ScanLine, Scissors, ShieldCheck, Siren, Stethoscope, Toothbrush, Trash2, Wallet, X,
} from "lucide-react";
import { useEffect, useMemo, useRef, useState, type DragEvent, type FormEvent, type ReactNode } from "react";
import { api, post, put, type Department, type Organization, type Site } from "../api";
import { QueryState, useApi, useSubmit } from "../common";
import { currentLocale, useT } from "../i18n";
import { usePermissions } from "../Shell";

const BASE = "/api/core/tenancy";
const STRUCTURE = `${BASE}/structure`;
interface Structure { organizations: Organization[]; sites: Site[]; departments: Department[] }

/** Each organization gets its own colour; its sites carry it so the grouping is visible at a glance. */
const ORG_TONES: Tone[] = ["indigo", "teal", "violet", "amber", "rose", "blue", "green"];
const ORG_RING: Record<Tone, string> = {
  indigo: "border-indigo-700/50", teal: "border-teal-700/50", violet: "border-violet-700/50", amber: "border-amber-700/50",
  rose: "border-rose-700/50", blue: "border-blue-700/50", green: "border-green-700/50", slate: "border-slate-700/50",
};
const CHIP: Record<Tone, string> = {
  teal: "border-teal-700/25 bg-teal-50 text-teal-700", blue: "border-blue-700/25 bg-blue-50 text-blue-700", green: "border-green-700/25 bg-green-50 text-green-700",
  violet: "border-violet-700/25 bg-violet-50 text-violet-700", amber: "border-amber-700/25 bg-amber-50 text-amber-700", indigo: "border-indigo-700/25 bg-indigo-50 text-indigo-700",
  rose: "border-rose-700/25 bg-rose-50 text-rose-700", slate: "border-slate-700/25 bg-slate-50 text-slate-700",
};

/** A recognisable icon and colour for common department names (anything else gets a neutral one). */
const KINDS: [RegExp, ReactNode, Tone][] = [
  [/opd|out.?patient|consult|general/i, <Stethoscope key="i" />, "teal"],
  [/pharm|dispens|medic/i, <Pill key="i" />, "green"],
  [/lab|patholog|blood|sample/i, <FlaskConical key="i" />, "violet"],
  [/radio|x.?ray|imaging|scan|mri|ultra/i, <ScanLine key="i" />, "indigo"],
  [/recep|front|desk|admission/i, <ConciergeBell key="i" />, "amber"],
  [/bill|account|financ|cash/i, <Wallet key="i" />, "green"],
  [/emerg|casualty|trauma/i, <Siren key="i" />, "rose"],
  [/icu|intensive|critical|cardi/i, <HeartPulse key="i" />, "rose"],
  [/ward|ipd|in.?patient|bed/i, <BedDouble key="i" />, "blue"],
  [/dent|ortho/i, <Toothbrush key="i" />, "teal"],
  [/eye|ophth|optom|vision/i, <Eye key="i" />, "blue"],
  [/\bot\b|surg|theat|operat/i, <Scissors key="i" />, "indigo"],
  [/pa?ediat|child|neonat|matern|obst|gyn/i, <Baby key="i" />, "rose"],
  [/store|stock|invent|supply/i, <Package key="i" />, "amber"],
  [/quality|complian|audit/i, <ShieldCheck key="i" />, "violet"],
  [/admin|office|hr|manage/i, <Briefcase key="i" />, "slate"],
];
const kindOf = (name: string): [ReactNode, Tone] => {
  const k = KINDS.find(([re]) => re.test(name));
  return k ? [k[1], k[2]] : [<Layers key="i" />, "slate"];
};
const SUGGESTED = ["OPD", "Reception", "Pharmacy", "Laboratory", "Radiology", "Billing"];

const ZONES: string[] = (Intl as unknown as { supportedValuesOf?: (k: string) => string[] }).supportedValuesOf?.("timeZone")
  ?? ["Asia/Kolkata", "Asia/Dubai", "Asia/Singapore", "Europe/London", "Europe/Berlin", "America/New_York", "UTC"];

/** A code suggestion from a name: "Andheri West clinic" → "ANDHERI-WEST". */
const codeFrom = (name: string) => name.toUpperCase().replace(/[^A-Z0-9]+/g, "-").replace(/^-+|-+$/g, "").split("-").slice(0, 2).join("-").slice(0, 32);

type Drag = { kind: "site"; id: string } | { kind: "department"; id: string } | null;

/** Organization → sites → departments as a board: edit in place, drag to move, delete what is no longer used. */
export function StructurePage() {
  const t = useT();
  const { can } = usePermissions(true);
  const manage = can("core.tenancy.structure.manage");
  const q = useApi<Structure>(STRUCTURE);
  const act = useSubmit([STRUCTURE, `${BASE}/organizations`, `${BASE}/sites`]);
  const toast = useToast();
  const [drag, setDrag] = useState<Drag>(null);
  const [adding, setAdding] = useState(false);
  const data = q.data;

  const run = async (action: () => Promise<unknown>, done: string) => {
    const ok = await act.run(null, action);
    if (ok) toast(done);
    return ok;
  };
  // While the new-organization form is open its name error shows next to the field instead.
  const nameError = adding ? act.error?.fieldErrors.name?.[0] : undefined;
  const errorText = act.error && !nameError ? [act.error.message, ...Object.values(act.error.fieldErrors).flat()].filter(Boolean).join(" ") : null;

  return (
    <div className="space-y-6">
      <PageHeader icon={<Building2 />} tone="slate" illustration="hospital" title={t("Organization structure")}
        description={t("Your organizations, their sites (clinics, labs, offices) and the departments inside each site. Click a name to rename it; drag a site or department to move it.")}
        actions={manage ? <Button icon={<Plus />} onClick={() => setAdding(true)}>{t("Add organization")}</Button> : undefined} />
      <QueryState error={q.error} isPending={q.isPending} label={t("structure")} />

      {data ? (
        <>
          <div className="grid gap-4 sm:grid-cols-3">
            <StatCard icon={<Building2 />} tone="indigo" label={t("Organizations")} value={data.organizations.length} />
            <StatCard icon={<MapPin />} tone="rose" label={t("Sites")} value={data.sites.length} hint={t("Each site is a billed location")} />
            <StatCard icon={<Layers />} tone="teal" label={t("Departments")} value={data.departments.length} />
          </div>

          {errorText ? (
            <div className="sticky top-20 z-20" role="alert">
              <Alert tone="danger" title={errorText} />
            </div>
          ) : null}

          {adding ? (
            <InlineCreate placeholder={t("e.g. Sharma Healthcare Pvt Ltd")} label={t("New organization name")} busy={act.busy} error={nameError}
              onCancel={() => setAdding(false)}
              onSave={(name) => run(() => post(`${BASE}/organizations`, { name }), t("Organization added")).then((ok) => { if (ok) setAdding(false); return ok; })} />
          ) : null}

          {data.organizations.length === 0 && !adding ? (
            <div className="rounded-2xl border-2 border-dashed border-border p-10 text-center">
              <IconTile tone="indigo" size="lg"><Building2 /></IconTile>
              <p className="mt-3 font-semibold">{t("Start with your organization")}</p>
              <p className="text-sm text-text-muted">{t("The legal entity or group your clinics belong to.")}</p>
              {manage ? <Button className="mt-4" icon={<Plus />} onClick={() => setAdding(true)}>{t("Add organization")}</Button> : null}
            </div>
          ) : null}

          {manage && data.sites.length > 0 ? (
            <p className="flex items-center gap-2 text-sm text-text-muted"><GripVertical className="h-4 w-4" aria-hidden="true" />{t("Tip: drag a site onto another organization, or a department onto another site. On a phone, use the pencil instead.")}</p>
          ) : null}

          {data.organizations.map((org, i) => (
            <OrganizationPanel key={org.id} org={org} tone={ORG_TONES[i % ORG_TONES.length]!} data={data} manage={manage} busy={act.busy}
              drag={drag} setDrag={setDrag} run={run} />
          ))}
        </>
      ) : null}
    </div>
  );
}

type Run = (action: () => Promise<unknown>, done: string) => Promise<boolean>;

function OrganizationPanel({ org, tone, data, manage, busy, drag, setDrag, run }: {
  org: Organization; tone: Tone; data: Structure; manage: boolean; busy: boolean; drag: Drag; setDrag: (d: Drag) => void; run: Run;
}) {
  const t = useT();
  const sites = data.sites.filter((s) => s.organizationId === org.id);
  const [over, setOver] = useState(false);
  const [adding, setAdding] = useState(false);
  const dragged = drag?.kind === "site" ? data.sites.find((s) => s.id === drag.id) : undefined;
  const accepts = dragged !== undefined && dragged.organizationId !== org.id;

  const onDrop = (e: DragEvent) => {
    e.preventDefault();
    setOver(false);
    if (dragged && accepts) {
      void run(() => put(`${BASE}/sites/${dragged.id}`, { organizationId: org.id, name: dragged.name, timeZone: dragged.timeZone }),
        t("{site} moved to {org}", { site: dragged.name, org: org.name }));
    }
    setDrag(null);
  };

  return (
    <section aria-label={org.name}
      className={`relative overflow-hidden rounded-2xl border bg-surface-raised shadow-sm transition ${over && accepts ? `${ORG_RING[tone]} ring-4 ring-brand-600/20` : "border-border"}`}
      onDragOver={(e) => { if (accepts) { e.preventDefault(); setOver(true); } }} onDragLeave={() => setOver(false)} onDrop={onDrop}>
      <div className={`absolute inset-y-0 left-0 w-1.5 ${toneSolid[tone]}`} aria-hidden="true" />
      <header className="flex flex-wrap items-center gap-3 border-b border-border px-5 py-4 pl-6">
        <IconTile tone={tone} solid size="lg"><Building2 /></IconTile>
        <div className="min-w-0 flex-1">
          <EditableName value={org.name} label={t("Organization name")} editable={manage} busy={busy} className="text-lg font-semibold"
            onSave={(name) => run(() => put(`${BASE}/organizations/${org.id}`, { name }), t("Renamed"))} />
          <p className="text-sm text-text-muted">{t("{n} site(s)", { n: sites.length })}</p>
        </div>
        {manage ? (
          <div className="flex items-center gap-1">
            <Button variant="secondary" icon={<Plus />} onClick={() => setAdding(true)} aria-label={t("Add site")}><span className="hidden sm:inline">{t("Add site")}</span></Button>
            <ConfirmDelete label={t("Delete organization {name}", { name: org.name })} busy={busy}
              blocked={sites.length > 0 ? t("Move or delete its sites first.") : null}
              onConfirm={() => run(() => api(`${BASE}/organizations/${org.id}`, { method: "DELETE" }), t("Organization deleted"))} />
          </div>
        ) : null}
      </header>

      <div className="grid gap-4 p-5 pl-6 md:grid-cols-2 xl:grid-cols-3">
        {sites.map((s) => (
          <SiteCard key={s.id} site={s} tone={tone} data={data} manage={manage} busy={busy} drag={drag} setDrag={setDrag} run={run} />
        ))}
        {adding ? (
          <NewSiteCard org={org} busy={busy} run={run} onDone={() => setAdding(false)} />
        ) : manage ? (
          <button type="button" onClick={() => setAdding(true)}
            className="flex min-h-40 flex-col items-center justify-center gap-2 rounded-xl border-2 border-dashed border-border text-text-muted transition hover:border-brand-600 hover:bg-brand-50/40 hover:text-link">
            <MapPin className="h-6 w-6" aria-hidden="true" />
            <span className="font-medium">{t("Add a site")}</span>
            <span className="text-xs">{t("A clinic, lab, branch or office")}</span>
          </button>
        ) : sites.length === 0 ? <p className="text-sm text-text-muted">{t("No sites yet.")}</p> : null}
      </div>
    </section>
  );
}

function useNow(ms = 30_000) {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = setInterval(() => setNow(new Date()), ms);
    return () => clearInterval(id);
  }, [ms]);
  return now;
}

function SiteCard({ site, tone, data, manage, busy, drag, setDrag, run }: {
  site: Site; tone: Tone; data: Structure; manage: boolean; busy: boolean; drag: Drag; setDrag: (d: Drag) => void; run: Run;
}) {
  const t = useT();
  const now = useNow();
  const depts = data.departments.filter((d) => d.siteId === site.id);
  const [over, setOver] = useState(false);
  const [editing, setEditing] = useState(false);
  const [newDept, setNewDept] = useState("");
  const dragged = drag?.kind === "department" ? data.departments.find((d) => d.id === drag.id) : undefined;
  const accepts = dragged !== undefined && dragged.siteId !== site.id;
  let localTime = "";
  try { localTime = now.toLocaleTimeString(currentLocale(), { timeZone: site.timeZone, hour: "2-digit", minute: "2-digit" }); } catch { /* unknown zone */ }
  const missing = SUGGESTED.filter((n) => !depts.some((d) => d.name.toLowerCase() === n.toLowerCase()));

  const onDrop = (e: DragEvent) => {
    e.preventDefault();
    e.stopPropagation();
    setOver(false);
    if (dragged && accepts) {
      void run(() => put(`${BASE}/departments/${dragged.id}`, { siteId: site.id, name: dragged.name }), t("{dept} moved to {site}", { dept: dragged.name, site: site.name }));
    }
    setDrag(null);
  };
  const addDept = (name: string) => run(() => post(`${BASE}/sites/${site.id}/departments`, { name }), t("Department added"));

  return (
    <article aria-label={site.name} draggable={manage && !editing}
      onDragStart={(e) => { e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", site.id); setDrag({ kind: "site", id: site.id }); }}
      onDragEnd={() => setDrag(null)}
      onDragOver={(e) => { if (accepts) { e.preventDefault(); e.stopPropagation(); setOver(true); } }} onDragLeave={() => setOver(false)} onDrop={onDrop}
      className={`group flex flex-col overflow-hidden rounded-xl border bg-surface shadow-sm transition hover:shadow-md ${drag?.kind === "site" && drag.id === site.id ? "opacity-50" : ""} ${over && accepts ? "border-brand-600 ring-4 ring-brand-600/20" : "border-border"}`}>
      <div className={`h-1.5 ${toneSolid[tone]}`} aria-hidden="true" />
      {editing ? (
        <SiteEditor site={site} organizations={data.organizations} busy={busy} run={run} onDone={() => setEditing(false)} />
      ) : (
        <div className="flex items-start gap-3 p-4">
          {manage ? <GripVertical className="mt-2 h-4 w-4 shrink-0 cursor-grab text-text-muted opacity-0 transition group-hover:opacity-100" aria-hidden="true" /> : null}
          <IconTile tone={tone}><MapPin /></IconTile>
          <div className="min-w-0 flex-1">
            <p className="truncate font-semibold">{site.name}</p>
            <p className="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-text-muted">
              <span className="rounded bg-surface-sunken px-1.5 py-0.5 font-mono font-medium text-text">{site.code}</span>
              <span className="inline-flex items-center gap-1"><Clock className="h-3.5 w-3.5" aria-hidden="true" />{localTime ? `${localTime} · ` : ""}{site.timeZone}</span>
            </p>
          </div>
          {manage ? (
            <div className="flex shrink-0 items-center">
              <IconButton label={t("Edit {name}", { name: site.name })} onClick={() => setEditing(true)}><Pencil /></IconButton>
              <ConfirmDelete label={t("Delete site {name}", { name: site.name })} busy={busy}
                blocked={depts.length > 0 ? t("Move or delete its departments first.") : null}
                onConfirm={() => run(() => api(`${BASE}/sites/${site.id}`, { method: "DELETE" }), t("Site deleted"))} />
            </div>
          ) : null}
        </div>
      )}

      <div className={`flex-1 border-t border-border px-4 py-3 ${over && accepts ? "bg-brand-50/50" : ""}`}>
        <p className="mb-2 text-xs font-semibold uppercase tracking-wide text-text-muted">{t("Departments")} · {depts.length}</p>
        <ul className="flex flex-wrap gap-2">
          {depts.map((d) => <DepartmentChip key={d.id} dept={d} sites={data.sites} manage={manage} busy={busy} drag={drag} setDrag={setDrag} run={run} />)}
          {depts.length === 0 && !manage ? <li className="text-sm text-text-muted">{t("None yet")}</li> : null}
        </ul>
        {manage ? (
          <>
            <form className="mt-3 flex gap-2" onSubmit={(e: FormEvent) => { e.preventDefault(); if (newDept.trim()) void addDept(newDept.trim()).then((ok) => ok && setNewDept("")); }}>
              <input value={newDept} onChange={(e) => setNewDept(e.target.value)} placeholder={t("Add a department…")} aria-label={t("New department at {site}", { site: site.name })}
                className="min-w-0 flex-1 rounded-lg border border-border bg-surface-raised px-3 py-1.5 text-sm focus:border-brand-600 focus:outline-none focus:ring-2 focus:ring-brand-600/30" />
              <Button type="submit" variant="secondary" disabled={busy || !newDept.trim()} aria-label={t("Add department")}><Plus className="h-4 w-4" /></Button>
            </form>
            {depts.length < 3 && missing.length > 0 ? (
              <div className="mt-2 flex flex-wrap items-center gap-1.5">
                <span className="text-xs text-text-muted">{t("Quick add:")}</span>
                {missing.slice(0, 5).map((n) => (
                  <button key={n} type="button" disabled={busy} onClick={() => void addDept(n)}
                    className="rounded-full border border-dashed border-border px-2 py-0.5 text-xs text-text-muted transition hover:border-brand-600 hover:text-link">+ {t(n)}</button>
                ))}
              </div>
            ) : null}
          </>
        ) : null}
      </div>
    </article>
  );
}

function DepartmentChip({ dept, sites, manage, busy, drag, setDrag, run }: {
  dept: Department; sites: Site[]; manage: boolean; busy: boolean; drag: Drag; setDrag: (d: Drag) => void; run: Run;
}) {
  const t = useT();
  const [icon, tone] = kindOf(dept.name);
  const [editing, setEditing] = useState(false);
  const [form, setForm] = useState({ name: dept.name, siteId: dept.siteId });
  const [confirm, setConfirm] = useState(false);

  if (editing) {
    return (
      <li className="w-full">
        <form className="flex flex-wrap items-center gap-2 rounded-lg border border-brand-600/50 bg-surface-raised p-2"
          onSubmit={(e) => { e.preventDefault(); void run(() => put(`${BASE}/departments/${dept.id}`, form), t("Department saved")).then((ok) => ok && setEditing(false)); }}>
          <input autoFocus value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} aria-label={t("Department name")}
            className="min-w-0 flex-1 rounded-md border border-border bg-surface px-2 py-1 text-sm" />
          <select value={form.siteId} onChange={(e) => setForm({ ...form, siteId: e.target.value })} aria-label={t("Site")}
            className="rounded-md border border-border bg-surface px-2 py-1 text-sm">
            {sites.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}
          </select>
          <IconButton label={t("Save")} type="submit" disabled={busy}><Check /></IconButton>
          <IconButton label={t("Cancel")} onClick={() => { setEditing(false); setForm({ name: dept.name, siteId: dept.siteId }); }}><X /></IconButton>
          {confirm ? (
            <span className="flex items-center gap-1 text-xs">
              {t("Delete?")}
              <Button variant="danger" disabled={busy} onClick={() => void run(() => api(`${BASE}/departments/${dept.id}`, { method: "DELETE" }), t("Department deleted"))}>{t("Yes")}</Button>
              <Button variant="ghost" onClick={() => setConfirm(false)}>{t("No")}</Button>
            </span>
          ) : <IconButton label={t("Delete {name}", { name: dept.name })} onClick={() => setConfirm(true)}><Trash2 /></IconButton>}
        </form>
      </li>
    );
  }

  return (
    <li draggable={manage}
      onDragStart={(e) => { e.stopPropagation(); e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", dept.id); setDrag({ kind: "department", id: dept.id }); }}
      onDragEnd={() => setDrag(null)}
      className={`group/chip inline-flex items-center gap-1.5 rounded-full border py-1 pl-2 pr-1 text-sm font-medium transition ${CHIP[tone]} ${manage ? "cursor-grab active:cursor-grabbing" : ""} ${drag?.kind === "department" && drag.id === dept.id ? "opacity-40" : ""}`}>
      <span className="[&>svg]:h-3.5 [&>svg]:w-3.5" aria-hidden="true">{icon}</span>
      <span className="pr-1">{dept.name}</span>
      {manage ? (
        <button type="button" onClick={() => setEditing(true)} aria-label={t("Edit {name}", { name: dept.name })}
          className="rounded-full p-0.5 opacity-60 transition hover:bg-black/5 hover:opacity-100 focus-visible:opacity-100"><Pencil className="h-3 w-3" /></button>
      ) : null}
    </li>
  );
}

function SiteEditor({ site, organizations, busy, run, onDone }: { site: Site; organizations: Organization[]; busy: boolean; run: Run; onDone: () => void }) {
  const t = useT();
  const [form, setForm] = useState({ name: site.name, timeZone: site.timeZone, organizationId: site.organizationId });
  return (
    <form className="space-y-2 p-4" onSubmit={(e) => { e.preventDefault(); void run(() => put(`${BASE}/sites/${site.id}`, form), t("Site saved")).then((ok) => ok && onDone()); }}>
      <Field label={t("Site name")}><input autoFocus value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} className={INPUT} /></Field>
      <Field label={t("Time zone")}><ZoneInput value={form.timeZone} onChange={(timeZone) => setForm({ ...form, timeZone })} /></Field>
      <Field label={t("Organization")}>
        <select value={form.organizationId} onChange={(e) => setForm({ ...form, organizationId: e.target.value })} className={INPUT}>
          {organizations.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
        </select>
      </Field>
      <p className="text-xs text-text-muted">{t("Code {code} is permanent.", { code: site.code })}</p>
      <div className="flex gap-2">
        <Button type="submit" icon={<Check />} disabled={busy}>{t("Save")}</Button>
        <Button variant="ghost" onClick={onDone}>{t("Cancel")}</Button>
      </div>
    </form>
  );
}

function NewSiteCard({ org, busy, run, onDone }: { org: Organization; busy: boolean; run: Run; onDone: () => void }) {
  const t = useT();
  const [form, setForm] = useState({ name: "", code: "", timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone || "Asia/Kolkata" });
  const [codeTouched, setCodeTouched] = useState(false);
  const code = codeTouched ? form.code : codeFrom(form.name);
  return (
    <form className="space-y-2 rounded-xl border-2 border-brand-600/40 bg-surface p-4 shadow-sm"
      onSubmit={(e) => { e.preventDefault(); void run(() => post(`${BASE}/sites`, { organizationId: org.id, name: form.name, code, timeZone: form.timeZone }), t("Site added")).then((ok) => ok && onDone()); }}>
      <p className="flex items-center gap-2 font-semibold"><MapPin className="h-4 w-4 text-link" aria-hidden="true" />{t("New site")}</p>
      <Field label={t("Site name")}><input autoFocus required value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} placeholder={t("e.g. Andheri clinic")} className={INPUT} /></Field>
      <Field label={t("Short code")} hint={t("Capital letters, digits, hyphens; cannot change later")}>
        <input required value={code} onChange={(e) => { setCodeTouched(true); setForm({ ...form, code: e.target.value.toUpperCase() }); }} className={`${INPUT} font-mono`} />
      </Field>
      <Field label={t("Time zone")}><ZoneInput value={form.timeZone} onChange={(timeZone) => setForm({ ...form, timeZone })} /></Field>
      <div className="flex gap-2">
        <Button type="submit" icon={<Check />} disabled={busy || !form.name.trim() || !code}>{t("Add site")}</Button>
        <Button variant="ghost" onClick={onDone}>{t("Cancel")}</Button>
      </div>
    </form>
  );
}

const INPUT = "w-full rounded-lg border border-border bg-surface-raised px-3 py-1.5 text-sm focus:border-brand-600 focus:outline-none focus:ring-2 focus:ring-brand-600/30";

function Field({ label, hint, children }: { label: string; hint?: string; children: ReactNode }) {
  return (
    <label className="block text-sm">
      <span className="mb-1 block font-medium">{label}</span>
      {children}
      {hint ? <span className="mt-0.5 block text-xs text-text-muted">{hint}</span> : null}
    </label>
  );
}

function ZoneInput({ value, onChange }: { value: string; onChange: (v: string) => void }) {
  const id = useMemo(() => `zones-${Math.random().toString(36).slice(2)}`, []);
  return (
    <>
      <input list={id} value={value} onChange={(e) => onChange(e.target.value)} className={INPUT} required />
      <datalist id={id}>{ZONES.map((z) => <option key={z} value={z} />)}</datalist>
    </>
  );
}

function IconButton({ label, children, onClick, type = "button", disabled }: { label: string; children: ReactNode; onClick?: () => void; type?: "button" | "submit"; disabled?: boolean }) {
  return (
    <button type={type} onClick={onClick} disabled={disabled} aria-label={label} title={label}
      className="rounded-lg p-1.5 text-text-muted transition hover:bg-surface-sunken hover:text-text disabled:opacity-40 [&>svg]:h-4 [&>svg]:w-4">
      {children}
    </button>
  );
}

/** A name that turns into a text box when clicked; Enter saves, Escape cancels. */
function EditableName({ value, label, editable, busy, className, onSave }: {
  value: string; label: string; editable: boolean; busy: boolean; className?: string; onSave: (v: string) => Promise<boolean>;
}) {
  const t = useT();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState(value);
  const ref = useRef<HTMLInputElement>(null);
  useEffect(() => { if (editing) ref.current?.select(); }, [editing]);
  if (!editable) return <p className={`truncate ${className ?? ""}`}>{value}</p>;
  if (!editing) {
    return (
      <button type="button" onClick={() => { setDraft(value); setEditing(true); }} title={t("Click to rename")}
        className={`group/name flex max-w-full items-center gap-2 rounded-md text-left hover:text-link ${className ?? ""}`}>
        <span className="truncate">{value}</span>
        <Pencil className="h-3.5 w-3.5 shrink-0 opacity-0 transition group-hover/name:opacity-60" aria-hidden="true" />
      </button>
    );
  }
  const save = () => { if (draft.trim() && draft.trim() !== value) void onSave(draft.trim()).then((ok) => ok && setEditing(false)); else setEditing(false); };
  return (
    <span className="flex items-center gap-1">
      <input ref={ref} value={draft} aria-label={label} onChange={(e) => setDraft(e.target.value)}
        onKeyDown={(e) => { if (e.key === "Enter") save(); if (e.key === "Escape") setEditing(false); }}
        className={`min-w-0 flex-1 rounded-md border border-brand-600 bg-surface px-2 py-0.5 ${className ?? ""}`} />
      <IconButton label={t("Save")} onClick={save} disabled={busy}><Check /></IconButton>
      <IconButton label={t("Cancel")} onClick={() => setEditing(false)}><X /></IconButton>
    </span>
  );
}

/** Trash icon that asks once before deleting; explains instead when something still depends on the item. */
function ConfirmDelete({ label, busy, blocked, onConfirm }: { label: string; busy: boolean; blocked: string | null; onConfirm: () => Promise<boolean> }) {
  const t = useT();
  const [asking, setAsking] = useState(false);
  if (!asking) return <IconButton label={label} onClick={() => setAsking(true)}><Trash2 /></IconButton>;
  return (
    <span role="group" aria-label={label} className="flex items-center gap-1 rounded-lg border border-border bg-surface-raised px-2 py-1 text-xs shadow-sm">
      {blocked ? (
        <>
          <span>{blocked}</span>
          <IconButton label={t("Close")} onClick={() => setAsking(false)}><X /></IconButton>
        </>
      ) : (
        <>
          <span>{t("Delete?")}</span>
          <Button variant="danger" disabled={busy} onClick={() => void onConfirm().then(() => setAsking(false))}>{t("Yes")}</Button>
          <Button variant="ghost" onClick={() => setAsking(false)}>{t("No")}</Button>
        </>
      )}
    </span>
  );
}

function InlineCreate({ label, placeholder, busy, error, onSave, onCancel }: {
  label: string; placeholder: string; busy: boolean; error?: string; onSave: (v: string) => Promise<boolean>; onCancel: () => void;
}) {
  const t = useT();
  const [name, setName] = useState("");
  const errorId = useMemo(() => `err-${Math.random().toString(36).slice(2)}`, []);
  return (
    <form className="flex flex-wrap items-end gap-3 rounded-2xl border-2 border-brand-600/40 bg-surface-raised p-4 shadow-sm"
      onSubmit={(e) => { e.preventDefault(); if (name.trim()) void onSave(name.trim()); }}>
      <IconTile tone="indigo" solid size="lg"><Building2 /></IconTile>
      <div className="min-w-60 flex-1">
        <Field label={label}>
          <input autoFocus value={name} onChange={(e) => setName(e.target.value)} placeholder={placeholder} className={INPUT}
            aria-invalid={error ? true : undefined} aria-describedby={error ? errorId : undefined} />
        </Field>
        {error ? <p id={errorId} className="mt-1 text-sm text-danger-text">{error}</p> : null}
      </div>
      <Button type="submit" icon={<Check />} disabled={busy || !name.trim()}>{t("Add")}</Button>
      <Button variant="ghost" onClick={onCancel}>{t("Cancel")}</Button>
    </form>
  );
}

