import {
  Alert, Badge, Button, Card, DataTable, EmptyState, HelpPanel, PageHeader, SelectField, StatCard, TextAreaField, TextField,
} from "@healthos/ui-kit";
import {
  AlertTriangle, Archive, ArrowLeft, Bot, CalendarClock, CheckCircle2, ClipboardCheck, ClipboardList, Download, FileCheck, FilePlus,
  FileText, GraduationCap, History, ListChecks, PenLine, RotateCcw, Search, Send, ShieldCheck, Siren, Wrench,
} from "lucide-react";
import { Fragment, useState, type ReactNode } from "react";
import { Link, useNavigate, useParams } from "react-router";
import {
  download, loginUrl, post, put, type CapaAction, type ControlledDocument, type ControlledDocumentDetail, type Deviation, type DeviationSummary,
  type PersonRef, type QualitySummary, type QWorkflowAction, type QWorkflowStep, type Revision, type RevisionSummary, type TrainingAssignment,
} from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";

const BASE = "/api/careops";
const DOCS = `${BASE}/documents`;
const DEVIATIONS = `${BASE}/deviations`;
const MY_TRAINING = `${BASE}/training/mine`;
const SUMMARY = `${BASE}/reports/summary`;
const ACK_STATEMENT = "I have read and understood this document";

interface Capabilities {
  readDocuments: boolean; author: boolean; approve: boolean; publish: boolean; training: boolean; manageTraining: boolean;
  reportDeviations: boolean; manageDeviations: boolean; reports: boolean;
}

const useCaps = () => useApi<Capabilities>(`${BASE}/me`).data;

const typeLabel: Record<string, string> = { sop: "SOP", policy: "Policy", "work-instruction": "Work instruction", form: "Form" };
const formatDay = (iso: string | null) => (iso ? new Date(iso).toLocaleDateString() : "—");

// ---------- shared pieces ----------

function RevisionBadge({ status, effectiveness }: { status: string; effectiveness?: string | null }) {
  if (effectiveness === "effective") return <Badge tone="success">Effective</Badge>;
  if (effectiveness === "scheduled") return <Badge tone="info">Scheduled</Badge>;
  if (effectiveness === "superseded") return <Badge tone="neutral">Superseded</Badge>;
  if (effectiveness === "obsolete") return <Badge tone="neutral">Obsolete</Badge>;
  switch (status) {
    case "draft": return <Badge tone="warning">Draft</Badge>;
    case "in-review": return <Badge tone="info">In review</Badge>;
    case "approved": return <Badge tone="success">Approved · not yet published</Badge>;
    case "withdrawn": return <Badge tone="neutral">Withdrawn</Badge>;
    default: return <Badge>{status}</Badge>;
  }
}

function DocumentStatus({ d }: { d: ControlledDocument }) {
  if (d.status === "obsolete") return <Badge tone="neutral">Obsolete</Badge>;
  return (
    <span className="flex flex-wrap gap-1">
      {d.effectiveRevision ? <Badge tone="success">Effective · rev {d.effectiveRevision}</Badge> : null}
      {d.latestRevision !== d.effectiveRevision ? <RevisionBadge status={d.latestStatus} /> : null}
      {d.reviewOverdue ? <Badge tone="danger">Review overdue</Badge> : null}
    </span>
  );
}

const impactTone = (i: string) => (i === "critical" ? "danger" : i === "major" ? "warning" : "neutral");

/** Renders document text with simple markdown-style structure (headings, lists, paragraphs) without injecting HTML. */
export function RichText({ text }: { text: string }) {
  const blocks: ReactNode[] = [];
  let list: { ordered: boolean; items: string[] } | null = null;
  let para: string[] = [];
  const flushPara = () => { if (para.length) { blocks.push(<p key={blocks.length}>{para.join(" ")}</p>); para = []; } };
  const flushList = () => {
    if (list) {
      const items = list.items.map((t, i) => <li key={i}>{t}</li>);
      blocks.push(list.ordered ? <ol key={blocks.length} className="list-decimal pl-6">{items}</ol> : <ul key={blocks.length} className="list-disc pl-6">{items}</ul>);
      list = null;
    }
  };
  for (const raw of text.split(/\r?\n/)) {
    const line = raw.trim();
    const heading = /^(#{1,3})\s+(.*)$/.exec(line);
    const bullet = /^[-*]\s+(.*)$/.exec(line);
    const numbered = /^\d+[.)]\s+(.*)$/.exec(line);
    if (!line) { flushPara(); flushList(); continue; }
    if (heading) {
      flushPara(); flushList();
      const cls = heading[1]?.length === 1 ? "text-lg font-semibold" : "text-base font-semibold";
      blocks.push(<h3 key={blocks.length} className={cls}>{heading[2]}</h3>);
    } else if (bullet || numbered) {
      flushPara();
      const ordered = numbered !== null;
      if (list && list.ordered !== ordered) flushList();
      list ??= { ordered, items: [] };
      list.items.push((bullet ?? numbered)?.[1] ?? "");
    } else {
      flushList();
      para.push(line);
    }
  }
  flushPara(); flushList();
  return blocks.length ? <div className="space-y-3 text-sm leading-relaxed">{blocks}</div> : <p className="text-sm text-text-muted">No content yet.</p>;
}

function WorkflowHistory({ steps }: { steps: QWorkflowStep[] }) {
  return (
    <DataTable caption="Approval history" rows={steps} rowKey={(h) => String(h.seq)} empty="No steps taken yet."
      columns={[
        { header: "Step", cell: (h) => <span className="font-medium">{h.action}</span> },
        { header: "By", cell: (h) => h.actorName ?? h.actorUserId.slice(0, 8) },
        { header: "When", cell: (h) => formatDate(h.occurredAt) },
        { header: "Comment", cell: (h) => h.comment ?? "—" },
        {
          header: "Signature",
          cell: (h) => (h.signatureSha256
            ? <span className="text-xs"><Badge tone="success">signed</Badge> “{h.signatureMeaning}” <code title={h.signatureSha256}>{h.signatureSha256.slice(0, 12)}…</code></span>
            : "—"),
        },
      ]} />
  );
}

