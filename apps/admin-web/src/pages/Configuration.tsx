import { Badge, Button, IconTile, PageHeader, StatCard, type Tone } from "@healthos/ui-kit";
import {
  ArrowDown, Bot, CalendarCheck, Check, CheckCircle2, FileCog, FileText, GitCommitVertical, Globe, History, Layers, Lock, PenLine, Receipt, RotateCcw, Send,
  SlidersHorizontal, Stethoscope, Workflow, X,
} from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { post, type DefinitionSummary, type Draft, type ResolvedSetting, type Role, type SettingDefinition, type Site, type Snapshot } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { usePermissions } from "../Shell";

const BASE = "/api/core/configuration";
const show = (v: unknown): string => (typeof v === "boolean" ? (v ? "Yes" : "No") : typeof v === "string" ? v : JSON.stringify(v));

/** Setting areas by key prefix, with an icon and colour so the page scans quickly. */
const AREAS: Record<string, [string, ReactNode, Tone]> = {
  billing: ["Billing and tax", <Receipt key="i" />, "green"], invoice: ["Billing and tax", <Receipt key="i" />, "green"], tax: ["Billing and tax", <Receipt key="i" />, "green"],
  booking: ["Online booking", <CalendarCheck key="i" />, "blue"], appointments: ["Appointments", <CalendarCheck key="i" />, "blue"],
  documents: ["Documents and printing", <FileText key="i" />, "amber"], print: ["Documents and printing", <FileText key="i" />, "amber"],
  ai: ["AI assistant", <Bot key="i" />, "violet"], clinic: ["Clinic", <Stethoscope key="i" />, "teal"], clinicos: ["Clinic", <Stethoscope key="i" />, "teal"],
  locale: ["Language and region", <Globe key="i" />, "indigo"], region: ["Language and region", <Globe key="i" />, "indigo"],
  workflows: ["Workflows", <Workflow key="i" />, "rose"],
};
const areaOf = (key: string): [string, ReactNode, Tone] => {
  const p = key.split(".")[0]!;
  return AREAS[p] ?? [p.charAt(0).toUpperCase() + p.slice(1), <SlidersHorizontal key="i" />, "slate"];
};
const LEVEL_TONE: Record<string, string> = {
  Default: "bg-slate-50 text-slate-700", Platform: "bg-slate-50 text-slate-700", Country: "bg-indigo-50 text-indigo-700", Industry: "bg-violet-50 text-violet-700",
  Organization: "bg-teal-50 text-teal-700", Site: "bg-blue-50 text-blue-700", Role: "bg-amber-50 text-amber-700", User: "bg-rose-50 text-rose-700",
};
const levelChip = (scope: string) => LEVEL_TONE[scope] ?? "bg-surface-sunken text-text";
const TENANT_SCOPES = ["Organization", "Site", "Role", "User"];

