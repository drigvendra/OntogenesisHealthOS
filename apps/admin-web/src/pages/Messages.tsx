import { Alert, Badge, Button, Card, DataTable, EmptyState, PageHeader, SelectField, TextAreaField } from "@healthos/ui-kit";
import { ArrowLeft, BellRing, MessageSquareText, Play, Save } from "lucide-react";
import { useEffect, useState } from "react";
import { Link } from "react-router";
import { post, put } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";

interface MessagingStatus { enabled: boolean; channel: string; language: string; provider: string; providerConfigured: boolean; appointmentHoursBefore: number; recallDaysBefore: number }
export interface PatientMessage {
  id: string; patientId: string; patientName: string | null; kind: string; subjectId: string; scheduledFor: string; eventAt: string; status: string; statusReason: string | null;
  channel: string | null; recipient: string | null; body: string | null; provider: string | null; attempts: number; createdAt: string; processedAt: string | null;
}
interface MessageTemplate { kind: string; language: string; body: string; custom: boolean; placeholders: string[] }

const API = "/api/clinicos";
const kindLabel = (k: string) => (k === "appointment-reminder" ? "Appointment reminder" : "Recall reminder");
const statusTone = (s: string) => (s === "sent" ? "success" : s === "failed" ? "danger" : s === "queued" ? "info" : s === "not-sent" ? "warning" : "neutral");

export function MessageStatusBadge({ status }: { status: string }) {
  return <Badge tone={statusTone(status)}>{status === "not-sent" ? "not sent" : status}</Badge>;
}

export function MessagesPage() {
  const status = useApi<MessagingStatus>(`${API}/messages/status`);
  const caps = useApi<{ manageMessages?: boolean }>(`${API}/me`).data;
  const [filter, setFilter] = useState("");
  const list = useApi<PatientMessage[]>(`${API}/messages${filter ? `?status=${filter}` : ""}`);
  const run = useSubmit([`${API}/messages`, `${API}/messages?status=${filter}`], "Reminders processed");
  const s = status.data;
  return (
    <div className="space-y-6">
      <Link to="/clinic" className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> Clinic</Link>
      <PageHeader icon={<BellRing />} tone="amber" illustration="booking" tips={["Appointment and recall reminders", "Edit the wording in English or Hindi", "See what was queued and why"]} title="Patient reminders"
        description="Appointment and recall reminders for patients who have agreed to be contacted. Messages never contain clinical details."
        actions={caps?.manageMessages ? <Button variant="secondary" icon={<Play />} disabled={run.busy} onClick={() => void run.run(null, () => post(`${API}/messages/run`, {}))}>Run now</Button> : undefined} />
      <QueryState error={status.error} isPending={status.isPending} label="messaging status" />
      {s ? (
        s.providerConfigured
          ? <Alert tone="success" title={`Delivering by ${s.channel.toUpperCase()} through ${s.provider}`} />
          : (
            <Alert tone="warning" title="No messaging provider is configured — reminders are not sent">
              Reminders are prepared and listed below as “not sent” so you can check them. Sending by SMS or WhatsApp needs a provider account
              (and in India, DLT sender and template registration), set up by your HealthOS administrator.
            </Alert>
          )
      ) : null}
      {s ? (
        <p className="text-sm text-text-muted">
          {s.enabled ? "Reminders are on" : "Reminders are off"} · appointments {s.appointmentHoursBefore} hours before · recalls {s.recallDaysBefore} days before ·
          language {s.language === "hi" ? "Hindi" : "English"} · change these in Configuration.
        </p>
      ) : null}
      <SubmitError error={run.error} />
      <div className="grid gap-6 xl:grid-cols-[1fr_420px]">
        <Card title="Outbox" icon={<MessageSquareText />} actions={<SelectField label="Status" value={filter} onChange={(e) => setFilter(e.target.value)}>
          <option value="">All</option><option value="queued">Queued</option><option value="sent">Sent</option><option value="not-sent">Not sent</option>
          <option value="skipped">Skipped</option><option value="failed">Failed</option><option value="cancelled">Cancelled</option>
        </SelectField>}>
          <QueryState error={list.error} isPending={list.isPending} label="messages" />
          {list.data ? (
            <DataTable caption="Patient messages" rows={list.data} rowKey={(m) => m.id}
              empty={<EmptyState illustration="calendar" icon={<BellRing />} title="No reminders yet" description="Reminders appear here as appointments and recalls come up." />}
              columns={[
                { header: "Patient", cell: (m) => <Link className="font-medium text-link hover:underline" to={`/clinic/patients/${m.patientId}`}>{m.patientName}</Link> },
                { header: "Reminder", cell: (m) => <span>{kindLabel(m.kind)}<span className="block text-xs text-text-muted">for {formatDate(m.eventAt)}</span></span> },
                { header: "Status", cell: (m) => <span><MessageStatusBadge status={m.status} />{m.statusReason ? <span className="block text-xs text-text-muted">{m.statusReason}</span> : null}</span> },
                { header: "Message", cell: (m) => (m.body ? <span className="text-xs">{m.body}<span className="block text-text-muted">{m.channel?.toUpperCase()} to {m.recipient}</span></span> : <span className="text-xs text-text-muted">Due {formatDate(m.scheduledFor)}</span>) },
              ]} />
          ) : null}
        </Card>
        <TemplateEditor canEdit={!!caps?.manageMessages} />
      </div>
    </div>
  );
}