/** The workflow steps the signed-in person can take now; signing steps ask for a meaning and a recent MFA sign-in. */
function WorkflowActions({ actions, path, invalidate, empty }: { actions: QWorkflowAction[]; path: string; invalidate: string[]; empty: string }) {
  const [signing, setSigning] = useState<QWorkflowAction | null>(null);
  if (actions.length === 0) return <p className="text-sm text-text-muted">{empty}</p>;
  return (
    <div className="space-y-4">
      {actions.map((a) => (a.requiresESignature
        ? <div key={a.id} className="flex flex-wrap items-center gap-3">
            <Button icon={<PenLine />} onClick={() => setSigning(a)}>{a.label}…</Button>
            <span className="text-sm text-text-muted">Requires your electronic signature</span>
          </div>
        : <StepForm key={a.id} action={a} path={path} invalidate={invalidate} />))}
      {signing ? <SignForm action={signing} path={path} invalidate={invalidate} onClose={() => setSigning(null)} /> : null}
    </div>
  );
}

function StepForm({ action, path, invalidate }: { action: QWorkflowAction; path: string; invalidate: string[] }) {
  const [comment, setComment] = useState("");
  const s = useSubmit(invalidate, `${action.label}: done`);
  return (
    <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => post(`${path}/${action.id}`, { comment }))}>
      <div className="min-w-64 flex-1">
        <TextField label={`Comment for “${action.label}” (optional)`} value={comment} onChange={(e) => setComment(e.target.value)} maxLength={2000} />
      </div>
      <Button type="submit" variant="secondary" icon={<Send />} disabled={s.busy}>{action.label}</Button>
      <div className="w-full"><SubmitError error={s.error} /></div>
    </form>
  );
}

