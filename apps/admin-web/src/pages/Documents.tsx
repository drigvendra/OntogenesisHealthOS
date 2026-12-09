import { Alert, Badge, Button, Card, DataTable, EmptyState, HelpPanel, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { ArrowLeft, Download, FileText, FileUp, Fingerprint, History, Upload } from "lucide-react";
import { useRef, useState, type RefObject } from "react";
import { Link, useParams } from "react-router";
import { api, download, upload, type DocumentInfo, type DocumentSummary } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";

const DOCUMENTS = "/api/core/documents/";
const ACCEPT = ".pdf,.png,.jpg,.jpeg,.txt,.csv,.json,.docx,.xlsx";

const classificationTone = (c: string) => (c === "phi" ? "danger" : c === "pii" ? "warning" : "neutral");

function formatBytes(n: number): string {
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / 1024 / 1024).toFixed(1)} MB`;
}

export function DocumentsPage() {
  const docs = useApi<DocumentSummary[]>(DOCUMENTS);
  return (
    <div className="space-y-6">
      <PageHeader icon={<FileText />} tone="slate" title="Documents"
        description="Controlled files for this organization. Every upload becomes a new immutable version with a SHA-256 fingerprint; nothing is overwritten or deleted." />
      <div className="grid gap-6 lg:grid-cols-[1fr_320px]">
        <Card title="Library" icon={<FileText />} tone="slate">
          <QueryState error={docs.error} isPending={docs.isPending} label="documents" />
          {docs.data ? (
            <DataTable caption="Documents" rows={docs.data} rowKey={(d) => d.id}
              empty={<EmptyState illustration="documents" icon={<FileUp />} title="No documents yet" description="Upload the first file with the form on this page." />}
              columns={[
                { header: "Title", cell: (d) => <Link className="font-medium text-link hover:underline" to={`/documents/${d.id}`}>{d.title}</Link> },
                { header: "Classification", cell: (d) => <Badge tone={classificationTone(d.classification)}>{d.classification}</Badge> },
                { header: "Version", cell: (d) => `v${d.currentVersion}` },
                { header: "Created", cell: (d) => formatDate(d.createdAt) },
              ]} />
          ) : null}
        </Card>
        <div className="space-y-6">
          <UploadDocument />
          <HelpPanel title="About document control">
            Allowed types: PDF, images, text, CSV, JSON and Office files. The file's content is checked against its extension.
            Use synthetic data only in this environment. Malware scanning is not configured yet, so versions show "not scanned".
          </HelpPanel>
        </div>
      </div>
    </div>
  );
}

function UploadDocument() {
  const [title, setTitle] = useState("");
  const [classification, setClassification] = useState("none");
  const file = useRef<HTMLInputElement>(null);
  const s = useSubmit([DOCUMENTS], "Document uploaded");

  return (
    <Card title="Upload a document" icon={<Upload />} tone="blue">
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => {
        const form = new FormData();
        form.append("title", title);
        form.append("classification", classification);
        const f = file.current?.files?.[0];
        if (f) form.append("file", f);
        return upload(DOCUMENTS, form);
      }).then((ok) => { if (ok) { setTitle(""); if (file.current) file.current.value = ""; } })}>
        <TextField label="Title" value={title} onChange={(e) => setTitle(e.target.value)} error={s.field("title")} required maxLength={200} />
        <SelectField label="Classification" value={classification} onChange={(e) => setClassification(e.target.value)}>
          <option value="none">No personal data</option>
          <option value="pii">Personal data (PII)</option>
          <option value="phi">Health data (PHI)</option>
        </SelectField>
        <FileInput inputRef={file} error={s.field("file")} />
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Upload />} disabled={s.busy}>{s.busy ? "Uploading…" : "Upload"}</Button>
      </form>
    </Card>
  );
}

function FileInput({ inputRef, error }: { inputRef: RefObject<HTMLInputElement | null>; error?: string }) {
  return (
    <label className="block text-sm">
      <span className="mb-1 block font-medium">File</span>
      <input ref={inputRef} type="file" accept={ACCEPT} required aria-invalid={error ? true : undefined}
        className="block w-full text-sm file:mr-3 file:rounded-md file:border-0 file:bg-brand-50 file:px-3 file:py-1.5 file:font-medium file:text-link" />
      {error ? <span className="mt-1 block text-xs text-danger-text">{error}</span> : null}
    </label>
  );
}

export function DocumentPage() {
  const { documentId } = useParams();
  const path = `/api/core/documents/${documentId}`;
  const doc = useApi<DocumentInfo>(path);
  const [downloadFailed, setDownloadFailed] = useState(false);
  const [checks, setChecks] = useState<Record<number, boolean>>({});
  const file = useRef<HTMLInputElement>(null);
  const s = useSubmit([path, DOCUMENTS], "New version uploaded");

  async function verify(version: number) {
    const r = await api<{ intact: boolean }>(`${path}/versions/${version}/verify`);
    setChecks((c) => ({ ...c, [version]: r.intact }));
  }

  return (
    <div className="space-y-6">
      <Link to="/documents" className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> All documents</Link>
      <QueryState error={doc.error} isPending={doc.isPending} label="document" />
      {doc.data ? (
        <>
          <PageHeader icon={<FileText />} tone="slate" title={doc.data.title}
            description={<>Current version v{doc.data.currentVersion} · <Badge tone={classificationTone(doc.data.classification)}>{doc.data.classification}</Badge></>} />
          <Card title="Versions" icon={<History />} tone="slate" description="Each version is stored once and never changed. Verify recomputes the fingerprint from the stored bytes.">
            <DataTable caption="Versions" rows={[...doc.data.versions].reverse()} rowKey={(v) => String(v.version)} empty="No versions."
              columns={[
                { header: "Version", cell: (v) => `v${v.version}` },
                { header: "File", cell: (v) => v.fileName },
                { header: "Size", cell: (v) => formatBytes(v.sizeBytes) },
                { header: "SHA-256", cell: (v) => <code className="text-xs" title={v.sha256}>{v.sha256.slice(0, 16)}…</code> },
                { header: "Scan", cell: (v) => <Badge tone={v.scanStatus === "clean" ? "success" : v.scanStatus === "not-scanned" ? "neutral" : "danger"}>{v.scanStatus}</Badge> },
                { header: "Uploaded", cell: (v) => formatDate(v.createdAt) },
                {
                  header: "Actions",
                  cell: (v) => (
                    <div className="flex flex-wrap items-center gap-2">
                      <Button variant="ghost" icon={<Download />} aria-label={`Download version ${v.version}`}
                        onClick={() => void download(`${path}/content?version=${v.version}`, v.fileName).then(() => setDownloadFailed(false), () => setDownloadFailed(true))}>Download</Button>
                      <Button variant="ghost" icon={<Fingerprint />} aria-label={`Verify version ${v.version}`} onClick={() => void verify(v.version)}>Verify</Button>
                      {checks[v.version] === true ? <Badge tone="success">intact</Badge> : checks[v.version] === false ? <Badge tone="danger">altered</Badge> : null}
                    </div>
                  ),
                },
              ]} />
            {downloadFailed ? <div className="mt-4"><Alert tone="danger" title="The download failed. Try again." /></div> : null}
            {Object.values(checks).includes(false) ? (
              <div className="mt-4"><Alert tone="danger" title="Stored content no longer matches its fingerprint">Report this to your security officer.</Alert></div>
            ) : null}
          </Card>
          <Card title="Upload a new version" icon={<FileUp />}>
            <form className="flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => {
              const form = new FormData();
              const f = file.current?.files?.[0];
              if (f) form.append("file", f);
              return upload(`${path}/versions`, form);
            }).then((ok) => { if (ok && file.current) file.current.value = ""; })}>
              <FileInput inputRef={file} error={s.field("file")} />
              <Button type="submit" icon={<Upload />} disabled={s.busy}>Upload version</Button>
              <SubmitError error={s.error} />
            </form>
          </Card>
        </>
      ) : null}
    </div>
  );
}
