import { Alert, Button, IconTile, PageHeader, StatCard, type Tone } from "@healthos/ui-kit";
import {
  ArrowLeft, CheckCircle2, Download, FileImage, FileSpreadsheet, FileText, FileUp, Fingerprint, History, Lock, Search, ShieldAlert, ShieldCheck, Upload,
} from "lucide-react";
import { useRef, useState, type DragEvent, type ReactNode, type RefObject } from "react";
import { Link, useParams } from "react-router";
import { api, download, upload, type DocumentInfo, type DocumentSummary } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";

const DOCUMENTS = "/api/core/documents/";
const ACCEPT = ".pdf,.png,.jpg,.jpeg,.txt,.csv,.json,.docx,.xlsx";

const CLASS: Record<string, [string, Tone, string]> = {
  phi: ["Health data", "rose", "bg-rose-50 text-rose-700"],
  pii: ["Personal data", "amber", "bg-amber-50 text-amber-700"],
  none: ["No personal data", "teal", "bg-teal-50 text-teal-700"],
};
const classOf = (c: string) => CLASS[c] ?? CLASS.none!;

const fileIcon = (name: string): ReactNode =>
  /\.(png|jpe?g)$/i.test(name) ? <FileImage /> : /\.(csv|xlsx)$/i.test(name) ? <FileSpreadsheet /> : <FileText />;