function SignForm({ action, path, invalidate, onClose }: { action: QWorkflowAction; path: string; invalidate: string[]; onClose: () => void }) {
  const [meaning, setMeaning] = useState(action.label);
  const [comment, setComment] = useState("");
  const s = useSubmit(invalidate, "Signed");
  const code = s.error?.body && typeof s.error.body === "object" ? (s.error.body as { code?: string }).code : undefined;
  return (
    <div className="rounded-lg border border-border bg-surface-sunken p-4" role="group" aria-label="Electronic signature">
      <h3 className="flex items-center gap-2 font-semibold"><PenLine className="size-4" /> Sign: {action.label}</h3>
      <p className="mt-1 text-sm text-text-muted">Your signature is recorded with your name, the time and its meaning, and fingerprinted with the record.</p>
      {code === "REAUTH_REQUIRED" ? (
        <div className="mt-4">
          <Alert tone="warning" title="Sign in again to sign">
            Signing needs a sign-in with multi-factor authentication within the last 5 minutes.
            <div className="mt-3"><a className="font-medium text-link underline" href={loginUrl(window.location.pathname, true)}>Sign in again</a></div>
          </Alert>
        </div>
      ) : null}
      <form className="mt-4 space-y-3" onSubmit={(e) => void s.run(e, () => post(`${path}/${action.id}`, { comment, signatureMeaning: meaning })).then((ok) => ok && onClose())}>
        <TextField label="Meaning of signature" value={meaning} onChange={(e) => setMeaning(e.target.value)} required maxLength={200} hint="For example: Approved for use" />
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

// ---------- overview ----------

export function QualityOverviewPage() {
  const caps = useCaps();
  const summary = useApi<QualitySummary>(caps?.reports ? SUMMARY : null);
  const [csvError, setCsvError] = useState<string | null>(null);
  const s = summary.data;

  return (
    <div className="space-y-6">
      <PageHeader icon={<ShieldCheck />} tone="green" title="Quality"
        description="Controlled documents, training, deviations and CAPA for your organization. Figures are counted from the records when you open this page."
        actions={caps?.reports ? (
          <Button variant="secondary" icon={<Download />} onClick={() => void download(`${BASE}/reports/training-matrix.csv`, "training-matrix.csv")
            .then(() => setCsvError(null)).catch(() => setCsvError("The training matrix could not be downloaded."))}>Training matrix (CSV)</Button>
        ) : undefined} />
      {csvError ? <Alert tone="danger" title={csvError} /> : null}

      {caps?.reports ? (
        <>
          <QueryState error={summary.error} isPending={summary.isPending} label="quality summary" />
          {s ? (
            <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-4">
              <StatCard icon={<FileCheck />} tone="blue" label="Effective documents" value={s.documents.effective}
                hint={`${s.documents.inReview} in review · ${s.documents.awaitingPublication} awaiting publication · ${s.documents.drafting} drafting`} />
              <StatCard icon={<CalendarClock />} label="Periodic reviews overdue" value={s.documents.reviewOverdue} hint={`${s.documents.obsolete} obsolete documents`} />
              <StatCard icon={<GraduationCap />} tone="amber" label="Training completion" value={s.training.completionRate === null ? "—" : `${s.training.completionRate}%`}
                hint={`${s.training.completed} of ${s.training.assigned} acknowledged · ${s.training.overdue} overdue`} />
              <StatCard icon={<Siren />} label="Open deviations" value={s.deviations.open}
                hint={`${s.deviations.critical} critical · ${s.deviations.major} major · ${s.deviations.overdueActions} CAPA actions overdue`} />
            </div>
          ) : null}
        </>
      ) : null}

      <div className="grid gap-4 md:grid-cols-3">
        <QuickLink to="/quality/documents" icon={<FileText />} title="Controlled documents" text="SOPs, policies and work instructions: draft, review, approve with a signature, publish and revise." />
        <QuickLink to="/quality/training" icon={<GraduationCap />} title="Training" text="Read and acknowledge the documents assigned to you; managers follow everyone's progress." />
        <QuickLink to="/quality/deviations" icon={<AlertTriangle />} title="Deviations & CAPA" text="Report what went wrong, investigate the root cause and track corrective and preventive actions." />
      </div>
      <HelpPanel title="How approval works">
        Documents and deviations move through the organization's published workflows (“sop-approval” and “deviation-capa”, set up by the pharma-qa
        template and editable in Configuration). Approval and closure need another person's electronic signature. Nothing is deleted; every step is in the audit log.
        These are technical controls; they do not by themselves make a quality system compliant with any regulation.
      </HelpPanel>
    </div>
  );
}

function QuickLink({ to, icon, title, text }: { to: string; icon: ReactNode; title: string; text: string }) {
  return (
    <Link to={to} className="group rounded-xl border border-border bg-surface-raised p-5 shadow-sm transition hover:border-brand-600 hover:shadow">
      <span className="flex items-center gap-2 font-semibold text-text [&_svg]:size-5 [&_svg]:text-link">{icon}{title}</span>
      <span className="mt-2 block text-sm text-text-muted">{text}</span>
    </Link>
  );
}

// ---------- documents ----------

export function QualityDocumentsPage() {
  const caps = useCaps();
  const [status, setStatus] = useState("");
  const [search, setSearch] = useState("");
  const query = new URLSearchParams({ ...(status ? { status } : {}), ...(search.trim() ? { q: search.trim() } : {}) }).toString();
  const docs = useApi<ControlledDocument[]>(`${DOCS}${query ? "?" + query : ""}`);

  return (
    <div className="space-y-6">
      <BackLink to="/quality" label="Quality" />
      <PageHeader icon={<FileText />} tone="slate" title="Controlled documents"
        description="Each document has a number, revisions and exactly one effective version. Published revisions are fingerprinted and can never be edited." />
      <div className="grid gap-6 lg:grid-cols-[1fr_340px]">
        <Card title="Document register" icon={<ClipboardList />} tone="green">
          <div className="mb-4 grid gap-3 sm:grid-cols-[1fr_220px]">
            <TextField label="Search by number or title" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="e.g. SOP-0001" />
            <SelectField label="Show" value={status} onChange={(e) => setStatus(e.target.value)}>
              <option value="">All documents</option>
              <option value="effective">Effective</option>
              <option value="draft">Being drafted</option>
              <option value="in-review">In review</option>
              <option value="approved">Awaiting publication</option>
              <option value="review-overdue">Periodic review overdue</option>
              <option value="obsolete">Obsolete</option>
            </SelectField>
          </div>
          <QueryState error={docs.error} isPending={docs.isPending} label="documents" />
          {docs.data ? (
            <DataTable caption="Controlled documents" rows={docs.data} rowKey={(d) => d.id}
              empty={<EmptyState illustration="documents" icon={<Search />} title="No documents" description={caps?.author ? "Create the first document with the form on this page." : "Nothing has been published for you yet."} />}
              columns={[
                { header: "Number", cell: (d) => <Link className="font-mono font-medium text-link hover:underline" to={`/quality/documents/${d.id}`}>{d.number}</Link> },
                { header: "Title", cell: (d) => d.title },
                { header: "Type", cell: (d) => typeLabel[d.type] ?? d.type },
                { header: "Status", cell: (d) => <DocumentStatus d={d} /> },
                { header: "Next review", cell: (d) => formatDay(d.nextReviewDue) },
              ]} />
          ) : null}
        </Card>
        <div className="space-y-6">
          {caps?.author ? <NewDocument /> : null}
          <HelpPanel title="Lifecycle">
            Draft → submit for review → approve (another person, electronic signature) → publish with an effective date → training is assigned.
            To change an effective document, start a new revision; the old one stays in force until the new one takes effect.
          </HelpPanel>
        </div>
      </div>
    </div>
  );
}

function NewDocument() {
  const [type, setType] = useState("sop");
  const [title, setTitle] = useState("");
  const [months, setMonths] = useState("");
  const navigate = useNavigate();
  const s = useSubmit([DOCS], "Document created");
  return (
    <Card title="New document" icon={<FilePlus />}>
      <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => {
        const created = await post<ControlledDocumentDetail>(DOCS, { type, title, content: "", reviewIntervalMonths: months ? Number(months) : null });
        navigate(`/quality/documents/${created.document.id}`);
      })}>
        <SelectField label="Type" value={type} onChange={(e) => setType(e.target.value)}>
          {Object.entries(typeLabel).map(([k, v]) => <option key={k} value={k}>{v}</option>)}
        </SelectField>
        <TextField label="Title" value={title} onChange={(e) => setTitle(e.target.value)} required minLength={3} maxLength={200} />
        <TextField label="Periodic review every (months)" type="number" min={1} max={120} value={months} onChange={(e) => setMonths(e.target.value)}
          hint="Leave empty for the organization default" />
        <SubmitError error={s.error} />
        <Button type="submit" icon={<FilePlus />} disabled={s.busy}>Create draft</Button>
      </form>
    </Card>
  );
}

