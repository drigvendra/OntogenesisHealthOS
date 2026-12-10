import { Alert, Button, Card } from "@healthos/ui-kit";
import { Copy, IndianRupee, MessageCircle } from "lucide-react";
import { useState } from "react";
import { ApiError, post } from "../api";
import { useApi } from "../common";
import { useActiveTenantCode } from "../Shell";
import { useT } from "../i18n";

interface ShareLink { channel: string; url: string; text: string; phoneMasked: string }
interface UpiRequest { link: string; qrPngBase64: string; amountMinor: number; currency: string; payeeUpiId: string; payeeName: string; note: string }

/**
 * Opens WhatsApp with a short message to the patient, sent from the clinic's own WhatsApp. The server checks consent to be
 * contacted, builds a message without clinical details and records the share; documents (PDFs) are attached in WhatsApp.
 */
export function WhatsAppButton({ patientId, kind, id, label, linkBase }: { patientId: string; kind: "appointment" | "invoice" | "estimate" | "prescription" | "followup" | "recall" | "feedback"; id: string; label?: string; linkBase?: string }) {
  const t = useT();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  return (
    <span className="inline-flex flex-col gap-2">
      <Button variant="secondary" disabled={busy} icon={<MessageCircle />}
        className="border-green-600/40 text-green-700 hover:bg-green-50"
        onClick={() => {
          setBusy(true);
          setError(null);
          // Open the tab first (inside the click) so pop-up blockers allow it, then point it at WhatsApp.
          const tab = window.open("about:blank", "_blank");
          void post<ShareLink>(`/api/clinicos/patients/${patientId}/share/whatsapp`, linkBase ? { kind, id, linkBase } : { kind, id })
            .then((link) => { if (tab) { tab.opener = null; tab.location.href = link.url; } else { window.location.assign(link.url); } })
            .catch((err: unknown) => { tab?.close(); setError(err instanceof ApiError ? err.message : t("Something went wrong. Try again.")); })
            .finally(() => setBusy(false));
        }}>
        {label ?? t("WhatsApp")}
      </Button>
      {error ? <Alert tone="warning" title={error} /> : null}
    </span>
  );
}

/** "Pay by UPI": a QR with the exact balance and the invoice number, for the patient to scan; the payment is recorded as usual. */
export function UpiCard({ invoiceId }: { invoiceId: string }) {
  const t = useT();
  const q = useApi<UpiRequest>(`/api/clinicos/invoices/${invoiceId}/upi`);
  const [copied, setCopied] = useState(false);
  if (q.error) {
    const message = q.error instanceof ApiError ? q.error.message : "";
    // Nothing due: no card. UPI not set up: a hint for the clinic.
    return message.includes("UPI ID") ? (
      <Card title={t("Pay by UPI")} icon={<IndianRupee />} tone="green">
        <p className="text-sm text-text-muted">{t("Add the clinic's UPI ID in Configuration (clinicos.billing.upiId) to show a payment QR with the exact amount here.")}</p>
      </Card>
    ) : null;
  }

  const u = q.data;
  if (!u) return null;
  return (
    <Card title={t("Pay by UPI")} icon={<IndianRupee />} tone="green" description={t("The patient scans with any UPI app; the amount and invoice number are filled in.")}>
      <div className="flex flex-col items-center gap-3">
        <img src={`data:image/png;base64,${u.qrPngBase64}`} alt={t("UPI QR code for {amount}", { amount: (u.amountMinor / 100).toFixed(2) })}
          className="h-48 w-48 rounded-lg bg-white p-2 ring-1 ring-border" />
        <p className="text-center text-sm"><strong className="text-lg tabular-nums">₹{(u.amountMinor / 100).toLocaleString("en-IN", { minimumFractionDigits: 2 })}</strong><br />
          <span className="text-text-muted">{u.payeeName} · {u.payeeUpiId} · {u.note}</span></p>
        <Button variant="ghost" icon={<Copy />} onClick={() => { void navigator.clipboard?.writeText(u.link).then(() => setCopied(true)); }}>
          {copied ? t("Copied") : t("Copy payment link")}
        </Button>
        <p className="text-xs text-text-muted">{t("HealthOS is not told when the patient pays: record the payment once it shows in your UPI app.")}</p>
      </div>
    </Card>
  );
}

/** Sends the patient a personal link to rate their visit (after a visit; patients who agreed to be contacted). */
export function FeedbackButton({ patientId }: { patientId: string }) {
  const t = useT();
  const code = useActiveTenantCode();
  if (!code) return null;
  return <WhatsAppButton patientId={patientId} kind="feedback" id={patientId} label={t("Ask for feedback")} linkBase={`${window.location.origin}/feedback/${code}`} />;
}
