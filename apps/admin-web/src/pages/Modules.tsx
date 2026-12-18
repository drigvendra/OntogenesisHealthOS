import { Alert, Badge, Button, IconTile, PageHeader, StatCard, toneSolid, type Tone } from "@healthos/ui-kit";
import {
  Blocks, Bot, CheckCircle2, CircleSlash, CreditCard, Eye, HeartPulse, Link2, Lock, Power, Server, ShieldCheck, Sparkles, Stethoscope, Toothbrush, Wrench,
} from "lucide-react";
import { useState, type ReactNode } from "react";
import { Link } from "react-router";
import { ApiError, post, type ActivationProblem, type ModuleStatus } from "../api";
import { QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";

const MODULES = "/api/core/modules";

/** How each known module looks in the store; anything else gets a neutral tile. */
const LOOK: [RegExp, ReactNode, Tone, string][] = [
  [/^clinicos/, <Stethoscope key="i" />, "teal", "Patients, appointments, visits, prescriptions, billing and reports."],
  [/dental/, <Toothbrush key="i" />, "blue", "Tooth chart, treatment stages, periodontal charting and dental recalls."],
  [/vision|eye/, <Eye key="i" />, "indigo", "Both-eye examinations, refraction and spectacle prescriptions."],
  [/general/, <HeartPulse key="i" />, "rose", "Vital signs and trends, diagnosis list and medical certificates."],
  [/^careops/, <ShieldCheck key="i" />, "violet", "Controlled documents and SOPs, deviations, CAPA and training."],
  [/^medtech/, <Wrench key="i" />, "amber", "Equipment register, maintenance and calibration."],
  [/^ai|assistant/, <Bot key="i" />, "green", "Answers from your own documents and drafts for a person to approve."],
  [/^bridge/, <Link2 key="i" />, "slate", "Connects two products so they can share work."],
];
export function moduleLook(id: string): [ReactNode, Tone, string] {
  const l = LOOK.find(([re]) => re.test(id));
  return l ? [l[1], l[2], l[3]] : [<Blocks key="i" />, "slate", ""];
}

const GROUPS: [string, string, (m: ModuleStatus) => boolean][] = [
  ["Products", "Complete applications for a kind of organization.", (m) => m.kind === "product"],
  ["Specialty packs", "Add to a product for a particular kind of practice.", (m) => m.kind === "pack" || m.kind === "specialty"],
  ["AI and connections", "Assistants and bridges between products.", (m) => m.kind !== "product" && m.kind !== "pack" && m.kind !== "specialty" && m.kind !== "platform"],
];

export function ModulesPage() {
  const t = useT();
  const modules = useApi<ModuleStatus[]>(MODULES);
  const s = useSubmit([MODULES, "/api/core/navigation?appName=admin-web", "/api/core/navigation"], t("Modules updated"));
  const [needs, setNeeds] = useState<{ moduleId: string; required: string[] } | null>(null);
  const nameOf = (id: string) => modules.data?.find((m) => m.id === id)?.displayName ?? id;

  async function enable(moduleId: string, includeDependencies: boolean) {
    setNeeds(null);
    try {
      await post(`${MODULES}/${moduleId}/enable`, { includeDependencies });
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        setNeeds({ moduleId, required: (e.body as ActivationProblem).required });
        return;
      }
      throw e;
    }
  }

  async function disable(moduleId: string) {
    try {
      await post(`${MODULES}/${moduleId}/disable`, {});
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) {
        const names = (e.body as ActivationProblem).required.map(nameOf);
        throw new ApiError(409, t("Disable {names} first: they depend on this module.", { names: names.join(", ") }));
      }
      throw e;
    }
  }

  const all = modules.data ?? [];
  const products = all.filter((m) => m.kind !== "platform");
  const platform = all.filter((m) => m.kind === "platform");

  return (
    <div className="space-y-6">
      <PageHeader icon={<Blocks />} tone="slate" illustration="settings" title={t("Modules")}
        description={t("Switch products and specialty packs on or off for your organization. Switching off hides a module; its records are kept and come back when it is switched on again.")}
        actions={<Link to="/organization/billing" className="inline-flex items-center gap-2 rounded-lg border border-border bg-surface-raised px-3 py-2 text-sm font-medium hover:bg-surface-sunken"><CreditCard className="h-4 w-4" aria-hidden="true" />{t("Plan & billing")}</Link>} />

      {modules.data ? (
        <div className="grid gap-4 sm:grid-cols-3">
          <StatCard icon={<Power />} tone="green" label={t("Switched on")} value={products.filter((m) => m.state === "Active").length} />
          <StatCard icon={<Lock />} tone="amber" label={t("Read-only (licence ended)")} value={products.filter((m) => m.state === "ReadOnly").length} />
          <StatCard icon={<CircleSlash />} tone="slate" label={t("Available")} value={products.filter((m) => !m.enabled).length} />
        </div>
      ) : null}

      {needs ? (
        <Alert tone="warning" title={t("Other modules must be switched on first")}>
          <p>{t("Enabling {name} also enables: {others}.", { name: nameOf(needs.moduleId), others: needs.required.filter((r) => r !== needs.moduleId).map(nameOf).join(", ") })}</p>
          <Button className="mt-2" onClick={() => void s.run(null, () => enable(needs.moduleId, true))}>{t("Enable all")}</Button>
        </Alert>
      ) : null}
      <SubmitError error={s.error} />
      <QueryState error={modules.error} isPending={modules.isPending} label={t("modules")} />
      {modules.data && products.length === 0 ? <p className="text-sm text-text-muted">{t("No product modules are installed in this deployment.")}</p> : null}

      {GROUPS.map(([title, blurb, test]) => {
        const items = products.filter(test);
        if (items.length === 0) return null;
        return (
          <section key={title} aria-label={t(title)} className="space-y-3">
            <div>
              <h2 className="text-lg font-semibold">{t(title)}</h2>
              <p className="text-sm text-text-muted">{t(blurb)}</p>
            </div>
            <ul className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
              {items.map((m) => <ModuleCard key={m.id} module={m} busy={s.busy}
                onEnable={() => void s.run(null, () => enable(m.id, false))} onDisable={() => void s.run(null, () => disable(m.id))} />)}
            </ul>
          </section>
        );
      })}

      {platform.length > 0 ? (
        <section aria-label={t("Platform services")} className="rounded-2xl border border-border bg-surface-raised p-5">
          <div className="flex items-center gap-3">
            <IconTile tone="slate"><Server /></IconTile>
            <div>
              <h2 className="font-semibold">{t("Platform services")}</h2>
              <p className="text-sm text-text-muted">{t("Always on, included with every plan.")}</p>
            </div>
          </div>
          <ul className="mt-3 flex flex-wrap gap-2">
            {platform.map((m) => (
              <li key={m.id} className="inline-flex items-center gap-1.5 rounded-full border border-border bg-surface px-3 py-1 text-sm">
                <CheckCircle2 className="h-3.5 w-3.5 text-success-text" aria-hidden="true" />{m.displayName}
              </li>
            ))}
          </ul>
        </section>
      ) : null}
    </div>
  );
}