export function QualityDocumentPage() {
  const { documentId } = useParams();
  const caps = useCaps();
  const path = `${DOCS}/${documentId}`;
  const detail = useApi<ControlledDocumentDetail>(path);
  const [chosen, setChosen] = useState<number | null>(null);
  const d = detail.data?.document;
  const revisions = detail.data?.revisions ?? [];
  const selected = chosen ?? (caps?.author || caps?.approve || caps?.publish ? d?.latestRevision : d?.effectiveRevision ?? revisions[0]?.revision) ?? null;

  return (
    <div className="space-y-6">
      <BackLink to="/quality/documents" label="All documents" />
      <QueryState error={detail.error} isPending={detail.isPending} label="document" />
      {d ? (
        <>
          <PageHeader icon={<FileText />} tone="slate" title={`${d.number} · ${d.title}`}
            description={<span className="flex flex-wrap items-center gap-2">{typeLabel[d.type]} · owner {d.ownerName ?? "—"} · <DocumentStatus d={d} />
              {d.effectiveFrom ? <span>· effective since {formatDay(d.effectiveFrom)}</span> : null}
              {d.nextReviewDue ? <span>· next review {formatDay(d.nextReviewDue)}</span> : null}</span>} />
          {d.status === "obsolete" ? <Alert tone="warning" title={`Obsolete since ${formatDay(d.obsoletedAt)}`}>{d.obsoleteReason}</Alert> : null}

          <div className="grid gap-6 xl:grid-cols-[1fr_340px]">
            <div className="space-y-6">
              {selected !== null ? <RevisionPanel key={selected} docPath={path} doc={d} revision={selected} caps={caps} /> : null}
            </div>
            <div className="space-y-6">
              <Card title="Revisions" icon={<History />} tone="slate">
                <ul className="space-y-2">
                  {revisions.map((r) => (
                    <li key={r.id}>
                      <button type="button" onClick={() => setChosen(r.revision)}
                        className={`w-full rounded-lg border p-3 text-left text-sm transition ${r.revision === selected ? "border-brand-600 bg-surface-sunken" : "border-border hover:border-brand-600"}`}>
                        <span className="flex items-center justify-between gap-2"><span className="font-medium">Revision {r.revision}</span><RevisionBadge status={r.status} effectiveness={r.effectiveness} /></span>
                        <span className="mt-1 block text-xs text-text-muted">{r.changeSummary ?? "—"}</span>
                        <span className="mt-1 block text-xs text-text-muted">{r.effectiveFrom ? `Effective ${formatDay(r.effectiveFrom)}` : `Started ${formatDay(r.createdAt)} by ${r.createdByName ?? "—"}`}</span>
                      </button>
                    </li>
                  ))}
                </ul>
              </Card>
              <DocumentActions doc={d} revisions={revisions} caps={caps} docPath={path} />
            </div>
          </div>
        </>
      ) : null}
    </div>
  );
}

function RevisionPanel({ docPath, doc, revision, caps }: { docPath: string; doc: ControlledDocument; revision: number; caps: Capabilities | undefined }) {
  const revPath = `${docPath}/revisions/${revision}`;
  const rev = useApi<Revision>(revPath);
  const invalidate = [docPath, revPath, DOCS];
  const r = rev.data;
  return (
    <>
      <QueryState error={rev.error} isPending={rev.isPending} label="revision" />
      {r ? (
        <>
          {r.canEdit ? <DraftEditor revision={r} docPath={docPath} invalidate={invalidate} /> : (
            <Card title={`Revision ${r.summary.revision}: ${r.summary.title}`} icon={<FileCheck />} tone="blue"
              actions={<RevisionBadge status={r.summary.status} effectiveness={r.summary.effectiveness} />}
              description={r.summary.approvedAt ? `Approved by ${r.summary.approvedByName ?? "—"} on ${formatDay(r.summary.approvedAt)}` : undefined}>
              <article className="rounded-lg border border-border bg-surface p-5"><RichText text={r.content} /></article>
              {r.contentSha256 ? (
                <p className="mt-3 text-xs text-text-muted">Content fingerprint (SHA-256) <code title={r.contentSha256}>{r.contentSha256.slice(0, 16)}…</code>
                  {r.approvalSignatureSha256 ? <> · approval signature <code title={r.approvalSignatureSha256}>{r.approvalSignatureSha256.slice(0, 16)}…</code></> : null}</p>
              ) : null}
            </Card>
          )}
          {r.workflow && doc.status === "active" && (r.summary.status === "draft" || r.summary.status === "in-review") ? (
            <Card title="Review and approval" icon={<ClipboardCheck />} tone="indigo"
              description={`Current step: ${r.workflow.stateLabel}${r.workflow.dueAt ? ` · due ${formatDate(r.workflow.dueAt)}` : ""}`}>
              <WorkflowActions actions={r.workflow.available} path={`${docPath}/actions`} invalidate={invalidate}
                empty="Nothing for you to do on this revision right now. Another person may need to take the next step." />
            </Card>
          ) : null}
          {!r.workflow && r.canEdit ? (
            <Card title="Submit for review" icon={<Send />}>
              <WorkflowActions actions={[{ id: "submit", label: "Submit for review", to: "review", requiresESignature: false }]} path={`${docPath}/actions`} invalidate={invalidate} empty="" />
            </Card>
          ) : null}
          {r.summary.status === "approved" && caps?.publish && doc.status === "active" ? <PublishForm docPath={docPath} invalidate={invalidate} /> : null}
          {r.workflow ? <Card title="Approval history" icon={<History />} tone="slate"><WorkflowHistory steps={r.workflow.history} /></Card> : null}
        </>
      ) : null}
    </>
  );
}

function DraftEditor({ revision, docPath, invalidate }: { revision: Revision; docPath: string; invalidate: string[] }) {
  const [title, setTitle] = useState(revision.summary.title);
  const [content, setContent] = useState(revision.content);
  const [summary, setSummary] = useState(revision.summary.changeSummary ?? "");
  const [preview, setPreview] = useState(false);
  const s = useSubmit(invalidate, "Draft saved");
  return (
    <Card title={`Revision ${revision.summary.revision} (draft)`} icon={<PenLine />} tone="teal" actions={<RevisionBadge status="draft" />}
      description="Write in plain text. Lines starting with #, - or 1. become headings and lists. Never include patient information.">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => put(`${docPath}/draft`, { title, content, changeSummary: summary }))}>
        <TextField label="Title" value={title} onChange={(e) => setTitle(e.target.value)} required minLength={3} maxLength={200} />
        <div className="flex gap-2">
          <Button variant={preview ? "ghost" : "secondary"} onClick={() => setPreview(false)}>Write</Button>
          <Button variant={preview ? "secondary" : "ghost"} onClick={() => setPreview(true)}>Preview</Button>
        </div>
        {preview
          ? <article className="min-h-48 rounded-lg border border-border bg-surface p-5"><RichText text={content} /></article>
          : <TextAreaField label="Content" value={content} onChange={(e) => setContent(e.target.value)} rows={18} maxLength={200000} />}
        <TextField label="What changed in this revision" value={summary} onChange={(e) => setSummary(e.target.value)} maxLength={1000} />
        <SubmitError error={s.error} />
        <Button type="submit" disabled={s.busy}>Save draft</Button>
      </form>
    </Card>
  );
}

