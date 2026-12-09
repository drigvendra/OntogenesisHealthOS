import { Alert, Badge, Button, Card, DataTable, PageHeader, StatCard, TextAreaField } from "@healthos/ui-kit";
import { AlertTriangle, ArrowLeft, CheckCircle2, Copy, FileSpreadsheet, Rows3, Upload } from "lucide-react";
import { useState } from "react";
import { Link } from "react-router";
import { api } from "../api";
import { SubmitError, useSubmit } from "../common";
import { useT } from "../i18n";

export interface ImportRow {
  line: number; givenName: string | null; familyName: string | null; dateOfBirth: string | null; sex: string | null; phone: string | null; email: string | null;
  status: "ready" | "error" | "possible-duplicate" | "imported"; problems: string[]; duplicates: string[]; mrn: string | null;
}
export interface ImportResult { committed: boolean; total: number; ready: number; errors: number; possibleDuplicates: number; imported: number; rows: ImportRow[]; unrecognisedColumns: string[] }

const API = "/api/clinicos";
const SAMPLE = "given name,family name,date of birth,sex,mobile,email\nAsha,Example,1985-04-12,F,9800000001,asha@example.test\nRavi,Sample,03/11/1990,M,,\n";
const tone = (s: ImportRow["status"]) => (s === "imported" || s === "ready" ? "success" : s === "error" ? "danger" : "warning");
const label = (s: ImportRow["status"]) => (s === "possible-duplicate" ? "possible duplicate" : s);

