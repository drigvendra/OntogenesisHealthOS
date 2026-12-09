import { Alert, Card } from "@healthos/ui-kit";
import { CheckCircle2, Circle, ListChecks } from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { useApi } from "../common";
import { useT } from "../i18n";

export interface SetupStep { key: string; title: string; description: string; done: boolean; href: string; permission: string | null; detail: string | null; optional: boolean }
export interface SetupGroup { moduleId: string; moduleName: string; steps: SetupStep[] }
export interface SetupChecklist { required: number; completed: number; groups: SetupGroup[] }

const SETUP = "/api/core/setup";

function Progress({ done, total, label }: { done: number; total: number; label: string }) {
  return (
    <div className="h-2 overflow-hidden rounded-full bg-surface-sunken" role="progressbar" aria-valuenow={done} aria-valuemin={0} aria-valuemax={total} aria-label={label}>
      <div className="h-full rounded-full bg-brand-600 transition-all" style={{ width: `${total ? (done / total) * 100 : 100}%` }} />
    </div>
  );
}

/**
 * The organization's setup checklist. Each step is judged by the module that owns the data (never ticked by hand), only
 * modules active here contribute, and only steps this person may act on are listed.
 */
export function SetupChecklistCard() {
  const t = useT();
  const q = useApi<SetupChecklist>(SETUP);
  const [showAll, setShowAll] = useState(false);
  const c = q.data;
  if (q.error) return <Alert tone="danger" title={t("Could not load the setup checklist")}>{q.error instanceof Error ? q.error.message : null}</Alert>;
  if (!c) return <p role="status">{t("Loading setup checklist…")}</p>;
  if (c.groups.length === 0) return null;

  const complete = c.completed >= c.required;
  const open = !complete || showAll;
  return (
    <Card
      title={complete ? t("Setup complete") : t("Set up your organization")}
      description={t("{done} of {total} steps done. Steps tick themselves off as the work is done.", { done: c.completed, total: c.required })}
      icon={<ListChecks />} tone="indigo"
      actions={complete ? (
        <button type="button" className="text-sm font-medium text-link hover:underline" aria-expanded={open} onClick={() => setShowAll((v) => !v)}>
          {open ? t("Hide steps") : t("Show steps")}
        </button>
      ) : null}
    >
      <Progress done={c.completed} total={c.required} label={t("Setup progress")} />
      {open ? (
        <div className="mt-5 space-y-6">
          {c.groups.map((g) => (
            <section key={g.moduleId} aria-label={g.moduleName}>
              <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-text-muted">{g.moduleName}</h3>
              <ul className="divide-y divide-border rounded-lg border border-border">
                {g.steps.map((s) => (
                  <li key={s.key} className="flex items-start gap-3 p-3">
                    {s.done
                      ? <CheckCircle2 className="mt-0.5 h-5 w-5 shrink-0 text-success-text" aria-label={t("Done")} />
                      : <Circle className="mt-0.5 h-5 w-5 shrink-0 text-text-muted" aria-label={t("To do")} />}
                    <div className="min-w-0 flex-1">
                      <p className="flex flex-wrap items-center gap-2">
                        <Link to={s.href} className={`font-medium hover:text-link hover:underline ${s.done ? "text-text-muted" : ""}`}>{s.title}</Link>
                        {s.optional ? <span className="rounded-full bg-surface-sunken px-2 py-0.5 text-xs text-text-muted">{t("Optional")}</span> : null}
                      </p>
                      <p className="text-sm text-text-muted">{s.description}</p>
                      {s.detail ? <p className="mt-1 text-xs text-text-muted">{s.detail}</p> : null}
                    </div>
                    {!s.done ? (
                      <Link to={s.href} className="shrink-0 rounded-md border border-border px-3 py-1 text-sm font-medium hover:border-brand-600 hover:text-link" aria-label={`${t("Open")}: ${s.title}`}>
                        {t("Open")}
                      </Link>
                    ) : null}
                  </li>
                ))}
              </ul>
            </section>
          ))}
        </div>
      ) : null}
    </Card>
  );
}

/** A short reminder on work pages while setup steps this person can do are still open. */
export function SetupBanner() {
  const t = useT();
  const q = useApi<SetupChecklist>(SETUP);
  const c = q.data;
  if (!c || c.completed >= c.required) return null;
  const next = c.groups.flatMap((g) => g.steps).find((s) => !s.done && !s.optional);
  return (
    <Alert tone="info" title={t("Finish setting up: {done} of {total} steps done", { done: c.completed, total: c.required })}>
      <div className="mt-2 space-y-2">
        <Progress done={c.completed} total={c.required} label={t("Setup progress")} />
        <p className="text-sm">
          {next ? <>{t("Next:")} <Link to={next.href} className="font-medium underline">{next.title}</Link> · </> : null}
          <Link to="/" className="font-medium underline">{t("See all steps")}</Link>
        </p>
      </div>
    </Alert>
  );
}