function PublishForm({ docPath, invalidate }: { docPath: string; invalidate: string[] }) {
  const [effective, setEffective] = useState("");
  const [audience, setAudience] = useState("careops.training.read");
  const [days, setDays] = useState("");
  const s = useSubmit(invalidate, "Published");
  return (
    <Card title="Publish" icon={<CheckCircle2 />} tone="green" description="Publishing stores a permanent copy, makes the revision effective on the chosen date and assigns read-and-understood training.">
      <form className="grid gap-3 sm:grid-cols-3" onSubmit={(e) => void s.run(e, () => post(`${docPath}/publish`, {
        effectiveFrom: effective ? new Date(effective).toISOString() : null, trainingPermission: audience, trainingDueDays: days ? Number(days) : null,
      }))}>
        <TextField label="Effective from" type="datetime-local" value={effective} onChange={(e) => setEffective(e.target.value)} hint="Empty = immediately" />
        <SelectField label="Assign training to" value={audience} onChange={(e) => setAudience(e.target.value)}>
          <option value="careops.training.read">Everyone who receives training</option>
          <option value="careops.documents.author">Document authors</option>
          <option value="careops.deviations.manage">Deviation managers</option>
        </SelectField>
        <TextField label="Training due after (days)" type="number" min={1} max={365} value={days} onChange={(e) => setDays(e.target.value)} hint="Empty = organization default" />
        <div className="sm:col-span-3"><SubmitError error={s.error} /></div>
        <div className="sm:col-span-3"><Button type="submit" icon={<CheckCircle2 />} disabled={s.busy}>Publish revision</Button></div>
      </form>
    </Card>
  );
}

function DocumentActions({ doc, revisions, caps, docPath }: { doc: ControlledDocument; revisions: RevisionSummary[]; caps: Capabilities | undefined; docPath: string }) {
  const nav = useApi<{ moduleId: string }[]>("/api/core/navigation?appName=admin-web");
  const hasAi = (nav.data ?? []).some((n) => n.moduleId === "ai.assistant");
  const open = revisions.some((r) => ["draft", "in-review", "approved"].includes(r.status));
  const published = revisions.some((r) => r.status === "published");
  const [summary, setSummary] = useState("");
  const [reason, setReason] = useState("");
  const revise = useSubmit([docPath, DOCS], "New revision started");
  const obsolete = useSubmit([docPath, DOCS], "Document made obsolete");
  const index = useSubmit([], "The assistant can now use this document");
  if (doc.status !== "active") return null;
  const canRevise = caps?.author && published && !open;
  const canObsolete = caps?.publish && published && !open;
  const canIndex = hasAi && published && doc.coreDocumentId !== null;
  if (!canRevise && !canObsolete && !canIndex) return null;

  return (
    <Card title="Document actions" icon={<Wrench />}>
      <div className="space-y-6">
        {canRevise ? (
          <form className="space-y-2" onSubmit={(e) => void revise.run(e, () => post(`${docPath}/revise`, { changeSummary: summary }))}>
            <TextField label="Reason for the new revision" value={summary} onChange={(e) => setSummary(e.target.value)} required maxLength={1000} />
            <SubmitError error={revise.error} />
            <Button type="submit" variant="secondary" icon={<RotateCcw />} disabled={revise.busy}>Start revision</Button>
          </form>
        ) : null}
        {canIndex ? (
          <div className="space-y-2">
            <p className="text-sm text-text-muted">Let the AI assistant cite the latest published revision when answering questions.</p>
            <SubmitError error={index.error} />
            <Button variant="secondary" icon={<Bot />} disabled={index.busy}
              onClick={() => void index.run(null, () => post(`/api/ai/assistant/knowledge/documents/${doc.coreDocumentId}`, {}))}>Use as AI source</Button>
          </div>
        ) : null}
        {canObsolete ? (
          <form className="space-y-2" onSubmit={(e) => void obsolete.run(e, () => post(`${docPath}/obsolete`, { reason }))}>
            <TextField label="Reason it is withdrawn from use" value={reason} onChange={(e) => setReason(e.target.value)} required maxLength={1000} />
            <SubmitError error={obsolete.error} />
            <Button type="submit" variant="danger" icon={<Archive />} disabled={obsolete.busy}>Make obsolete</Button>
          </form>
        ) : null}
      </div>
    </Card>
  );
}

// ---------- training ----------

const trainingTone = (s: string) => (s === "completed" ? "success" : s === "overdue" ? "danger" : s === "open" ? "info" : "neutral");