/** Bring an existing patient list in from a spreadsheet: check first, then import. Nothing is saved by the check. */
export function PatientImportPage() {
  const t = useT();
  const [file, setFile] = useState<File | null>(null);
  const [result, setResult] = useState<ImportResult | null>(null);
  const [includeDuplicates, setIncludeDuplicates] = useState(false);
  const [reason, setReason] = useState("");
  const [show, setShow] = useState<"all" | "problems">("problems");
  const s = useSubmit(["/api/clinicos/patients"]);

  const send = (commit: boolean) => {
    if (!file) return;
    const form = new FormData();
    form.append("file", file);
    form.append("commit", String(commit));
    if (commit && includeDuplicates) { form.append("includeDuplicates", "true"); form.append("duplicateReason", reason); }
    void s.run(null, async () => setResult(await api<ImportResult>(`${API}/patients/import`, { method: "POST", body: form })));
  };

  const rows = result ? (show === "all" ? result.rows : result.rows.filter((r) => r.status !== "ready" && r.status !== "imported")) : [];
  return (
    <div className="space-y-6">
      <Link to="/clinic/patients" className="inline-flex items-center gap-1 text-sm text-text-muted hover:text-text"><ArrowLeft className="size-4" /> {t("Patients")}</Link>
      <PageHeader icon={<FileSpreadsheet />} title={t("Import patients")}
        description={t("Bring your existing patient list in from a spreadsheet saved as CSV. Check the file first; nothing is saved until you import.")} />
      <Alert tone="warning" title="Synthetic data only">This environment is for development and demonstration. Never import real patients.</Alert>
      <div className="grid gap-6 lg:grid-cols-[1fr_360px]">
        <Card title={t("1. Choose the file")} icon={<Upload />} tone="blue">
          <div className="space-y-3">
            <label className="block text-sm font-medium">
              {t("CSV file (up to 2 MB, 5,000 patients)")}
              <input type="file" accept=".csv,text/csv" className="mt-1.5 block w-full text-sm"
                onChange={(e) => { setFile(e.target.files?.[0] ?? null); setResult(null); }} />
            </label>
            <Button disabled={!file || s.busy} onClick={() => send(false)}>{t("Check file")}</Button>
            <SubmitError error={s.error} />
          </div>
        </Card>
        <Card title={t("What the file needs")}>
          <ul className="list-disc space-y-1 pl-5 text-sm">
            <li>A header row. Required columns: <b>given name</b> (or first name), <b>family name</b> (or surname), <b>date of birth</b>.</li>
            <li>Optional: sex (M/F/O), mobile, email.</li>
            <li>Dates as 2025-01-31 or 31/01/2025.</li>
            <li>Consent is not imported: record it when the patient next visits.</li>
          </ul>
          <a className="mt-3 inline-block text-sm text-link hover:underline" download="patients-sample.csv"
            href={`data:text/csv;charset=utf-8,${encodeURIComponent(SAMPLE)}`}>{t("Download a sample file")}</a>
        </Card>
      </div>

      {result ? (
        <Card title={result.committed ? t("Import finished") : t("2. Check the result")}>
          <div className="grid gap-3 sm:grid-cols-4">
            <StatCard icon={<Rows3 />} label={t("Rows")} value={result.total} />
            {result.committed ? <StatCard icon={<CheckCircle2 />} tone="green" label={t("Imported")} value={result.imported} /> : <StatCard icon={<CheckCircle2 />} tone="green" label={t("Ready")} value={result.ready} />}
            <StatCard icon={<Copy />} label={t("Possible duplicates")} value={result.possibleDuplicates} />
            <StatCard icon={<AlertTriangle />} tone="rose" label={t("With problems")} value={result.errors} />
          </div>
          {result.unrecognisedColumns.length > 0 ? (
            <p className="mt-3 text-sm text-text-muted">Columns not imported: {result.unrecognisedColumns.join(", ")}</p>
          ) : null}
          {!result.committed && result.ready + result.possibleDuplicates > 0 ? (
            <div className="mt-4 space-y-3 rounded-lg border border-border p-3">
              <p className="text-sm">
                Importing adds the {result.ready} ready {result.ready === 1 ? "row" : "rows"}. Rows with problems are never imported; fix them in the spreadsheet and import that file again.
              </p>
              {result.possibleDuplicates > 0 ? (
                <label className="flex items-center gap-2 text-sm">
                  <input type="checkbox" checked={includeDuplicates} onChange={(e) => setIncludeDuplicates(e.target.checked)} />
                  Also import the {result.possibleDuplicates} possible {result.possibleDuplicates === 1 ? "duplicate" : "duplicates"} as new patients
                </label>
              ) : null}
              {includeDuplicates ? <TextAreaField label="Reason (recorded with each patient)" value={reason} onChange={(e) => setReason(e.target.value)} rows={2} maxLength={500} required /> : null}
              <Button disabled={s.busy || (includeDuplicates && !reason.trim())} onClick={() => send(true)}>
                Import {result.ready + (includeDuplicates ? result.possibleDuplicates : 0)} patients
              </Button>
            </div>
          ) : null}
          <div className="mt-4 flex gap-3 text-sm" role="radiogroup" aria-label="Rows to show">
            <label className="flex items-center gap-1"><input type="radio" checked={show === "problems"} onChange={() => setShow("problems")} /> Needs attention</label>
            <label className="flex items-center gap-1"><input type="radio" checked={show === "all"} onChange={() => setShow("all")} /> All rows</label>
          </div>
          <DataTable caption="Import rows" rows={rows} rowKey={(r) => String(r.line)}
            empty={<p className="p-4 text-sm text-text-muted">Nothing needs attention.</p>}
            columns={[
              { header: "Line", cell: (r) => r.line },
              { header: "Patient", cell: (r) => <span>{[r.givenName, r.familyName].filter(Boolean).join(" ") || "—"}<span className="block text-xs text-text-muted">{r.dateOfBirth ?? "no date of birth"}{r.sex ? ` · ${r.sex}` : ""}</span></span> },
              { header: "Status", cell: (r) => <span><Badge tone={tone(r.status)}>{label(r.status)}</Badge>{r.mrn ? <span className="block text-xs text-text-muted">{r.mrn}</span> : null}</span> },
              { header: "Details", cell: (r) => <ul className="text-xs">{[...r.problems, ...r.duplicates.map((d) => `Looks like ${d}`)].map((p) => <li key={p}>{p}</li>)}</ul> },
            ]} />
        </Card>
      ) : null}
    </div>
  );
}
