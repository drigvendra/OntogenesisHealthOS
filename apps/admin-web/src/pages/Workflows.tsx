import { Alert, Badge, Button, Card, DataTable, EmptyState, HelpPanel, PageHeader, SelectField, StatCard, TextField } from "@healthos/ui-kit";
import { AlarmClock, ArrowLeft, CheckCircle2, GitBranch, History, ListChecks, PenLine, Play, Workflow } from "lucide-react";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { loginUrl, post, type AvailableTransition, type DefinitionSummary, type WorkflowInstance, type WorkflowSummary } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";

const INSTANCES = "/api/core/workflows/instances";
const OVERDUE = "/api/core/workflows/overdue";

function StateBadge({ w }: { w: WorkflowSummary }) {
  if (w.completed) return <Badge tone="success">{w.state}</Badge>;
  if (w.overdue) return <Badge tone="danger">{w.state} · overdue</Badge>;
  return <Badge tone="info">{w.state}</Badge>;
}

export function WorkflowsPage() {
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

      <div className="grid gap-6 lg:grid-cols-[1fr_320px]">
        <Card title="Items" icon={<ListChecks />} tone="indigo"
          actions={<Button variant="secondary" onClick={() => setOpenOnly(!openOnly)}>{openOnly ? "Show completed too" : "Show open only"}</Button>}>
          <QueryState error={instances.error} isPending={instances.isPending} label="workflow items" />
          {instances.data ? (
            <DataTable caption="Workflow items" rows={instances.data} rowKey={(w) => w.id}
              empty={<EmptyState illustration="chart" icon={<Workflow />} title="Nothing in progress" description="Start a workflow with the form on this page." />}
              columns={[
                { header: "Subject", cell: (w) => <Link className="font-medium text-link hover:underline" to={w.subjectLink ?? `/workflows/${w.id}`}>{w.subjectType} · {w.subjectId}</Link> },
                { header: "Workflow", cell: (w) => `${w.definitionCode} v${w.definitionVersion}` },
                { header: "State", cell: (w) => <StateBadge w={w} /> },
                { header: "Due", cell: (w) => (w.completed ? "—" : formatDate(w.dueAt)) },
                { header: "Started", cell: (w) => formatDate(w.createdAt) },
              ]} />
          ) : null}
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
            <DataTable caption="History" rows={wf.data.history} rowKey={(h) => String(h.seq)} empty="No steps taken yet."
              columns={[
                { header: "#", cell: (h) => h.seq },
                { header: "Step", cell: (h) => `${h.fromState} → ${h.toState}` },
                { header: "When", cell: (h) => formatDate(h.occurredAt) },
                { header: "By", cell: (h) => h.actorUserId.slice(0, 8) },
                { header: "Comment", cell: (h) => h.comment ?? "—" },
                {
                  header: "Signature",
                  cell: (h) => (h.signatureSha256
                    ? <span className="text-xs"><Badge tone="success">signed</Badge> “{h.signatureMeaning}” <code title={h.signatureSha256}>{h.signatureSha256.slice(0, 12)}…</code></span>
                    : "—"),
                },
              ]} />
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