export function TrainingPage() {
  const caps = useCaps();
  const mine = useApi<TrainingAssignment[]>(MY_TRAINING);
  const [status, setStatus] = useState("");
  const all = useApi<TrainingAssignment[]>(caps?.manageTraining ? `${BASE}/training${status ? `?status=${status}` : ""}` : null);
  const [reading, setReading] = useState<TrainingAssignment | null>(null);
  const todo = (mine.data ?? []).filter((a) => a.status === "open" || a.status === "overdue");

  return (
    <div className="space-y-6">
      <BackLink to="/quality" label="Quality" />
      <PageHeader icon={<GraduationCap />} tone="amber" title="Training"
        description="Read each assigned document and confirm you have understood it. Your acknowledgement is recorded permanently." />
      <div className="grid gap-4 sm:grid-cols-3">
        <StatCard icon={<ListChecks />} tone="indigo" label="To do" value={mine.data ? todo.length : "—"} />
        <StatCard icon={<CalendarClock />} label="Overdue" value={mine.data ? todo.filter((a) => a.status === "overdue").length : "—"} />
        <StatCard icon={<CheckCircle2 />} tone="green" label="Completed" value={mine.data ? mine.data.filter((a) => a.status === "completed").length : "—"} />
      </div>
      <Card title="My training" icon={<GraduationCap />} tone="amber">
        <QueryState error={mine.error} isPending={mine.isPending} label="training" />
        {mine.data ? (
          <DataTable caption="My training" rows={mine.data} rowKey={(a) => a.id}
            empty={<EmptyState illustration="documents" icon={<GraduationCap />} title="No training assigned" description="Documents you need to read appear here when they are published." />}
            columns={[
              { header: "Document", cell: (a) => <span><span className="font-mono font-medium">{a.documentNumber}</span> {a.documentTitle}</span> },
              { header: "Revision", cell: (a) => a.revision },
              { header: "Due", cell: (a) => formatDay(a.dueAt) },
              { header: "Status", cell: (a) => <Badge tone={trainingTone(a.status)}>{a.status}</Badge> },
              {
                header: "Action", cell: (a) => (a.status === "open" || a.status === "overdue"
                  ? <Button variant="secondary" icon={<FileText />} onClick={() => setReading(a)}>Read & acknowledge</Button>
                  : a.acknowledgedAt ? <span className="text-xs text-text-muted">Acknowledged {formatDate(a.acknowledgedAt)}</span> : null),
              },
            ]} />
        ) : null}
      </Card>
      {reading ? <Acknowledge assignment={reading} onClose={() => setReading(null)} /> : null}
      {caps?.manageTraining ? (
        <Card title="Everyone's training" icon={<ClipboardList />} tone="green"
          actions={<SelectField label="Status" value={status} onChange={(e) => setStatus(e.target.value)}>
            <option value="">All</option><option value="open">Open</option><option value="overdue">Overdue</option><option value="completed">Completed</option><option value="superseded">Superseded</option>
          </SelectField>}>
          <QueryState error={all.error} isPending={all.isPending} label="training records" />
          {all.data ? (
            <DataTable caption="Training records" rows={all.data} rowKey={(a) => a.id} empty="No training records."
              columns={[
                { header: "Person", cell: (a) => a.userName ?? a.userId.slice(0, 8) },
                { header: "Document", cell: (a) => <Link className="font-mono text-link hover:underline" to={`/quality/documents/${a.documentId}`}>{a.documentNumber}</Link> },
                { header: "Revision", cell: (a) => a.revision },
                { header: "Due", cell: (a) => formatDay(a.dueAt) },
                { header: "Status", cell: (a) => <Badge tone={trainingTone(a.status)}>{a.status}</Badge> },
              ]} />
          ) : null}
        </Card>
      ) : null}
    </div>
  );
}

function Acknowledge({ assignment, onClose }: { assignment: TrainingAssignment; onClose: () => void }) {
  const rev = useApi<Revision>(`${DOCS}/${assignment.documentId}/revisions/${assignment.revision}`);
  const [confirmed, setConfirmed] = useState(false);
  const s = useSubmit([MY_TRAINING], "Acknowledged");
  return (
    <Card title={`${assignment.documentNumber} revision ${assignment.revision}`} icon={<FileText />} tone="slate"
      actions={<Button variant="ghost" onClick={onClose}>Close</Button>}>
      <QueryState error={rev.error} isPending={rev.isPending} label="document" />
      {rev.data ? <article className="max-h-[28rem] overflow-y-auto rounded-lg border border-border bg-surface p-5"><RichText text={rev.data.content} /></article> : null}
      <form className="mt-4 space-y-3" onSubmit={(e) => void s.run(e, () => post(`${BASE}/training/${assignment.id}/acknowledge`, { statement: ACK_STATEMENT })).then((ok) => ok && onClose())}>
        <label className="flex items-start gap-2 text-sm">
          <input type="checkbox" className="mt-1" checked={confirmed} onChange={(e) => setConfirmed(e.target.checked)} />
          <span>{ACK_STATEMENT}.</span>
        </label>
        <SubmitError error={s.error} />
        <Button type="submit" icon={<CheckCircle2 />} disabled={!confirmed || s.busy || !rev.data}>Acknowledge</Button>
      </form>
    </Card>
  );
}

// ---------- deviations ----------

export function DeviationsPage() {
  const caps = useCaps();
  const [openOnly, setOpenOnly] = useState(true);
  const list = useApi<DeviationSummary[]>(`${DEVIATIONS}${openOnly ? "?open=true" : ""}`);
  return (
    <div className="space-y-6">
      <BackLink to="/quality" label="Quality" />
      <PageHeader icon={<AlertTriangle />} tone="rose" title="Deviations & CAPA"
        description="Report departures from procedures, investigate the root cause, and track corrective and preventive actions until they are shown to be effective." />
      <div className="grid gap-6 lg:grid-cols-[1fr_360px]">
        <Card title="Deviations" icon={<Siren />}
          actions={<Button variant="secondary" onClick={() => setOpenOnly(!openOnly)}>{openOnly ? "Show closed too" : "Show open only"}</Button>}>
          <QueryState error={list.error} isPending={list.isPending} label="deviations" />
          {list.data ? (
            <DataTable caption="Deviations" rows={list.data} rowKey={(d) => d.id}
              empty={<EmptyState illustration="done" icon={<CheckCircle2 />} title={openOnly ? "No open deviations" : "No deviations"} description="Reported deviations appear here." />}
              columns={[
                { header: "Number", cell: (d) => <Link className="font-mono font-medium text-link hover:underline" to={`/quality/deviations/${d.id}`}>{d.number}</Link> },
                { header: "Title", cell: (d) => d.title },
                { header: "Impact", cell: (d) => <Badge tone={impactTone(d.impact)}>{d.impact}</Badge> },
                { header: "Stage", cell: (d) => (d.closed ? <Badge tone="success">{d.stateLabel}</Badge> : <Badge tone="info">{d.stateLabel}</Badge>) },
                { header: "CAPA", cell: (d) => (d.openActions ? `${d.openActions} open${d.overdueActions ? ` · ${d.overdueActions} overdue` : ""}` : "—") },
                { header: "Reported", cell: (d) => formatDay(d.reportedAt) },
              ]} />
          ) : null}
        </Card>
        {caps?.reportDeviations ? <ReportDeviation /> : null}
      </div>
    </div>
  );
}

