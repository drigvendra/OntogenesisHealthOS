import { Alert, Badge, Button, Card, DataTable, EmptyState, HelpPanel, PageHeader, SelectField, StatCard, TextField } from "@healthos/ui-kit";
import { BookOpen, Bot, Check, ClipboardCheck, Gauge, Library, MessageSquareText, Send, ShieldAlert, X } from "lucide-react";
import { useState, type ReactNode } from "react";
import { Link } from "react-router";
import { ApiError, post, type AiCitation, type AiDraft, type AiUsage, type AskResult, type DocumentSummary, type IndexedDocument } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";

const MINE = "/api/ai/assistant/drafts/mine";
const QUEUE = "/api/ai/assistant/drafts?status=draft";
const KNOWLEDGE = "/api/ai/assistant/knowledge";
const USAGE = "/api/ai/assistant/usage";

const statusTone = (s: string) => (s === "approved" ? "success" : s === "rejected" ? "danger" : "warning");

function Citations({ items }: { items: AiCitation[] }) {
  if (items.length === 0) return null;
  return (
    <ol className="mt-3 space-y-2">
      {items.map((c) => (
        <li key={`${c.number}-${c.documentId}`} className="rounded-md border border-border p-3 text-sm">
          <div className="flex flex-wrap items-center gap-2">
            <span className="font-semibold">[{c.number}]</span>
            {c.available
              ? <Link className="font-medium text-link hover:underline" to={`/documents/${c.documentId}`}>{c.title}</Link>
              : <span className="text-text-muted">{c.title}</span>}
            <span className="text-xs text-text-muted">v{c.documentVersion}</span>
            {c.superseded ? <Badge tone="warning">newer version exists</Badge> : null}
          </div>
          {c.excerpt ? <p className="mt-1 text-text-muted">{c.excerpt}</p> : null}
        </li>
      ))}
    </ol>
  );
}

function DraftCard({ draft, actions }: { draft: AiDraft; actions?: ReactNode }) {
  return (
    <div className="rounded-lg border border-border p-4">
      <div className="flex flex-wrap items-center gap-2">
        <Badge tone={statusTone(draft.status)}>{draft.status === "draft" ? "Draft · needs human review" : draft.status}</Badge>
        {draft.refused ? <Badge>no answer in sources</Badge> : null}
        {draft.excludedSources > 0 ? <Badge tone="danger">{draft.excludedSources} suspicious passage(s) withheld</Badge> : null}
        <span className="text-xs text-text-muted">{formatDate(draft.createdAt)} · {draft.modelId} · prompt {draft.promptId}@{draft.promptVersion}</span>
      </div>
      <p className="mt-3 text-sm font-medium">Q: {draft.question}</p>
      <p className="mt-2 whitespace-pre-wrap text-sm">{draft.output}</p>
      <Citations items={draft.citations} />
      {draft.reviewNote ? <p className="mt-2 text-xs text-text-muted">Review note: {draft.reviewNote}</p> : null}
      {actions ? <div className="mt-3">{actions}</div> : null}
    </div>
  );
}

export function AssistantPage() {
  const [tab, setTab] = useState<"ask" | "review" | "sources">("ask");
  const usage = useApi<AiUsage>(USAGE);
  return (
    <div className="space-y-6">
      <PageHeader icon={<Bot />} tone="indigo" title="AI knowledge assistant"
        description="Answers questions using only your organization's approved documents, with numbered citations. Every answer is a draft until another authorised person reviews it." />

      {usage.data && !usage.data.serviceConfigured ? (
        <Alert tone="warning" title="The AI service is not configured">Questions return the matching document passages only.</Alert>
      ) : null}

      <div className="grid gap-4 sm:grid-cols-3">
        <StatCard icon={<Gauge />} label="Tokens used this month" value={usage.data ? usage.data.tokensUsed.toLocaleString() : "—"}
          hint={usage.data ? `of ${usage.data.monthlyBudget.toLocaleString()} budget` : undefined} />
        <StatCard icon={<MessageSquareText />} label="Answers this month" value={usage.data ? (usage.data.requests.answered ?? 0) + (usage.data.requests.refused ?? 0) : "—"} />
        <StatCard icon={<ShieldAlert />} label="Fallbacks this month" value={usage.data
          ? (usage.data.requests.unavailable ?? 0) + (usage.data.requests["over-budget"] ?? 0) + (usage.data.requests["invalid-output"] ?? 0) : "—"}
          hint="AI unavailable, over budget or invalid output" />
      </div>

      <div role="tablist" aria-label="Assistant sections" className="flex gap-2 border-b border-border">
        {([["ask", "Ask", <MessageSquareText key="i" className="size-4" />], ["review", "Review queue", <ClipboardCheck key="i" className="size-4" />], ["sources", "Knowledge sources", <Library key="i" className="size-4" />]] as const).map(([id, label, icon]) => (
          <button key={id} type="button" role="tab" aria-selected={tab === id} onClick={() => setTab(id)}
            className={`-mb-px flex items-center gap-2 border-b-2 px-3 py-2 text-sm font-medium ${tab === id ? "border-brand-600 text-link" : "border-transparent text-text-muted hover:text-text"}`}>
            {icon}{label}
          </button>
        ))}
      </div>

      {tab === "ask" ? <AskTab /> : tab === "review" ? <ReviewTab /> : <SourcesTab />}
    </div>
  );
}