function formatBytes(n: number): string {
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / 1024 / 1024).toFixed(1)} MB`;
}

export function DocumentsPage() {
  const t = useT();
  const docs = useApi<DocumentSummary[]>(DOCUMENTS);
  const [query, setQuery] = useState("");
  const list = docs.data ?? [];
  const shown = list.filter((d) => d.title.toLowerCase().includes(query.trim().toLowerCase()));
  return (
    <div className="space-y-6">
      <PageHeader icon={<FileText />} tone="slate" illustration="documents" title={t("Documents")}
        description={t("Controlled files for this organization. Every upload becomes a new version with its own fingerprint; nothing is overwritten or deleted.")} />
      <div className="grid gap-4 sm:grid-cols-3">
        <StatCard icon={<FileText />} tone="slate" label={t("Documents")} value={list.length} />
        <StatCard icon={<History />} tone="indigo" label={t("Versions")} value={list.reduce((a, d) => a + d.currentVersion, 0)} />
        <StatCard icon={<Lock />} tone="rose" label={t("With health data")} value={list.filter((d) => d.classification === "phi").length} />
      </div>
      <div className="grid gap-6 lg:grid-cols-[1fr_340px]">
        <section aria-labelledby="library-h" className="space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <h2 id="library-h" className="text-lg font-semibold">{t("Library")}</h2>
            <label className="relative block w-full sm:w-64">
              <span className="sr-only">{t("Search documents")}</span>
              <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-text-muted" aria-hidden="true" />
              <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t("Search by title")} className="w-full rounded-lg border border-border bg-surface-raised py-2 pl-9 pr-3 text-sm" />
            </label>
          </div>
          <QueryState error={docs.error} isPending={docs.isPending} label={t("documents")} />
          {docs.data && list.length === 0 ? (
            <div className="rounded-2xl border-2 border-dashed border-border p-10 text-center">
              <IconTile tone="slate" size="lg"><FileUp /></IconTile>
              <p className="mt-3 font-semibold">{t("No documents yet")}</p>
              <p className="text-sm text-text-muted">{t("Drop the first file on the upload box.")}</p>
            </div>
          ) : null}
          <ul className="grid gap-3 sm:grid-cols-2">
            {shown.map((d) => {
              const [label, tone, chip] = classOf(d.classification);
              return (
                <li key={d.id} className="group flex items-start gap-3 rounded-xl border border-border bg-surface-raised p-4 shadow-sm transition hover:-translate-y-0.5 hover:shadow-md">
                  <IconTile tone={tone} size="lg"><FileText /></IconTile>
                  <div className="min-w-0 flex-1">
                    <Link className="line-clamp-2 font-medium text-link hover:underline" to={`/documents/${d.id}`}>{d.title}</Link>
                    <p className="mt-1 flex flex-wrap items-center gap-2 text-xs text-text-muted">
                      <span className={`rounded-full px-2 py-0.5 font-medium ${chip}`}>{t(label)}</span>
                      <span>{formatDate(d.createdAt)}</span>
                    </p>
                  </div>
                  <span className="rounded-md bg-surface-sunken px-2 py-0.5 font-mono text-xs font-semibold">v{d.currentVersion}</span>
                </li>
              );
            })}
          </ul>
        </section>
        <UploadDocument />
      </div>
    </div>
  );
}

function UploadDocument() {
  const t = useT();
  const [title, setTitle] = useState("");
  const [classification, setClassification] = useState("none");
  const file = useRef<HTMLInputElement>(null);
  const s = useSubmit([DOCUMENTS], t("Document uploaded"));
  const [round, setRound] = useState(0);

  return (
    <section aria-labelledby="upload-h" className="h-fit rounded-2xl border border-border bg-surface-raised p-4 shadow-sm lg:sticky lg:top-20">
      <h2 id="upload-h" className="mb-3 flex items-center gap-2 font-semibold"><IconTile tone="blue" size="sm"><Upload /></IconTile>{t("Upload a document")}</h2>
      <form className="space-y-3" onSubmit={(e) => void s.run(e, () => {
        const form = new FormData();
        form.append("title", title);
        form.append("classification", classification);
        const f = file.current?.files?.[0];
        if (f) form.append("file", f);
        return upload(DOCUMENTS, form);
      }).then((ok) => { if (ok) { setTitle(""); if (file.current) file.current.value = ""; setRound(round + 1); } })}>
        <DropZone key={round} inputRef={file} error={s.field("file")} onPicked={(name) => { if (!title) setTitle(name.replace(/\.[^.]+$/, "")); }} />
        <label className="block text-sm"><span className="mb-1 block font-medium">{t("Title")}</span>
          <input value={title} onChange={(e) => setTitle(e.target.value)} required maxLength={200} aria-invalid={s.field("title") ? true : undefined}
            className="w-full rounded-lg border border-border bg-surface px-3 py-2 text-sm" />
          {s.field("title") ? <span className="mt-1 block text-xs text-danger-text">{s.field("title")}</span> : null}
        </label>
        <fieldset>
          <legend className="mb-1 text-sm font-medium">{t("What it contains")}</legend>
          <div className="grid gap-1.5">
            {Object.entries(CLASS).reverse().map(([value, [label, tone]]) => (
              <label key={value} className={`flex cursor-pointer items-center gap-2 rounded-lg border px-3 py-2 text-sm ${classification === value ? "border-brand-600 bg-brand-50/40" : "border-border"}`}>
                <input type="radio" name="classification" value={value} checked={classification === value} onChange={() => setClassification(value)} />
                <IconTile tone={tone} size="sm">{value === "none" ? <ShieldCheck /> : <Lock />}</IconTile>{t(label)}
              </label>
            ))}
          </div>
        </fieldset>
        <SubmitError error={s.error} />
        <Button type="submit" icon={<Upload />} disabled={s.busy}>{s.busy ? t("Uploading…") : t("Upload")}</Button>
        <p className="text-xs text-text-muted">{t("PDF, images, text, CSV, JSON and Office files. The content is checked against the extension. Use synthetic data only here; malware scanning is not configured yet.")}</p>
      </form>
    </section>
  );
}

/** A file picker that also accepts a dropped file and shows which file is ready to upload. */
function DropZone({ inputRef, error, onPicked }: { inputRef: RefObject<HTMLInputElement | null>; error?: string; onPicked?: (name: string) => void }) {
  const t = useT();
  const [over, setOver] = useState(false);
  const [picked, setPicked] = useState<string | null>(null);
  const take = (files: FileList | null) => {
    const f = files?.[0];
    setPicked(f ? `${f.name} · ${formatBytes(f.size)}` : null);
    if (f) onPicked?.(f.name);
  };
  const onDrop = (e: DragEvent) => {
    e.preventDefault();
    setOver(false);
    if (inputRef.current && e.dataTransfer.files.length > 0) {
      inputRef.current.files = e.dataTransfer.files;
      take(e.dataTransfer.files);
    }
  };
  return (
    <label onDragOver={(e) => { e.preventDefault(); setOver(true); }} onDragLeave={() => setOver(false)} onDrop={onDrop}
      className={`flex cursor-pointer flex-col items-center justify-center gap-1 rounded-xl border-2 border-dashed p-5 text-center text-sm transition ${over ? "border-brand-600 bg-brand-50/60" : error ? "border-danger-600" : "border-border hover:border-brand-600 hover:bg-brand-50/30"}`}>
      <FileUp className={`h-7 w-7 ${over ? "text-link" : "text-text-muted"}`} aria-hidden="true" />
      <span className="font-medium">{picked ?? t("Drop a file here or click to choose")}</span>
      {!picked ? <span className="text-xs text-text-muted">{t("Up to the size your administrator allows")}</span> : null}
      <input ref={inputRef} type="file" accept={ACCEPT} required className="sr-only" aria-label={t("File")} aria-invalid={error ? true : undefined}
        onChange={(e) => take(e.target.files)} />
      {error ? <span className="text-xs text-danger-text">{error}</span> : null}
    </label>
  );
}

export function DocumentPage() {
  const t = useT();
  const { documentId } = useParams();
  const path = `/api/core/documents/${documentId}`;
  const doc = useApi<DocumentInfo>(path);
  const [downloadFailed, setDownloadFailed] = useState(false);
  const [checks, setChecks] = useState<Record<number, boolean>>({});
  const file = useRef<HTMLInputElement>(null);
  const s = useSubmit([path, DOCUMENTS], t("New version uploaded"));
  const [round, setRound] = useState(0);

  async function verify(version: number) {
    const r = await api<{ intact: boolean }>(`${path}/versions/${version}/verify`);
    setChecks((c) => ({ ...c, [version]: r.intact }));
  }

  return (
    <div className="space-y-6">
      <Link to="/documents" className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {t("All documents")}</Link>
      <QueryState error={doc.error} isPending={doc.isPending} label={t("document")} />
      {doc.data ? (
        <>
          <PageHeader icon={<FileText />} tone={classOf(doc.data.classification)[1]} title={doc.data.title}
            description={<>{t("Current version v{v}", { v: doc.data.currentVersion })} · <span className={`rounded-full px-2 py-0.5 text-xs font-medium ${classOf(doc.data.classification)[2]}`}>{t(classOf(doc.data.classification)[0])}</span></>} />
          <div className="grid gap-6 lg:grid-cols-[1fr_340px]">
            <section aria-labelledby="versions-h">
              <h2 id="versions-h" className="mb-1 flex items-center gap-2 text-lg font-semibold"><History className="h-5 w-5 text-text-muted" aria-hidden="true" />{t("Versions")}</h2>
              <p className="mb-3 text-sm text-text-muted">{t("Each version is stored once and never changed. Verify recomputes the fingerprint from the stored bytes.")}</p>
              <ol className="relative ml-4 space-y-3 border-l-2 border-border pl-6">
                {[...doc.data.versions].reverse().map((v, i) => (
                  <li key={v.version} className="relative">
                    <span className="absolute -left-[39px] top-3"><IconTile tone={i === 0 ? "blue" : "slate"} solid={i === 0} size="sm">{fileIcon(v.fileName)}</IconTile></span>
                    <div className="rounded-xl border border-border bg-surface-raised p-4 shadow-sm">
                      <div className="flex flex-wrap items-center gap-2">
                        <span className="font-mono text-sm font-semibold">v{v.version}</span>
                        {i === 0 ? <span className="rounded-full bg-blue-50 px-2 py-0.5 text-xs font-medium text-blue-700">{t("Current")}</span> : null}
                        <span className="truncate text-sm">{v.fileName}</span>
                        <span className="text-xs text-text-muted">{formatBytes(v.sizeBytes)} · {formatDate(v.createdAt)}</span>
                      </div>
                      <p className="mt-1 flex items-center gap-1 text-xs text-text-muted"><Fingerprint className="h-3.5 w-3.5" aria-hidden="true" /><code title={v.sha256}>{v.sha256.slice(0, 24)}…</code>
                        <span className="ml-2">{v.scanStatus === "not-scanned" ? t("not scanned") : v.scanStatus}</span></p>
                      <div className="mt-2 flex flex-wrap items-center gap-2">
                        <Button variant="secondary" icon={<Download />} aria-label={t("Download version {v}", { v: v.version })}
                          onClick={() => void download(`${path}/content?version=${v.version}`, v.fileName).then(() => setDownloadFailed(false), () => setDownloadFailed(true))}>{t("Download")}</Button>
                        <Button variant="ghost" icon={<Fingerprint />} aria-label={t("Verify version {v}", { v: v.version })} onClick={() => void verify(v.version)}>{t("Verify")}</Button>
                        {checks[v.version] === true ? <span className="inline-flex items-center gap-1 text-sm font-medium text-success-text"><CheckCircle2 className="h-4 w-4" aria-hidden="true" />{t("intact")}</span>
                          : checks[v.version] === false ? <span className="inline-flex items-center gap-1 text-sm font-medium text-danger-text"><ShieldAlert className="h-4 w-4" aria-hidden="true" />{t("altered")}</span> : null}
                      </div>
                    </div>
                  </li>
                ))}
              </ol>
              {downloadFailed ? <div className="mt-4"><Alert tone="danger" title={t("The download failed. Try again.")} /></div> : null}
              {Object.values(checks).includes(false) ? (
                <div className="mt-4"><Alert tone="danger" title={t("Stored content no longer matches its fingerprint")}>{t("Report this to your security officer.")}</Alert></div>
              ) : null}
            </section>
            <section aria-labelledby="newv-h" className="h-fit rounded-2xl border border-border bg-surface-raised p-4 shadow-sm">
              <h2 id="newv-h" className="mb-3 flex items-center gap-2 font-semibold"><IconTile tone="blue" size="sm"><FileUp /></IconTile>{t("Upload a new version")}</h2>
              <form className="space-y-3" onSubmit={(e) => void s.run(e, () => {
                const form = new FormData();
                const f = file.current?.files?.[0];
                if (f) form.append("file", f);
                return upload(`${path}/versions`, form);
              }).then((ok) => { if (ok) { if (file.current) file.current.value = ""; setRound(round + 1); } })}>
                <DropZone key={round} inputRef={file} error={s.field("file")} />
                <Button type="submit" icon={<Upload />} disabled={s.busy}>{t("Upload version")}</Button>
                <SubmitError error={s.error} />
              </form>
            </section>
          </div>
        </>
      ) : null}
    </div>
  );
}