function ReportDeviation() {
  const [f, setF] = useState({ title: "", category: "process", impact: "minor", description: "", immediateAction: "", occurredAt: "" });
  const set = (k: keyof typeof f) => (e: { target: { value: string } }) => setF({ ...f, [k]: e.target.value });
  const navigate = useNavigate();
  const s = useSubmit([DEVIATIONS, `${DEVIATIONS}?open=true`], "Deviation reported");
  return (
    <Card title="Report a deviation" icon={<AlertTriangle />} tone="rose" description="Describe what happened. Do not include patient names or other identifiers.">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, async () => {
        const created = await post<Deviation>(DEVIATIONS, { ...f, immediateAction: f.immediateAction || null, occurredAt: f.occurredAt ? new Date(f.occurredAt).toISOString() : null });
        navigate(`/quality/deviations/${created.id}`);
      })}>
        <TextField label="Title" value={f.title} onChange={set("title")} required minLength={3} maxLength={200} />
        <div className="grid grid-cols-2 gap-3">
          <SelectField label="Category" value={f.category} onChange={set("category")}>
            {["process", "equipment", "material", "documentation", "other"].map((c) => <option key={c} value={c}>{c}</option>)}
          </SelectField>
          <SelectField label="Impact" value={f.impact} onChange={set("impact")}>
            {["minor", "major", "critical"].map((c) => <option key={c} value={c}>{c}</option>)}
          </SelectField>
        </div>
        <TextAreaField label="What happened" value={f.description} onChange={set("description")} required maxLength={4000} rows={4} />
        <TextAreaField label={`Immediate action taken${f.impact === "minor" ? " (optional)" : ""}`} value={f.immediateAction} onChange={set("immediateAction")}
          required={f.impact !== "minor"} maxLength={4000} rows={3} />
        <TextField label="When it happened" type="datetime-local" value={f.occurredAt} onChange={set("occurredAt")} hint="Empty = now" />
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Send />} disabled={s.busy}>Report</Button>
      </form>
    </Card>
  );
}

export function DeviationPage() {
  const { deviationId } = useParams();
  const caps = useCaps();
  const path = `${DEVIATIONS}/${deviationId}`;
  const dev = useApi<Deviation>(path);
  const invalidate = [path, DEVIATIONS, `${DEVIATIONS}?open=true`];
  const d = dev.data;
  return (
    <div className="space-y-6">
      <BackLink to="/quality/deviations" label="All deviations" />
      <QueryState error={dev.error} isPending={dev.isPending} label="deviation" />
      {d ? (
        <>
          <PageHeader icon={<AlertTriangle />} tone="rose" title={`${d.number} · ${d.title}`}
            description={<span className="flex flex-wrap items-center gap-2"><Badge tone={impactTone(d.impact)}>{d.impact}</Badge> {d.category} · reported by {d.reportedByName ?? "—"} on {formatDay(d.reportedAt)} ·
              {d.closed ? <Badge tone="success">{d.stateLabel}</Badge> : <Badge tone="info">{d.stateLabel}</Badge>}
              {d.workflow?.overdue ? <Badge tone="danger">overdue</Badge> : null}</span>} />
          <div className="grid gap-6 xl:grid-cols-[1fr_380px]">
            <div className="space-y-6">
              <Card title="Report" icon={<ClipboardList />} tone="green">
                <dl className="grid gap-4 text-sm sm:grid-cols-2">
                  <Field label="What happened" wide>{d.description}</Field>
                  <Field label="Immediate action">{d.immediateAction ?? "—"}</Field>
                  <Field label="Occurred">{formatDate(d.occurredAt)}</Field>
                  {d.relatedDocumentId ? <Field label="Related document"><Link className="text-link hover:underline" to={`/quality/documents/${d.relatedDocumentId}`}>{d.relatedDocumentNumber}</Link></Field> : null}
                </dl>
              </Card>
              <RootCause d={d} path={path} invalidate={invalidate} canEdit={!!caps?.manageDeviations && !d.closed} />
              <CapaList d={d} path={path} invalidate={invalidate} canManage={!!caps?.manageDeviations} />
              {d.workflow ? <Card title="History" icon={<History />} tone="slate"><WorkflowHistory steps={d.workflow.history} /></Card> : null}
            </div>
            <div className="space-y-6">
              {d.workflow && !d.closed ? (
                <Card title="Next steps" icon={<ClipboardCheck />} tone="indigo" description={d.workflow.dueAt ? `Current stage due ${formatDate(d.workflow.dueAt)}` : undefined}>
                  <WorkflowActions actions={d.workflow.available} path={`${path}/actions`} invalidate={invalidate}
                    empty="Nothing for you to do here right now. Deviation managers move it forward; closure needs another person's signature." />
                </Card>
              ) : null}
              {d.closed ? <Alert tone="success" title={`Closed ${formatDay(d.closedAt)}`}>All CAPA actions were completed and checked for effectiveness.</Alert> : null}
              <HelpPanel title="Rules">
                A root cause is needed before CAPA is defined. Every CAPA action must be completed, with evidence, before the effectiveness check and before closure.
                Closing requires a different person's electronic signature.
              </HelpPanel>
            </div>
          </div>
        </>
      ) : null}
    </div>
  );
}

