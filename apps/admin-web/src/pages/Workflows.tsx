import { Alert, Badge, Button, Card, EmptyState, HelpPanel, PageHeader, SelectField, StatCard, TextField } from "@healthos/ui-kit";
import { AlarmClock, ArrowLeft, CheckCircle2, GitBranch, History, ListChecks, PenLine, Play, Workflow } from "lucide-react";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { loginUrl, post, type AvailableTransition, type DefinitionSummary, type WorkflowInstance, type WorkflowSummary } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";

const INSTANCES = "/api/core/workflows/instances";
const OVERDUE = "/api/core/workflows/overdue";

function StateBadge({ w }: { w: WorkflowSummary }) {
  if (w.completed) return <Badge tone="success">{w.state}</Badge>;
  if (w.overdue) return <Badge tone="danger">{w.state} · overdue</Badge>;
  return <Badge tone="info">{w.state}</Badge>;
}

/** Items as cards in one column per state, overdue first; completed items in their own column. */
function Board({ items }: { items: WorkflowSummary[] }) {
  const t = useT();
  const columns = new Map<string, WorkflowSummary[]>();
  for (const w of [...items].sort((a, b) => Number(b.overdue) - Number(a.overdue))) {
    const key = w.completed ? "__done" : w.state;
    columns.set(key, [...(columns.get(key) ?? []), w]);
  }
  const ordered = [...columns.entries()].sort(([a], [b]) => Number(a === "__done") - Number(b === "__done"));
  return (
    <div className="-mx-1 flex snap-x gap-3 overflow-x-auto px-1 pb-2">
      {ordered.map(([state, list], i) => (
        <section key={state} aria-label={state === "__done" ? t("Completed") : state} className="w-64 shrink-0 snap-start rounded-xl bg-surface-sunken/60 p-2">
          <h3 className="mb-2 flex items-center gap-2 px-1 text-xs font-semibold uppercase tracking-wide text-text-muted">
            <span className={`h-2 w-2 rounded-full ${state === "__done" ? "bg-green-600" : COLUMN_DOTS[i % COLUMN_DOTS.length]}`} aria-hidden="true" />
            {state === "__done" ? t("Completed") : state.replace(/-/g, " ")}<span className="font-normal">· {list.length}</span>
          </h3>
          <ul className="space-y-2">
            {list.map((w) => (
              <li key={w.id}>
                <Link to={w.subjectLink ?? `/workflows/${w.id}`}
                  className={`block rounded-lg border bg-surface-raised p-3 shadow-sm transition hover:-translate-y-0.5 hover:shadow-md ${w.overdue && !w.completed ? "border-danger-600/50" : "border-border"}`}>
                  <p className="truncate text-sm font-medium text-link">{w.subjectType} · {w.subjectId}</p>
                  <p className="mt-0.5 truncate text-xs text-text-muted">{w.definitionCode} v{w.definitionVersion}</p>
                  <p className={`mt-2 flex items-center gap-1 text-xs ${w.overdue && !w.completed ? "font-semibold text-danger-text" : "text-text-muted"}`}>
                    <AlarmClock className="h-3 w-3" aria-hidden="true" />
                    {w.completed ? t("Started {date}", { date: formatDate(w.createdAt) }) : w.overdue ? t("Overdue since {date}", { date: formatDate(w.dueAt) }) : w.dueAt ? t("Due {date}", { date: formatDate(w.dueAt) }) : t("No target time")}
                  </p>
                </Link>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </div>
  );
}
const COLUMN_DOTS = ["bg-indigo-600", "bg-amber-600", "bg-violet-600", "bg-blue-600", "bg-rose-600", "bg-teal-600"];

export function WorkflowsPage() {
  const t = useT();
  const [openOnly, setOpenOnly] = useState(true);
  const instances = useApi<WorkflowSummary[]>(`${INSTANCES}${openOnly ? "?open=true" : ""}`);
  const overdue = useApi<WorkflowSummary[]>(OVERDUE);
  const open = useApi<WorkflowSummary[]>(`${INSTANCES}?open=true`);

  return (
    <div className="space-y-6">
      <PageHeader icon={<Workflow />} tone="violet" title="Workflows"
        description="Items moving through your published workflows. Each step is checked against the workflow's rules, recorded permanently and written to the audit log." />

      <div className="grid gap-4 sm:grid-cols-2">
        <StatCard icon={<ListChecks />} tone="indigo" label="Open items" value={open.data ? open.data.length : "—"} />
        <StatCard icon={<AlarmClock />} label="Overdue" value={overdue.data ? overdue.data.length : "—"} hint="Past the target time of their current step" />
      </div>

      <div className="grid gap-6 lg:grid-cols-[minmax(0,1fr)_320px]">
        <Card title="Items" icon={<ListChecks />} tone="indigo"
          actions={<Button variant="secondary" onClick={() => setOpenOnly(!openOnly)}>{openOnly ? "Show completed too" : "Show open only"}</Button>}>
          <QueryState error={instances.error} isPending={instances.isPending} label="workflow items" />
          {instances.data && instances.data.length === 0 ? (
            <EmptyState illustration="chart" icon={<Workflow />} title={t("Nothing in progress")} description={t("Start a workflow with the form on this page.")} />
          ) : null}
          {instances.data && instances.data.length > 0 ? <Board items={instances.data} /> : null}
        </Card>
        <div className="space-y-6">
          <StartWorkflow />
          <HelpPanel title="How steps are controlled">
            Workflows are designed and published in Configuration. A step may need a permission, a different person from the previous
            step (four-eyes), conditions on the item's data, or an electronic signature. Signing asks you to sign in again with
            multi-factor authentication and to state what your signature means.
          </HelpPanel>
        </div>
      </div>
    </div>
  );
}

function StartWorkflow() {
  const definitions = useApi<DefinitionSummary[]>("/api/core/configuration/workflows/");
  const [code, setCode] = useState("");
  const [subjectType, setSubjectType] = useState("");
  const [subjectId, setSubjectId] = useState("");
  const navigate = useNavigate();
  const s = useSubmit([INSTANCES, `${INSTANCES}?open=true`], "Workflow started");

  if (definitions.data && definitions.data.length === 0) {
    return (
      <Card title="Start a workflow" icon={<Play />}>
        <EmptyState illustration="chart" icon={<GitBranch />} title="No published workflows" description="Publish a workflow definition in Configuration first." />
      </Card>
    );
  }

  const chosen = code || definitions.data?.[0]?.code || "";
  return (
    <Card title="Start a workflow" icon={<Play />}>
      <QueryState error={definitions.error} isPending={definitions.isPending} label="workflows" />
      {definitions.data ? (
        <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => {
          const created = await post<WorkflowInstance>(INSTANCES, { definitionCode: chosen, subjectType, subjectId, data: {} });
          navigate(`/workflows/${created.id}`);
        })}>
          <SelectField label="Workflow" value={chosen} onChange={(e) => setCode(e.target.value)}>
            {definitions.data.map((d) => <option key={d.code} value={d.code}>{d.title} (v{d.version})</option>)}
          </SelectField>
          <TextField label="Subject type" value={subjectType} onChange={(e) => setSubjectType(e.target.value)} required maxLength={64}
            hint="What the workflow is about, e.g. sop or change-request" />
          <TextField label="Subject reference" value={subjectId} onChange={(e) => setSubjectId(e.target.value)} required maxLength={128}
            hint="An identifier of the item (synthetic data only)" />
          <SubmitError error={s.error} />
          <Button type="submit" icon={<Play />} disabled={s.busy}>Start</Button>
        </form>
      ) : null}
    </Card>
  );
}

export function WorkflowPage() {
  const { instanceId } = useParams();
  const path = `${INSTANCES}/${instanceId}`;
  const wf = useApi<WorkflowInstance>(path);
  const [signing, setSigning] = useState<AvailableTransition | null>(null);

  return (
    <div className="space-y-6">
      <Link to="/workflows" className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> All workflow items</Link>
      <QueryState error={wf.error} isPending={wf.isPending} label="workflow item" />
      {wf.data ? (
        <>
          <PageHeader icon={<Workflow />} tone="violet" title={`${wf.data.subjectType} · ${wf.data.subjectId}`}
            description={<>{wf.data.definitionCode} v{wf.data.definitionVersion} · current state <StateBadge w={wf.data} />{" "}
              {wf.data.dueAt && !wf.data.completed ? <>· due {formatDate(wf.data.dueAt)}</> : null}</>} />

          <Card title="Next steps" icon={<CheckCircle2 />} tone="green">
            {wf.data.managedBy && !wf.data.completed ? (
              <Alert tone="info" title={`Managed by ${wf.data.managedBy}`}>
                This item follows the rules of the module that owns it, so its steps are taken there.
                {wf.data.subjectLink ? <div className="mt-3"><Link className="font-medium text-link underline" to={wf.data.subjectLink}>Open it</Link></div> : null}
              </Alert>
            ) : wf.data.completed ? (
              <Alert tone="success" title={`Completed: ${wf.data.stateLabel}`} />
            ) : wf.data.available.length === 0 ? (
              <p className="text-sm text-text-muted">
                There is nothing you can do on this item right now. Another person may need to take the next step, or you lack the permission for it.
              </p>
            ) : (
              <div className="space-y-4">
                {wf.data.available.map((t) => (
                  t.requiresESignature
                    ? <div key={t.id} className="flex flex-wrap items-center gap-3">
                        <Button icon={<PenLine />} onClick={() => setSigning(t)}>{t.label}…</Button>
                        <span className="text-sm text-text-muted">Requires your electronic signature</span>
                      </div>
                    : <TakeStep key={t.id} path={path} transition={t} />
                ))}
              </div>
            )}
            {signing ? <SignStep path={path} transition={signing} onClose={() => setSigning(null)} /> : null}
          </Card>

          <Card title="History" icon={<History />} tone="slate" description="Every step taken on this item. History cannot be changed.">
            {wf.data.history.length === 0 ? <p className="text-sm text-text-muted">No steps taken yet.</p> : (
              <ol className="relative ml-3 space-y-3 border-l-2 border-border pl-6" aria-label="History">
                {wf.data.history.map((h) => (
                  <li key={h.seq} className="relative">
                    <span className={`absolute -left-[33px] top-1 flex h-4 w-4 items-center justify-center rounded-full ring-4 ring-surface-raised ${h.signatureSha256 ? "bg-violet-600" : "bg-indigo-600"}`} aria-hidden="true" />
                    <p className="text-sm"><span className="font-medium">{h.fromState}</span> → <span className="font-medium">{h.toState}</span>
                      <span className="ml-2 text-xs text-text-muted">{formatDate(h.occurredAt)} · {h.actorUserId.slice(0, 8)} · #{h.seq}</span></p>
                    {h.comment ? <p className="mt-0.5 text-sm text-text-muted">“{h.comment}”</p> : null}
                    {h.signatureSha256 ? (
                      <p className="mt-1 inline-flex items-center gap-1 rounded-full bg-violet-50 px-2 py-0.5 text-xs text-violet-700">
                        <PenLine className="h-3 w-3" aria-hidden="true" />signed “{h.signatureMeaning}” <code title={h.signatureSha256}>{h.signatureSha256.slice(0, 12)}…</code>
                      </p>
                    ) : null}
                  </li>
                ))}
              </ol>
            )}
          </Card>
        </>
      ) : null}
    </div>
  );
}

function TakeStep({ path, transition }: { path: string; transition: AvailableTransition }) {
  const [comment, setComment] = useState("");
  const s = useSubmit([path, INSTANCES, `${INSTANCES}?open=true`, OVERDUE], `${transition.label}: done`);
  return (
    <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => post(`${path}/transitions/${transition.id}`, { comment }))}>
      <TextField label={`Comment for “${transition.label}” (optional)`} value={comment} onChange={(e) => setComment(e.target.value)} maxLength={2000} />
      <Button type="submit" variant="secondary" disabled={s.busy}>{transition.label}</Button>
      <SubmitError error={s.error} />
    </form>
  );
}

function SignStep({ path, transition, onClose }: { path: string; transition: AvailableTransition; onClose: () => void }) {
  const [meaning, setMeaning] = useState(transition.label);
  const [comment, setComment] = useState("");
  const s = useSubmit([path, INSTANCES, `${INSTANCES}?open=true`, OVERDUE], "Signed");
  const code = s.error?.body && typeof s.error.body === "object" ? (s.error.body as { code?: string }).code : undefined;

  return (
    <div className="mt-6 rounded-lg border border-border bg-surface-sunken p-4" role="group" aria-label="Electronic signature">
      <h3 className="flex items-center gap-2 font-semibold"><PenLine className="size-4" /> Sign: {transition.label}</h3>
      <p className="mt-1 text-sm text-text-muted">
        Your signature is recorded with your name, the time and the meaning below, and fingerprinted together with the item.
      </p>
      {code === "REAUTH_REQUIRED" ? (
        <div className="mt-4">
          <Alert tone="warning" title="Sign in again to sign">
            For your signature to count, you must have signed in with multi-factor authentication within the last 5 minutes.
            <div className="mt-3"><a className="font-medium text-link underline" href={loginUrl(window.location.pathname, true)}>Sign in again</a></div>
          </Alert>
        </div>
      ) : null}
      <form className="mt-4 space-y-3" onSubmit={(e) => void s.run(e, () => post(`${path}/transitions/${transition.id}`, { comment, signatureMeaning: meaning }))
        .then((ok) => ok && onClose())}>
        <TextField label="Meaning of signature" value={meaning} onChange={(e) => setMeaning(e.target.value)} required maxLength={200}
          hint="For example: Approved, Reviewed, Verified" />
        <TextField label="Comment (optional)" value={comment} onChange={(e) => setComment(e.target.value)} maxLength={2000} />
        {code !== "REAUTH_REQUIRED" ? <SubmitError error={s.error} /> : null}
        <div className="flex gap-2">
          <Button type="submit" icon={<PenLine />} disabled={s.busy}>Sign</Button>
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
        </div>
      </form>
    </div>
  );
}