function AskTab() {
  const [question, setQuestion] = useState("");
  const [result, setResult] = useState<AskResult | null>(null);
  const mine = useApi<AiDraft[]>(MINE);
  const s = useSubmit([MINE, USAGE]);

  return (
    <div className="grid gap-6 lg:grid-cols-[1fr_320px]">
      <div className="space-y-6">
        <Card title="Ask a question" icon={<MessageSquareText />}>
          <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, async () => setResult(await post<AskResult>("/api/ai/assistant/ask", { question })))}>
            <div className="min-w-64 flex-1">
              <TextField label="Question" value={question} onChange={(e) => setQuestion(e.target.value)} required minLength={3} maxLength={2000}
                error={s.field("question")} hint="Do not enter patient details. Use synthetic data only." />
            </div>
            <Button type="submit" icon={<Send />} disabled={s.busy}>{s.busy ? "Asking…" : "Ask"}</Button>
          </form>
          <SubmitError error={s.error} />
          {result?.mode === "draft" && result.draft ? <div className="mt-4"><DraftCard draft={result.draft} /></div> : null}
          {result?.mode === "sources-only" ? (
            <div className="mt-4 space-y-3">
              <Alert tone="warning" title={result.reason === "AI_BUDGET_EXCEEDED" ? "This month's AI budget is used up"
                : result.reason === "AI_OUTPUT_INVALID" ? "The AI answer failed validation and was discarded" : "The AI service is unavailable"}>
                Here are the matching passages from your documents so you can continue without AI.
              </Alert>
              {result.sources.length === 0 ? <p className="text-sm text-text-muted">No matching passages found.</p> : <Citations items={result.sources} />}
            </div>
          ) : null}
        </Card>
        <Card title="My recent questions" icon={<BookOpen />}>
          <QueryState error={mine.error} isPending={mine.isPending} label="drafts" />
          {mine.data && mine.data.length === 0 ? <EmptyState illustration="chart" icon={<Bot />} title="No questions yet" description="Your AI drafts and their review status appear here." /> : null}
          <div className="space-y-3">{mine.data?.slice(0, 10).map((d) => <DraftCard key={d.id} draft={d} />)}</div>
        </Card>
      </div>
      <HelpPanel title="How the assistant works">
        It searches the documents your administrator has made available as knowledge sources, limited to what you may read, and
        answers only from them. Each statement is numbered to its source. If the sources don't answer the question, it says so.
        Answers are drafts: they are never published or acted on automatically.
      </HelpPanel>
    </div>
  );
}

