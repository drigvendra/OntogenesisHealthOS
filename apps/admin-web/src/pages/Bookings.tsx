import { Alert, Badge, Button, Card, EmptyState, PageHeader, SelectField } from "@healthos/ui-kit";
import { Check, Copy, Globe, Inbox, Printer, QrCode } from "lucide-react";
import { useEffect, useState } from "react";
import { Link } from "react-router";
import { post, type PatientSummary } from "../api";
import { formatDate, QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { InlineAsk } from "./Prescriptions";

interface BookingRequest {
  id: string; reference: string; practitionerId: string; practitionerName: string; startsAt: string; minutes: number; name: string; phone: string; reason: string | null;
  status: "pending" | "confirmed" | "declined"; createdAt: string; decidedAt: string | null; declineReason: string | null; patientId: string | null; appointmentId: string | null;
  possiblePatients: PatientSummary[];
}

const API = "/api/clinicos";

/** The front desk's view of online booking: the clinic's link and QR to share, and requests to confirm or decline. */
export function BookingRequestsPage({ tenantCode }: { tenantCode: string | null }) {
  const t = useT();
  const [status, setStatus] = useState("pending");
  const list = useApi<BookingRequest[]>(`${API}/booking-requests?status=${status}`);
  const settings = useApi<{ enabled: boolean }>(`${API}/booking/settings`);
  const path = `${API}/booking-requests?status=${status}`;
  return (
    <div className="space-y-6">
      <PageHeader icon={<Globe />} tone="violet" illustration="booking" tips={[t("Share your booking link and QR"), t("Confirm requests in one click"), t("Patients book from their phone")]} title={t("Online bookings")}
        description={t("People ask for a free time on your booking page; nothing is booked until you confirm. Call them back after confirming or declining.")} />
      {settings.data && !settings.data.enabled ? (
        <Alert tone="info" title={t("Online booking is switched off")}>
          {t("Switch it on in Configuration (clinicos.booking.enabled). Free times come from each practitioner's working hours.")}
        </Alert>
      ) : null}
      <div className="grid gap-6 xl:grid-cols-[1fr_340px]">
        <Card title={t("Requests")} icon={<Inbox />} tone="violet"
          actions={<SelectField label={t("Show")} value={status} onChange={(e) => setStatus(e.target.value)}>
            <option value="pending">{t("Waiting for you")}</option><option value="confirmed">{t("Confirmed")}</option><option value="declined">{t("Declined")}</option>
          </SelectField>}>
          <QueryState error={list.error} isPending={list.isPending} label={t("booking requests")} />
          {list.data && list.data.length === 0 ? <EmptyState illustration="calendar" title={status === "pending" ? t("No requests waiting") : t("Nothing here yet")} /> : null}
          <ul className="space-y-3">
            {(list.data ?? []).map((r) => <RequestItem key={r.id} r={r} invalidate={[path, `${API}/booking-requests?status=pending`]} />)}
          </ul>
        </Card>
        {tenantCode ? <BookingLinkCard code={tenantCode} enabled={!!settings.data?.enabled} /> : null}
      </div>
    </div>
  );
}

function RequestItem({ r, invalidate }: { r: BookingRequest; invalidate: string[] }) {
  const t = useT();
  const [patient, setPatient] = useState(r.possiblePatients[0]?.id ?? "");
  const confirm = useSubmit(invalidate, t("Appointment booked"));
  const decline = useSubmit(invalidate, t("Request declined"));
  return (
    <li className="rounded-xl border border-border p-4">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div>
          <p className="font-semibold">{r.name} <span className="font-normal text-text-muted">· {r.phone}</span></p>
          <p className="text-sm">{formatDate(r.startsAt)} · {r.practitionerName} · {r.minutes} min</p>
          {r.reason ? <p className="mt-1 text-sm text-text-muted">“{r.reason}”</p> : null}
        </div>
        <span className="flex items-center gap-2"><span className="font-mono text-xs text-text-muted">{r.reference}</span>
          <Badge tone={r.status === "confirmed" ? "success" : r.status === "declined" ? "danger" : "warning"}>{t(r.status === "pending" ? "Waiting" : r.status === "confirmed" ? "Confirmed" : "Declined")}</Badge></span>
      </div>
      {r.status === "pending" ? (
        <div className="mt-3 flex flex-wrap items-end gap-2">
          {r.possiblePatients.length > 0 ? (
            <>
              <div className="min-w-56"><SelectField label={t("Patient with this mobile number")} value={patient} onChange={(e) => setPatient(e.target.value)}>
                {r.possiblePatients.map((p) => <option key={p.id} value={p.id}>{p.givenName} {p.familyName} · {p.mrn}</option>)}
              </SelectField></div>
              <Button icon={<Check />} disabled={confirm.busy || !patient} onClick={() => void confirm.run(null, () => post(`${API}/booking-requests/${r.id}/confirm`, { patientId: patient }))}>
                {t("Confirm and book")}
              </Button>
            </>
          ) : (
            <p className="text-sm text-text-muted">{t("No registered patient has this mobile number.")} <Link className="font-medium text-link hover:underline" to="/clinic/patients">{t("Register the patient")}</Link>{t(", then come back to confirm.")}</p>
          )}
          <InlineAsk label={t("Decline…")} field={t("Reason")} confirm={t("Decline")} busy={decline.busy}
            onSubmit={(reason) => void decline.run(null, () => post(`${API}/booking-requests/${r.id}/decline`, { reason }))} />
        </div>
      ) : null}
      {r.declineReason ? <p className="mt-2 text-sm text-text-muted">{t("Declined:")} {r.declineReason}</p> : null}
      <SubmitError error={confirm.error ?? decline.error} />
    </li>
  );
}

function BookingLinkCard({ code, enabled }: { code: string; enabled: boolean }) {
  const t = useT();
  const url = `${window.location.origin}/book/${code}`;
  const [qr, setQr] = useState<string | null>(null);
  const [copied, setCopied] = useState(false);
  useEffect(() => { void post<{ pngBase64: string }>(`${API}/qr`, { text: url }).then((r) => setQr(r.pngBase64)).catch(() => setQr(null)); }, [url]);
  return (
    <Card title={t("Your booking link")} icon={<QrCode />} tone="violet" description={t("Put it on your website, Google profile and Instagram, or print the QR for the reception desk.")}>
      <div className="flex flex-col items-center gap-3">
        {qr ? <img src={`data:image/png;base64,${qr}`} alt={t("QR code for the booking page")} className="h-44 w-44 rounded-lg bg-white p-2 ring-1 ring-border" /> : null}
        <code className="break-all rounded-md bg-surface-sunken px-2 py-1 text-xs">{url}</code>
        <div className="flex flex-wrap justify-center gap-2" data-print="hide">
          <Button variant="secondary" icon={<Copy />} onClick={() => { void navigator.clipboard?.writeText(url).then(() => setCopied(true)); }}>{copied ? t("Copied") : t("Copy link")}</Button>
          <Button variant="secondary" icon={<Printer />} onClick={() => window.print()}>{t("Print")}</Button>
          {enabled ? <a className="inline-flex items-center rounded-lg px-3 py-2 text-sm font-medium text-link hover:underline" href={url} target="_blank" rel="noreferrer">{t("Open page")}</a> : null}
        </div>
      </div>
    </Card>
  );
}