function Field({ label, wide, children }: { label: string; wide?: boolean; children: ReactNode }) {
  return (
    <div className={wide ? "sm:col-span-2" : undefined}>
      <dt className="text-xs font-medium uppercase tracking-wide text-text-muted">{label}</dt>
      <dd className="mt-1 whitespace-pre-wrap">{children}</dd>
    </div>
  );
}

function RootCause({ d, path, invalidate, canEdit }: { d: Deviation; path: string; invalidate: string[]; canEdit: boolean }) {
  const [text, setText] = useState(d.rootCause ?? "");
  const s = useSubmit(invalidate, "Root cause saved");
  return (
    <Card title="Investigation" icon={<Search />} tone="blue">
      {canEdit ? (
        <form className="space-y-3" onSubmit={(e) => void s.run(e, () => put(`${path}/root-cause`, { rootCause: text }))}>
          <TextAreaField label="Root cause" value={text} onChange={(e) => setText(e.target.value)} required maxLength={4000} rows={4} />
          <SubmitError error={s.error} />
          <Button type="submit" variant="secondary" disabled={s.busy}>Save root cause</Button>
        </form>
      ) : <p className="whitespace-pre-wrap text-sm">{d.rootCause ?? <span className="text-text-muted">No root cause recorded yet.</span>}</p>}
    </Card>
  );
}

function CapaList({ d, path, invalidate, canManage }: { d: Deviation; path: string; invalidate: string[]; canManage: boolean }) {
  const me = useApi<{ userId: string | null }>("/api/core/identity/me").data?.userId;
  return (
    <Card title="CAPA actions" icon={<Wrench />}>
      <div className="space-y-4">
        {d.actions.length === 0 ? <p className="text-sm text-text-muted">No corrective or preventive actions yet.</p> : null}
        {d.actions.map((a) => (
          <Fragment key={a.id}>
            <CapaRow a={a} path={path} invalidate={invalidate} canComplete={!d.closed && !a.completedAt && (canManage || a.ownerUserId === me)} />
          </Fragment>
        ))}
        {canManage && !d.closed ? <AddCapa path={path} invalidate={invalidate} /> : null}
      </div>
    </Card>
  );
}

function CapaRow({ a, path, invalidate, canComplete }: { a: CapaAction; path: string; invalidate: string[]; canComplete: boolean }) {
  const [note, setNote] = useState("");
  const s = useSubmit(invalidate, "Action completed");
  return (
    <div className="rounded-lg border border-border p-4">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <span className="flex items-center gap-2 text-sm font-medium"><Badge tone="info">{a.kind}</Badge> {a.description}</span>
        {a.completedAt ? <Badge tone="success">Done {formatDay(a.completedAt)}</Badge> : a.overdue ? <Badge tone="danger">Overdue</Badge> : <Badge>Due {formatDay(a.dueAt)}</Badge>}
      </div>
      <p className="mt-1 text-xs text-text-muted">Owner: {a.ownerName ?? a.ownerUserId.slice(0, 8)}</p>
      {a.completionNote ? <p className="mt-2 whitespace-pre-wrap text-sm"><span className="font-medium">Evidence:</span> {a.completionNote}</p> : null}
      {canComplete ? (
        <form className="mt-3 flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => post(`${path}/capa/${a.id}/complete`, { note }))}>
          <div className="min-w-64 flex-1"><TextField label="What was done (evidence)" value={note} onChange={(e) => setNote(e.target.value)} required maxLength={2000} /></div>
          <Button type="submit" variant="secondary" icon={<CheckCircle2 />} disabled={s.busy}>Mark complete</Button>
          <div className="w-full"><SubmitError error={s.error} /></div>
        </form>
      ) : null}
    </div>
  );
}

function AddCapa({ path, invalidate }: { path: string; invalidate: string[] }) {
  const owners = useApi<PersonRef[]>(`${DEVIATIONS}/owners`);
  const [kind, setKind] = useState("corrective");
  const [description, setDescription] = useState("");
  const [owner, setOwner] = useState("");
  const [due, setDue] = useState("");
  const s = useSubmit(invalidate, "Action added");
  const chosenOwner = owner || owners.data?.[0]?.userId || "";
  return (
    <form className="space-y-3 rounded-lg border border-dashed border-border p-4" onSubmit={(e) => void s.run(e, () => post(`${path}/capa`, {
      kind, description, ownerUserId: chosenOwner, dueAt: due ? new Date(due).toISOString() : null,
    }))}>
      <p className="text-sm font-medium">Add an action</p>
      <div className="grid gap-3 sm:grid-cols-2">
        <SelectField label="Kind" value={kind} onChange={(e) => setKind(e.target.value)}>
          <option value="corrective">Corrective</option><option value="preventive">Preventive</option>
        </SelectField>
        <SelectField label="Owner" value={chosenOwner} onChange={(e) => setOwner(e.target.value)}>
          {(owners.data ?? []).map((p) => <option key={p.userId} value={p.userId}>{p.displayName ?? p.userId.slice(0, 8)}</option>)}
        </SelectField>
      </div>
      <TextField label="Action" value={description} onChange={(e) => setDescription(e.target.value)} required maxLength={2000} />
      <TextField label="Due" type="date" value={due} onChange={(e) => setDue(e.target.value)} required />
      <SubmitError error={s.error} />
      <Button type="submit" variant="secondary" disabled={s.busy || !chosenOwner}>Add action</Button>
    </form>
  );
}

function BackLink({ to, label }: { to: string; label: string }) {
  return <Link to={to} className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {label}</Link>;
}

