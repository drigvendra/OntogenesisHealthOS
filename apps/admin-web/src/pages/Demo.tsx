import { Alert, Button, Card } from "@healthos/ui-kit";
import { useQueryClient } from "@tanstack/react-query";
import { Sparkles } from "lucide-react";
import { useState } from "react";
import { ApiError, post, type NavigationItem } from "../api";
import { SubmitError, useApi } from "../common";
import { useT } from "../i18n";

interface DemoSeedResult {
  practitioners: number; priceItems: number; patients: number; appointments: number; encounters: number; invoices: number;
  estimates: number; followUps: number; patientIds: string[]; skipped: string[];
}
interface DentalDemoResult { findings: number; planItems: number; recalls: number; skipped: string[] }
interface VisionDemoResult { exams: number; procedures: number; skipped: string[] }
interface GeneralDemoResult { vitalSigns: number; skipped: string[] }

/**
 * Offered only while the clinic has no patients and the deployment allows demo data (the server decides): fills the clinic
 * with invented patients and a realistic week so staff can practise before go-live.
 */
export function DemoDataCard() {
  const t = useT();
  const qc = useQueryClient();
  const navigation = useApi<NavigationItem[]>("/api/core/navigation?appName=admin-web");
  const dental = (navigation.data ?? []).some((n) => n.moduleId === "specialty.dental");
  const vision = (navigation.data ?? []).some((n) => n.moduleId === "specialty.vision");
  const general = (navigation.data ?? []).some((n) => n.moduleId === "specialty.general");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [done, setDone] = useState<{ core: DemoSeedResult; dental: DentalDemoResult | null; vision: VisionDemoResult | null; general: GeneralDemoResult | null } | null>(null);

  async function fill() {
    setBusy(true);
    setError(null);
    try {
      const core = await post<DemoSeedResult>("/api/clinicos/demo-data", { profile: dental ? "dental" : vision ? "eye" : "general" });
      const teeth = dental ? await post<DentalDemoResult>("/api/specialty/dental/demo-data", { patientIds: core.patientIds }) : null;
      const eyes = vision ? await post<VisionDemoResult>("/api/specialty/vision/demo-data", { patientIds: core.patientIds }) : null;
      const vitals = general ? await post<GeneralDemoResult>("/api/specialty/general/demo-data", { patientIds: core.patientIds }) : null;
      setDone({ core, dental: teeth, vision: eyes, general: vitals });
      await qc.invalidateQueries();
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, t("Something went wrong. Try again.")));
    } finally {
      setBusy(false);
    }
  }

  if (done) {
    const skipped = [...done.core.skipped, ...(done.dental?.skipped ?? []), ...(done.vision?.skipped ?? []), ...(done.general?.skipped ?? [])];
    return (
      <Alert tone="success" title={t("Demo data added")}>
        {t("{patients} invented patients, {appointments} appointments, {encounters} visits with draft notes and {invoices} invoices.", {
          patients: done.core.patients, appointments: done.core.appointments, encounters: done.core.encounters, invoices: done.core.invoices,
        })}{" "}
        {done.dental ? t("Dental charts: {findings} findings, {items} planned treatments, {recalls} recalls.", { findings: done.dental.findings, items: done.dental.planItems, recalls: done.dental.recalls }) : null}{" "}
        {done.vision ? t("Eye records: {exams} examinations and {procedures} procedures with follow-up visits.", { exams: done.vision.exams, procedures: done.vision.procedures }) : null}{" "}
        {done.general ? t("Vital signs: {n} readings over the last three months.", { n: done.general.vitalSigns }) : null}{" "}
        {t("Notes are left unsigned for a clinician to review and sign.")}
        {skipped.length ? <span className="mt-1 block text-xs">{t("{n} items could not be added.", { n: skipped.length })}</span> : null}
      </Alert>
    );
  }

  return (
    <Card title={t("Try it with demo data")} icon={<Sparkles />} tone="indigo"
      description={t("This clinic has no patients yet. Fill it with invented patients, a week of appointments, example prices and a few visits, to practise before real patients are entered.")}>
      <ul className="mb-4 list-disc space-y-1 pl-5 text-sm text-text-muted">
        <li>{t("Everything is made up: names, dates of birth and email addresses at example.com. No phone numbers, so no reminder can reach anyone.")}</li>
        <li>{t("It is added as you, through the normal screens' rules, and recorded in the audit log.")}</li>
        <li>{t("Only possible while the clinic has no patients, so it never mixes with real records.")}</li>
      </ul>
      <SubmitError error={error} />
      <Button icon={<Sparkles />} onClick={() => void fill()} disabled={busy || navigation.isPending}>{busy ? t("Adding demo data…") : t("Fill with demo data")}</Button>
    </Card>
  );
}