function ReviewTab() {
  const queue = useApi<AiDraft[]>(QUEUE);
  const [notes, setNotes] = useState<Record<string, string>>({});
  const s = useSubmit([QUEUE, MINE], "Review recorded");

  if (queue.error instanceof ApiError && queue.error.status === 403) {
    return <Alert tone="info" title="You don't review AI drafts">Reviewing needs the "Approve or reject AI drafts" permission and a multi-factor sign-in.</Alert>;
  }

  return (
    <Card title="Drafts waiting for review" icon={<ClipboardCheck />} tone="indigo" description="You cannot review your own drafts.">
      <QueryState error={queue.error} isPending={queue.isPending} label="review queue" />
      {queue.data && queue.data.length === 0 ? <EmptyState illustration="done" icon={<Check />} title="Nothing to review" description="New AI drafts from your colleagues will appear here." /> : null}
      <SubmitError error={s.error} />
      <div className="space-y-3">
        {queue.data?.map((d) => (
          <DraftCard key={d.id} draft={d} actions={
            <div className="flex flex-wrap items-end gap-2">
              <div className="min-w-56 flex-1">
                <TextField label="Review note (optional)" value={notes[d.id] ?? ""} onChange={(e) => setNotes({ ...notes, [d.id]: e.target.value })} maxLength={1000} />
              </div>
              <Button icon={<Check />} disabled={s.busy} onClick={() => void s.run(null, () => post(`/api/ai/assistant/drafts/${d.id}/approve`, { note: notes[d.id] }))}>Approve</Button>
              <Button variant="danger" icon={<X />} disabled={s.busy} onClick={() => void s.run(null, () => post(`/api/ai/assistant/drafts/${d.id}/reject`, { note: notes[d.id] }))}>Reject</Button>
            </div>
          } />
        ))}
      </div>
    </Card>
  );
}

function SourcesTab() {
  const indexed = useApi<IndexedDocument[]>(KNOWLEDGE);
  const docs = useApi<DocumentSummary[]>("/api/core/documents/");
  const [documentId, setDocumentId] = useState("");
  const s = useSubmit([KNOWLEDGE], "Document added to the assistant's sources");

  if (indexed.error instanceof ApiError && indexed.error.status === 403) {
    return <Alert tone="info" title="You don't manage knowledge sources">Ask an administrator to add documents for the assistant.</Alert>;
  }

  const candidates = (docs.data ?? []).filter((d) => d.classification !== "phi");
  const chosen = documentId || candidates[0]?.id || "";
  return (
    <div className="grid gap-6 lg:grid-cols-[1fr_320px]">
      <Card title="Documents the assistant may use" icon={<Library />}>
        <QueryState error={indexed.error} isPending={indexed.isPending} label="knowledge sources" />
        {indexed.data ? (
          <DataTable caption="Knowledge sources" rows={indexed.data} rowKey={(d) => d.documentId}
            empty={<EmptyState illustration="documents" icon={<Library />} title="No sources yet" description="Add text documents from the library." />}
            columns={[
              { header: "Document", cell: (d) => <Link className="font-medium text-link hover:underline" to={`/documents/${d.documentId}`}>{d.title}</Link> },
              { header: "Version", cell: (d) => `v${d.documentVersion}` },
              { header: "Passages", cell: (d) => d.chunks },
              { header: "Flagged", cell: (d) => (d.flagged > 0 ? <Badge tone="danger">{d.flagged} withheld</Badge> : "—") },
              { header: "Added", cell: (d) => formatDate(d.indexedAt) },
            ]} />
        ) : null}
      </Card>
      <div className="space-y-6">
        <Card title="Add or refresh a source" icon={<BookOpen />}>
          {candidates.length === 0 ? <p className="text-sm text-text-muted">Upload a text document (.txt, .md, .csv) in Documents first.</p> : (
            <form className="space-y-3" onSubmit={(e) => void s.run(e, () => post(`/api/ai/assistant/knowledge/documents/${chosen}`, {}))}>
              <SelectField label="Document" value={chosen} onChange={(e) => setDocumentId(e.target.value)}>
                {candidates.map((d) => <option key={d.id} value={d.id}>{d.title} (v{d.currentVersion})</option>)}
              </SelectField>
              <SubmitError error={s.error} />
              {s.field("document") ? <Alert tone="danger" title={s.field("document")!} /> : null}
              <Button type="submit" disabled={s.busy}>Use as source</Button>
            </form>
          )}
        </Card>
        <HelpPanel title="What can be a source">
          Text documents only for now (PDF and Office text extraction is not available yet). Documents classified as health
          data (PHI) are never used. Passages that look like instructions to the AI are withheld from it and flagged here.
          Adding a document again picks up its latest version.
        </HelpPanel>
      </div>
    </div>
  );
}