function ModuleCard({ module: m, busy, onEnable, onDisable }: { module: ModuleStatus; busy: boolean; onEnable: () => void; onDisable: () => void }) {
  const t = useT();
  const [icon, tone, blurb] = moduleLook(m.id);
  const on = m.state === "Active";
  return (
    <li aria-label={m.displayName}
      className={`flex flex-col overflow-hidden rounded-xl border bg-surface-raised shadow-sm transition hover:shadow-md ${on ? "border-border" : "border-dashed border-border"}`}>
      <div className={`h-1.5 ${on ? toneSolid[tone] : "bg-border"}`} aria-hidden="true" />
      <div className="flex flex-1 flex-col p-4">
        <div className="flex items-start gap-3">
          <IconTile tone={tone} solid={on} size="lg">{icon}</IconTile>
          <div className="min-w-0 flex-1">
            <p className="font-semibold">{m.displayName}</p>
            <p className="font-mono text-xs text-text-muted">{m.id} · v{m.version}</p>
          </div>
          <Badge tone={on ? "success" : m.state === "ReadOnly" ? "warning" : "neutral"}>
            {on ? t("On") : m.state === "ReadOnly" ? t("Read-only") : t("Off")}
          </Badge>
        </div>
        {blurb ? <p className="mt-3 text-sm text-text-muted">{t(blurb)}</p> : null}
        {m.reasons.length > 0 ? (
          <ul className="mt-3 space-y-1 text-xs">
            {m.reasons.map((r) => (
              <li key={r.code + r.message} className="flex items-start gap-1.5"><Sparkles className="mt-0.5 h-3 w-3 shrink-0 text-text-muted" aria-hidden="true" />{r.message}</li>
            ))}
          </ul>
        ) : null}
        <div className="mt-auto flex items-center justify-between gap-2 pt-4">
          {m.licenseFeature ? <span className="inline-flex items-center gap-1 text-xs text-text-muted"><Lock className="h-3 w-3" aria-hidden="true" />{m.licenseFeature}</span> : <span />}
          {m.enabled
            ? <Button variant="secondary" icon={<Power />} disabled={busy} onClick={onDisable}>{t("Disable")}</Button>
            : <Button icon={<Power />} disabled={busy} onClick={onEnable}>{t("Enable")}</Button>}
        </div>
      </div>
    </li>
  );
}