export function ConfigurationPage() {
  const t = useT();
  const { can } = usePermissions(true);
  const perms = { edit: can("core.configuration.drafts.edit"), approve: can("core.configuration.drafts.approve"), publish: can("core.configuration.snapshots.publish") };
  const effective = useApi<ResolvedSetting[]>(`${BASE}/effective`);
  const definitions = useApi<SettingDefinition[]>(`${BASE}/definitions`);
  const drafts = useApi<Draft[]>(`${BASE}/drafts`);
  const snapshots = useApi<Snapshot[]>(`${BASE}/snapshots`);
  const forms = useApi<DefinitionSummary[]>(`${BASE}/forms`);
  const workflows = useApi<DefinitionSummary[]>(`${BASE}/workflows`);
  const [query, setQuery] = useState("");

  const groups = useMemo(() => {
    const m = new Map<string, ResolvedSetting[]>();
    for (const s of effective.data ?? []) {
      const def = definitions.data?.find((d) => d.key === s.key);
      if (query && !`${s.key} ${def?.description ?? ""} ${show(s.value)}`.toLowerCase().includes(query.toLowerCase())) continue;
      const [area] = areaOf(s.key);
      m.set(area, [...(m.get(area) ?? []), s]);
    }
    return [...m.entries()];
  }, [effective.data, definitions.data, query]);
  const pending = (drafts.data ?? []).filter((d) => d.status !== "published");
  const definitionsList = [...(forms.data ?? []).map((f) => ({ ...f, kind: "Form" })), ...(workflows.data ?? []).map((w) => ({ ...w, kind: "Workflow" }))];

  return (
    <div className="space-y-6">
      <PageHeader icon={<FileCog />} tone="slate" illustration="settings" title={t("Configuration")}
        description={t("How HealthOS behaves for your organization. Values come from your country and industry profile and can be refined for the organization, a site, a role or a person. Changes go draft → approved → published, and every version can be rolled back.")} />

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <StatCard icon={<SlidersHorizontal />} tone="slate" label={t("Settings")} value={effective.data?.length ?? 0} />
        <StatCard icon={<PenLine />} tone="amber" label={t("Changes waiting")} value={pending.length} />
        <StatCard icon={<History />} tone="indigo" label={t("Published versions")} value={snapshots.data?.length ?? 0} />
        <StatCard icon={<Layers />} tone="teal" label={t("Forms and workflows")} value={definitionsList.length} />
      </div>

      <section aria-labelledby="settings-h" className="space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="settings-h" className="text-lg font-semibold">{t("Settings that apply to you")}</h2>
          <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t("Search settings")} aria-label={t("Search settings")}
            className="w-full rounded-lg border border-border bg-surface-raised px-3 py-2 text-sm sm:w-72" />
        </div>
        <QueryState error={effective.error} isPending={effective.isPending} label={t("settings")} />
        {groups.map(([area, settings]) => {
          const [, icon, tone] = areaOf(settings[0]!.key);
          return (
            <div key={area} className="rounded-2xl border border-border bg-surface-raised p-4 shadow-sm">
              <h3 className="mb-3 flex items-center gap-2 font-semibold"><IconTile tone={tone} size="sm">{icon}</IconTile>{t(area)}<span className="text-sm font-normal text-text-muted">· {settings.length}</span></h3>
              <ul className="grid gap-3 lg:grid-cols-2">
                {settings.map((s) => <SettingTile key={s.key} setting={s} def={definitions.data?.find((d) => d.key === s.key)} manage={perms.edit} />)}
              </ul>
            </div>
          );
        })}
      </section>

      <section aria-labelledby="changes-h" className="space-y-3">
        <h2 id="changes-h" className="text-lg font-semibold">{t("Changes")}</h2>
        <Pipeline drafts={drafts.data ?? []} perms={perms} />
      </section>

      <div className="grid gap-6 lg:grid-cols-2">
        <section aria-labelledby="versions-h" className="rounded-2xl border border-border bg-surface-raised p-4 shadow-sm">
          <h2 id="versions-h" className="mb-3 flex items-center gap-2 font-semibold"><IconTile tone="indigo" size="sm"><History /></IconTile>{t("Published versions")}</h2>
          <Versions snapshots={snapshots.data ?? []} manage={perms.publish} />
        </section>
        <section aria-labelledby="defs-h" className="rounded-2xl border border-border bg-surface-raised p-4 shadow-sm">
          <h2 id="defs-h" className="mb-1 flex items-center gap-2 font-semibold"><IconTile tone="teal" size="sm"><Layers /></IconTile>{t("Forms and workflows")}</h2>
          <p className="mb-3 text-sm text-text-muted">{t("Records keep the version they were created with.")}</p>
          {definitionsList.length === 0 ? <p className="text-sm text-text-muted">{t("None yet. They come with onboarding templates or are published by administrators.")}</p> : (
            <ul className="space-y-2">
              {definitionsList.map((d) => (
                <li key={d.kind + d.code} className="flex items-center gap-3 rounded-lg border border-border p-2.5">
                  <IconTile tone={d.kind === "Form" ? "amber" : "rose"} size="sm">{d.kind === "Form" ? <FileText /> : <Workflow />}</IconTile>
                  <div className="min-w-0 flex-1">
                    <p className="truncate text-sm font-medium">{d.title}</p>
                    <p className="text-xs text-text-muted">{d.kind === "Form" ? t("Form") : t("Workflow")} · {d.source} · {formatDate(d.createdAt)}</p>
                  </div>
                  <span className="rounded-md bg-surface-sunken px-2 py-0.5 font-mono text-xs">v{d.version}</span>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
    </div>
  );
}

function SettingTile({ setting: s, def, manage }: { setting: ResolvedSetting; def?: SettingDefinition; manage: boolean }) {
  const t = useT();
  const [mode, setMode] = useState<"view" | "why" | "edit">("view");
  const locked = s.lockedAt !== null;
  return (
    <li className="rounded-xl border border-border bg-surface p-3">
      <div className="flex items-start gap-3">
        <div className="min-w-0 flex-1">
          <p className="text-sm font-medium">{def?.description ?? s.key}</p>
          <p className="font-mono text-xs text-text-muted">{s.key}</p>
        </div>
        <div className="text-right">
          <p className="text-lg font-semibold tabular-nums">{show(s.value)}{def?.unit ? <span className="ml-1 text-xs font-normal text-text-muted">{def.unit}</span> : null}</p>
          <span className={`inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-xs font-medium ${levelChip(s.source)}`}>
            {locked ? <Lock className="h-3 w-3" aria-hidden="true" /> : null}{t(s.source)}{s.sourceKey && s.sourceKey !== "default" && s.sourceKey !== "*" ? ` · ${s.sourceKey}` : ""}
          </span>
        </div>
      </div>
      {s.problems.length > 0 ? <p className="mt-2 text-xs text-warning-text">{s.problems.join(" ")}</p> : null}
      <div className="mt-2 flex gap-2">
        <Button variant="ghost" aria-expanded={mode === "why"} onClick={() => setMode(mode === "why" ? "view" : "why")}>{mode === "why" ? t("Hide") : t("Why this value?")}</Button>
        {manage && def && !locked ? <Button variant="ghost" icon={<PenLine />} onClick={() => setMode(mode === "edit" ? "view" : "edit")}>{t("Change")}</Button> : null}
        {locked ? <span className="self-center text-xs text-text-muted">{t("Locked at {level}", { level: s.lockedAt ?? "" })}</span> : null}
      </div>
      {mode === "why" ? (
        <ol className="mt-3 space-y-0" aria-label={t("Where the value comes from")}>
          {s.trace.map((step, i) => (
            <li key={i}>
              {i > 0 ? <ArrowDown className="ml-3 h-3 w-3 text-text-muted" aria-hidden="true" /> : null}
              <span className={`inline-flex items-center gap-2 rounded-lg px-2.5 py-1 text-xs ${levelChip(step.scope)} ${i === s.trace.length - 1 ? "ring-2 ring-brand-600/40" : ""}`}>
                <strong>{t(step.scope)}{step.scopeKey ? ` ${step.scopeKey}` : ""}</strong>{step.effect}{step.value ? ` → ${step.value}` : ""}
              </span>
            </li>
          ))}
        </ol>
      ) : null}
      {mode === "edit" && def ? <ChangeForm def={def} current={s.value} onDone={() => setMode("view")} /> : null}
    </li>
  );
}

/** A typed editor for one setting that creates a draft (approval and publishing happen below). */
function ChangeForm({ def, current, onDone }: { def: SettingDefinition; current: unknown; onDone: () => void }) {
  const t = useT();
  const scopes = TENANT_SCOPES.filter((x) => def.allowedScopes.includes(x));
  const [scope, setScope] = useState(scopes[0] ?? "Organization");
  const [scopeKey, setScopeKey] = useState("*");
  const [value, setValue] = useState(show(current));
  const [summary, setSummary] = useState("");
  const sites = useApi<Site[]>(scope === "Site" ? "/api/core/tenancy/sites" : null);
  const roles = useApi<Role[]>(scope === "Role" ? "/api/core/identity/roles" : null);
  const s = useSubmit([`${BASE}/drafts`], t("Draft created: approve and publish it below"));
  const parse = (v: string): unknown => (def.type === "Integer" || def.type === "Decimal" ? Number(v) : def.type === "Boolean" ? v === "Yes" || v === "true" : v);
  const input = "w-full rounded-lg border border-border bg-surface-raised px-2.5 py-1.5 text-sm";

  return (
    <form className="mt-3 grid gap-2 rounded-lg border border-brand-600/40 bg-surface-raised p-3 sm:grid-cols-2"
      onSubmit={(e) => void s.run(e, () => post(`${BASE}/drafts`, { summary, entries: [{ key: def.key, scope, scopeKey: scope === "Organization" ? "*" : scopeKey, value: parse(value) }] })).then((ok) => ok && onDone())}>
      <label className="text-sm"><span className="mb-1 block font-medium">{t("New value")}{def.unit ? ` (${def.unit})` : ""}</span>
        {def.type === "Boolean" ? (
          <select className={input} value={value === "true" ? "Yes" : value === "false" ? "No" : value} onChange={(e) => setValue(e.target.value)}><option>Yes</option><option>No</option></select>
        ) : def.options?.length ? (
          <select className={input} value={value} onChange={(e) => setValue(e.target.value)}>{def.options.map((o) => <option key={o}>{o}</option>)}</select>
        ) : (
          <input className={input} required value={value} onChange={(e) => setValue(e.target.value)} type={def.type === "Integer" || def.type === "Decimal" ? "number" : "text"}
            min={def.min} max={def.max} step={def.type === "Decimal" ? "any" : undefined} />
        )}
        {s.field("value") ? <span className="mt-1 block text-xs text-danger-text">{s.field("value")}</span> : null}
      </label>
      <label className="text-sm"><span className="mb-1 block font-medium">{t("For")}</span>
        <select className={input} value={scope} onChange={(e) => { setScope(e.target.value); setScopeKey(e.target.value === "Organization" ? "*" : ""); }}>
          {scopes.map((x) => <option key={x} value={x}>{x === "Organization" ? t("The whole organization") : t(`One ${x.toLowerCase()}`)}</option>)}
        </select>
      </label>
      {scope === "Site" ? (
        <label className="text-sm"><span className="mb-1 block font-medium">{t("Site")}</span>
          <select className={input} required value={scopeKey} onChange={(e) => setScopeKey(e.target.value)}>
            <option value="">—</option>{sites.data?.map((x) => <option key={x.id} value={x.code}>{x.name}</option>)}
          </select>
        </label>
      ) : scope === "Role" ? (
        <label className="text-sm"><span className="mb-1 block font-medium">{t("Role")}</span>
          <select className={input} required value={scopeKey} onChange={(e) => setScopeKey(e.target.value)}>
            <option value="">—</option>{roles.data?.map((x) => <option key={x.id} value={x.code}>{x.name}</option>)}
          </select>
        </label>
      ) : scope === "User" ? (
        <label className="text-sm"><span className="mb-1 block font-medium">{t("User id")}</span><input className={input} required value={scopeKey} onChange={(e) => setScopeKey(e.target.value)} /></label>
      ) : null}
      <label className="text-sm sm:col-span-2"><span className="mb-1 block font-medium">{t("Reason for change")}</span>
        <input className={input} required value={summary} onChange={(e) => setSummary(e.target.value)} placeholder={t("e.g. New GST rate from April")} />
      </label>
      <div className="flex gap-2 sm:col-span-2">
        <Button type="submit" icon={<Check />} disabled={s.busy}>{t("Create draft")}</Button>
        <Button variant="ghost" icon={<X />} onClick={onDone}>{t("Cancel")}</Button>
      </div>
      <div className="sm:col-span-2"><SubmitError error={s.error} /></div>
    </form>
  );
}

const STAGES: [string, string, Tone, ReactNode][] = [
  ["draft", "Draft", "amber", <PenLine key="i" />],
  ["approved", "Approved", "blue", <CheckCircle2 key="i" />],
  ["published", "Published", "green", <Send key="i" />],
];

function Pipeline({ drafts, perms }: { drafts: Draft[]; perms: { approve: boolean; publish: boolean } }) {
  const t = useT();
  const s = useSubmit([`${BASE}/drafts`, `${BASE}/snapshots`, `${BASE}/effective`], t("Configuration updated"));
  return (
    <>
      <div className="grid gap-4 md:grid-cols-3">
        {STAGES.map(([status, label, tone, icon]) => {
          const items = drafts.filter((d) => d.status === status).slice(0, status === "published" ? 5 : undefined);
          return (
            <div key={status} className="rounded-2xl border border-border bg-surface-sunken/50 p-3">
              <h3 className="mb-3 flex items-center gap-2 text-sm font-semibold"><IconTile tone={tone} size="sm">{icon}</IconTile>{t(label)}<span className="font-normal text-text-muted">· {drafts.filter((d) => d.status === status).length}</span></h3>
              {items.length === 0 ? <p className="px-1 text-xs text-text-muted">{t("Nothing here.")}</p> : (
                <ul className="space-y-2">
                  {items.map((d) => (
                    <li key={d.id} className="rounded-xl border border-border bg-surface-raised p-3 shadow-sm">
                      <p className="text-sm font-medium">{d.summary}</p>
                      <ul className="mt-1 space-y-0.5">
                        {d.entries.map((e) => <li key={e.key + e.scope + e.scopeKey} className="text-xs text-text-muted"><span className="font-mono">{e.key}</span> → <strong className="text-text">{show(e.value)}</strong> · {t(e.scope)}{e.scopeKey !== "*" ? ` ${e.scopeKey}` : ""}</li>)}
                      </ul>
                      <div className="mt-2 flex items-center justify-between gap-2">
                        <span className="text-xs text-text-muted">{formatDate(d.createdAt)}</span>
                        {perms.approve && d.status === "draft" ? <Button variant="secondary" icon={<CheckCircle2 />} disabled={s.busy} onClick={() => void s.run(null, () => post(`${BASE}/drafts/${d.id}/approve`, {}))}>{t("Approve")}</Button> : null}
                        {perms.publish && d.status === "approved" ? <Button icon={<Send />} disabled={s.busy} onClick={() => void s.run(null, () => post(`${BASE}/drafts/${d.id}/publish`, {}))}>{t("Publish")}</Button> : null}
                        {d.status === "published" ? <Badge tone="success">{t("Live")}</Badge> : null}
                      </div>
                    </li>
                  ))}
                </ul>
              )}
            </div>
          );
        })}
      </div>
      <SubmitError error={s.error} />
    </>
  );
}

function Versions({ snapshots, manage }: { snapshots: Snapshot[]; manage: boolean }) {
  const t = useT();
  const s = useSubmit([`${BASE}/snapshots`, `${BASE}/effective`, `${BASE}/drafts`], t("Rolled back"));
  const [asking, setAsking] = useState<number | null>(null);
  if (snapshots.length === 0) return <p className="text-sm text-text-muted">{t("Nothing published yet: profile defaults apply.")}</p>;
  const latest = Math.max(...snapshots.map((x) => x.version));
  return (
    <>
      <ol className="relative space-y-3 border-l-2 border-border pl-5">
        {[...snapshots].sort((a, b) => b.version - a.version).map((x) => (
          <li key={x.version} className="relative">
            <GitCommitVertical className={`absolute -left-[31px] top-0.5 h-5 w-5 rounded-full bg-surface-raised ${x.version === latest ? "text-link" : "text-text-muted"}`} aria-hidden="true" />
            <div className="flex flex-wrap items-center gap-2">
              <span className="font-mono text-sm font-semibold">v{x.version}</span>
              {x.version === latest ? <Badge tone="success">{t("Current")}</Badge> : null}
              {x.rolledBackTo !== null ? <Badge tone="warning">{t("Rollback to v{v}", { v: x.rolledBackTo })}</Badge> : null}
              <span className="text-xs text-text-muted">{t("{n} setting(s)", { n: x.entryCount })} · {formatDate(x.createdAt)}</span>
            </div>
            {manage && x.version === latest && x.version > 0 ? (
              asking === x.version ? (
                <span className="mt-1 flex flex-wrap items-center gap-2 text-xs">
                  {t("Go back to v{v}?", { v: x.version - 1 })}
                  <Button variant="danger" disabled={s.busy} onClick={() => void s.run(null, () => post(`${BASE}/rollback`, { toVersion: x.version - 1 })).then(() => setAsking(null))}>{t("Roll back")}</Button>
                  <Button variant="ghost" onClick={() => setAsking(null)}>{t("Cancel")}</Button>
                </span>
              ) : <Button variant="ghost" icon={<RotateCcw />} onClick={() => setAsking(x.version)}>{t("Roll back to v{v}", { v: x.version - 1 })}</Button>
            ) : null}
          </li>
        ))}
      </ol>
      <SubmitError error={s.error} />
    </>
  );
}
