import { Alert, Button, Card, PageHeader } from "@healthos/ui-kit";
import { CheckCircle2, Download, FileArchive, ShieldAlert } from "lucide-react";
import { useState } from "react";
import { ApiError, download } from "../api";
import { useT } from "../i18n";

/** "Export all my data": the organization's records as one ZIP of spreadsheets, any time, with no lock-in. */
export function DataExportPage() {
  const t = useT();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState(false);
  const run = async () => {
    setBusy(true);
    setError(null);
    setDone(false);
    try {
      await download("/api/core/tenancy/export", `healthos-export-${new Date().toISOString().slice(0, 10)}.zip`);
      setDone(true);
    } catch (e) {
      setError(e instanceof ApiError ? e.message : t("Something went wrong. Please try again."));
    } finally {
      setBusy(false);
    }
  };
  const included = [
    t("Patients, consents, allergies and photos"),
    t("Appointments, visits, clinical notes and prescriptions"),
    t("Invoices, payments, credit notes, estimates and instalments"),
    t("Dental charts and eye records"),
    t("Stock, expenses and day closings"),
    t("Follow-ups, recalls, messages and patient feedback"),
    t("Doctors, working hours, price list and your organization profile and logo"),
  ];
  return (
    <div className="space-y-6">
      <PageHeader icon={<FileArchive />} tone="indigo" illustration="documents" title={t("Export all my data")}
        description={t("Your data belongs to you. Download everything as spreadsheets (CSV files in one ZIP) whenever you like: for your own backup, your accountant, or to move to another system.")}
        tips={[t("Opens in Excel, Google Sheets or LibreOffice"), t("Every export is recorded in the audit log")]} />
      <div className="grid gap-6 xl:grid-cols-[1fr_380px]">
        <Card title={t("What is included")} icon={<CheckCircle2 />} tone="green">
          <ul className="grid gap-2 sm:grid-cols-2">
            {included.map((x) => (
              <li key={x} className="flex gap-2 text-sm"><CheckCircle2 className="mt-0.5 h-4 w-4 shrink-0 text-success-text" aria-hidden="true" />{x}</li>
            ))}
          </ul>
          <p className="mt-4 text-xs text-text-muted">{t("Not included: the audit log and uploaded documents (download those from their own pages). A README in the ZIP explains each file.")}</p>
        </Card>
        <Card title={t("Download")} icon={<Download />} tone="indigo">
          <div className="space-y-4">
            <Alert tone="warning" title={t("Contains health information")}>
              {t("Keep the file somewhere safe, don't send it by ordinary e-mail or WhatsApp, and delete copies you no longer need.")}
            </Alert>
            <Button icon={<Download />} disabled={busy} onClick={() => void run()} className="w-full">{busy ? t("Preparing your file…") : t("Download everything (ZIP)")}</Button>
            <p className="flex gap-2 text-xs text-text-muted"><ShieldAlert className="h-4 w-4 shrink-0" aria-hidden="true" />{t("You need to have signed in with multi-factor authentication. Large clinics may take a minute.")}</p>
            {done ? <Alert tone="success" title={t("Your download has started")}>{t("Check your browser's downloads.")}</Alert> : null}
            {error ? <Alert tone="danger" title={t("Could not export")}>{error}</Alert> : null}
          </div>
        </Card>
      </div>
    </div>
  );
}