function TemplateEditor({ canEdit }: { canEdit: boolean }) {
  const templates = useApi<MessageTemplate[]>(`${API}/message-templates`);
  const [kind, setKind] = useState("appointment-reminder");
  const [language, setLanguage] = useState("en");
  const current = templates.data?.find((t) => t.kind === kind && t.language === language);
  const [body, setBody] = useState("");
  const [preview, setPreview] = useState<string | null>(null);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const save = useSubmit([`${API}/message-templates`], "Template saved");
  useEffect(() => { if (current) setBody(current.body); }, [current]);
  useEffect(() => {
    if (!body.trim()) { setPreview(null); return; }
    const t = setTimeout(() => {
      void post<string>(`${API}/message-templates/preview`, { kind, language, body })
        .then((p) => { setPreview(p); setPreviewError(null); })
        .catch((e: unknown) => { setPreview(null); setPreviewError(e instanceof Error ? e.message : "Preview failed."); });
    }, 300);
    return () => clearTimeout(t);
  }, [body, kind, language]);
  return (
    <Card title="Message wording" icon={<MessageSquareText />} description="Use the placeholders; they are filled in for each patient. Keep messages short and free of clinical details.">
      <QueryState error={templates.error} isPending={templates.isPending} label="templates" />
      {current ? (
        <form className="space-y-3" onSubmit={(e) => void save.run(e, () => put(`${API}/message-templates`, { kind, language, body }))}>
          <div className="grid grid-cols-2 gap-2">
            <SelectField label="Reminder" value={kind} onChange={(e) => setKind(e.target.value)}>
              <option value="appointment-reminder">Appointment</option><option value="recall-reminder">Recall</option>
            </SelectField>
            <SelectField label="Language" value={language} onChange={(e) => setLanguage(e.target.value)}>
              <option value="en">English</option><option value="hi">हिन्दी (Hindi)</option>
            </SelectField>
          </div>
          <p className="text-xs text-text-muted">{current.custom ? "Your clinic's wording" : "Built-in wording"}</p>
          <TextAreaField label="Message" value={body} onChange={(e) => setBody(e.target.value)} rows={4} maxLength={600} disabled={!canEdit} />
          <div className="flex flex-wrap gap-1" aria-label="Placeholders">
            {current.placeholders.map((p) => (
              <button key={p} type="button" disabled={!canEdit} onClick={() => setBody(`${body}{${p}}`)}
                className="rounded-md border border-border bg-surface-sunken px-2 py-0.5 font-mono text-xs hover:border-brand-600 disabled:opacity-50">{`{${p}}`}</button>
            ))}
          </div>
          <div className="rounded-lg border border-border bg-surface p-3" aria-live="polite">
            <p className="text-xs font-medium text-text-muted">Preview (sample patient)</p>
            {preview ? <p className="mt-1 text-sm">{preview}</p> : null}
            {previewError ? <p className="mt-1 text-sm text-danger-text">{previewError}</p> : null}
            <p className="mt-1 text-xs text-text-muted">{body.length} characters{body.length > 160 ? " · longer than one SMS" : ""}</p>
          </div>
          <SubmitError error={save.error} />
          {canEdit ? <Button type="submit" icon={<Save />} disabled={save.busy}>Save wording</Button> : null}
        </form>
      ) : null}
    </Card>
  );
}
