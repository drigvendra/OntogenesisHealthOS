import { Alert, Button, Card, IconTile, SelectField, type Tone } from "@healthos/ui-kit";
import { Blocks, Building2, CheckCircle2, CircleDashed, Eye, FileText, HeartPulse, Rocket, ShieldCheck, Stethoscope, Toothbrush, Users, Workflow, Wrench, XCircle } from "lucide-react";
import { useState, type ReactNode } from "react";
import { ApiError, post, type ConfigProfile, type OnboardingResult, type OnboardingTemplate } from "../api";
import { useApi } from "../common";
import { useT } from "../i18n";

/** A recognisable picture for each kind of customer profile. */
const LOOK: [RegExp, ReactNode, Tone][] = [
  [/dental/, <Toothbrush key="i" />, "blue"], [/eye|vision/, <Eye key="i" />, "indigo"], [/general|gp|family/, <HeartPulse key="i" />, "rose"],
  [/quality|careops|lab|manufactur/, <ShieldCheck key="i" />, "violet"], [/medtech|equipment/, <Wrench key="i" />, "amber"],
  [/hospital/, <Building2 key="i" />, "teal"], [/clinic/, <Stethoscope key="i" />, "teal"],
];
const lookOf = (t: OnboardingTemplate): [ReactNode, Tone] => {
  const key = `${t.code} ${t.industry} ${t.specialty ?? ""}`.toLowerCase();
  const l = LOOK.find(([re]) => re.test(key));
  return l ? [l[1], l[2]] : [<Blocks key="i" />, "slate"];
};
const STEP_ICON: Record<string, ReactNode> = { module: <Blocks key="i" />, role: <Users key="i" />, form: <FileText key="i" />, workflow: <Workflow key="i" /> };

/** Onboarding wizard: pick a profile and country → preview the plan → apply (spec §8 admin flow). */
export function OnboardingWizard({ tenantId }: { tenantId: string }) {
  const t = useT();
  const templates = useApi<OnboardingTemplate[]>("/api/platform/onboarding/templates");
  const profiles = useApi<ConfigProfile[]>("/api/platform/configuration/profiles");
  const [template, setTemplate] = useState("");
  const [country, setCountry] = useState("IN");
  const [result, setResult] = useState<OnboardingResult | null>(null);
  const [applied, setApplied] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const chosen = templates.data?.find((x) => x.code === (template || templates.data?.[0]?.code));
  const countries = profiles.data?.filter((p) => p.scope === "Country") ?? [];

  async function run(action: "preview" | "apply") {
    if (!chosen) return;
    setBusy(true);
    setError(null);
    try {
      setResult(await post<OnboardingResult>(`/api/platform/tenants/${tenantId}/onboarding/${action}`, { template: chosen.code, country, trialDays: 30 }));
      setApplied(action === "apply");
    } catch (e) {
      if (e instanceof ApiError && e.status === 422) setResult(e.body as OnboardingResult);
      else setError(e instanceof Error ? e.message : t("Something went wrong."));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card title={t("Onboarding")} icon={<Rocket />} tone="teal" description={t("Set the organization up from a ready-made profile: modules, roles, forms and workflows, with a 30-day trial licence.")}>
      <fieldset>
        <legend className="mb-2 text-sm font-semibold">{t("1. Customer profile")}</legend>
        <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3">
          {templates.data?.map((x) => {
            const [icon, tone] = lookOf(x);
            const on = chosen?.code === x.code;
            return (
              <label key={x.code} className={`flex cursor-pointer flex-col rounded-xl border p-3 transition ${on ? "border-brand-600 ring-2 ring-brand-600/30" : "border-border hover:bg-surface-sunken/60"}`}>
                <input type="radio" name="template" value={x.code} checked={on} className="sr-only" onChange={() => { setTemplate(x.code); setResult(null); setApplied(false); }} />
                <span className="flex items-center gap-3">
                  <IconTile tone={tone} solid={on}>{icon}</IconTile>
                  <span className="min-w-0 flex-1 font-semibold">{x.displayName}</span>
                  {on ? <CheckCircle2 className="h-4 w-4 text-link" aria-hidden="true" /> : null}
                </span>
                <span className="mt-2 text-sm text-text-muted">{x.description}</span>
                <span className="mt-2 flex flex-wrap gap-1 text-xs">
                  <span className="rounded-md bg-surface-sunken px-1.5 py-0.5">{t("{n} module(s)", { n: x.modules.length })}</span>
                  <span className="rounded-md bg-surface-sunken px-1.5 py-0.5">{t("{n} role(s)", { n: x.roles.length })}</span>
                  <span className="rounded-md bg-surface-sunken px-1.5 py-0.5">{t("{n} form(s)", { n: x.forms })}</span>
                  <span className="rounded-md bg-surface-sunken px-1.5 py-0.5">{t("{n} workflow(s)", { n: x.workflows })}</span>
                </span>
              </label>
            );
          })}
        </div>
      </fieldset>
      <div className="mt-4 grid gap-3 sm:max-w-xs">
        <SelectField label={t("2. Country / region")} value={country} onChange={(e) => { setCountry(e.target.value); setResult(null); setApplied(false); }}>
          {countries.map((c) => <option key={c.key} value={c.key}>{c.displayName}</option>)}
        </SelectField>
      </div>
      <div className="mt-4 flex flex-wrap items-center gap-3">
        <Button variant="secondary" icon={<Eye />} disabled={busy || !chosen} onClick={() => void run("preview")}>{t("Preview")}</Button>
        <Button icon={<Rocket />} disabled={busy || !result?.succeeded || applied} onClick={() => void run("apply")}>{t("Apply")}</Button>
        <span className="text-xs text-text-muted">{t("3. Preview shows every step first; nothing changes until you apply.")}</span>
      </div>
      {error ? <div className="mt-3"><Alert tone="danger" title={error} /></div> : null}
      {result ? (
        <div className="mt-4 space-y-3">
          {result.problems.length > 0 ? (
            <Alert tone="danger" title={t("This profile cannot be applied")}>
              <ul className="list-disc pl-5">{result.problems.map((p) => <li key={p}>{p}</li>)}</ul>
            </Alert>
          ) : applied ? <Alert tone="success" title={t("Onboarding applied. Appoint a tenant administrator to hand over.")} /> : null}
          <ul className="grid gap-2 sm:grid-cols-2" aria-label={t("Onboarding steps")}>
            {result.steps.map((s) => (
              <li key={s.kind + s.item} className="flex items-start gap-3 rounded-lg border border-border bg-surface p-2.5">
                <IconTile tone={s.status === "done" ? "green" : s.status === "failed" ? "rose" : "slate"} size="sm">{STEP_ICON[s.kind] ?? <Blocks />}</IconTile>
                <div className="min-w-0 flex-1">
                  <p className="truncate text-sm font-medium">{s.item}</p>
                  <p className="text-xs capitalize text-text-muted">{s.kind}{s.detail ? ` · ${s.detail}` : ""}</p>
                </div>
                {s.status === "done" ? <CheckCircle2 className="h-4 w-4 text-success-text" aria-label={t("done")} />
                  : s.status === "failed" ? <XCircle className="h-4 w-4 text-danger-text" aria-label={t("failed")} />
                  : <CircleDashed className="h-4 w-4 text-text-muted" aria-label={t("planned")} />}
              </li>
            ))}
          </ul>
        </div>
      ) : null}
    </Card>
  );
}
