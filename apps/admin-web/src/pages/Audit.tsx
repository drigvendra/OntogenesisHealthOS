import { Alert, Button, IconTile, PageHeader, StatCard, type Tone } from "@healthos/ui-kit";
import {
  CheckCircle2, Download, Eye, Fingerprint, LogIn, Pencil, Plus, ScrollText, Search, Send, ShieldAlert, ShieldCheck, ShieldX, Signature, Trash2, Upload, UserCog,
} from "lucide-react";
import { useMemo, useState, type ReactNode } from "react";
import { api, type AuditEvent, type AuditVerification, type Member } from "../api";
import { QueryState, useApi } from "../common";
import { currentLocale, useT } from "../i18n";

/** A verb in the action code decides the icon and colour; the rest becomes a readable sentence. */
const VERBS: [RegExp, ReactNode, Tone][] = [
  [/denied|refused|forbidden|failed/, <ShieldX key="i" />, "rose"],
  [/created|added|registered|granted|started|issued|appointed/, <Plus key="i" />, "green"],
  [/deleted|removed|revoked|voided|suspended|cancel/, <Trash2 key="i" />, "rose"],
  [/\.signed|approve|finaliz/, <Signature key="i" />, "violet"],
  [/published|sent|shared/, <Send key="i" />, "blue"],
  [/uploaded|imported/, <Upload key="i" />, "teal"],
  [/exported|downloaded|printed/, <Download key="i" />, "amber"],
  [/viewed|opened|read|break.?glass/, <Eye key="i" />, "indigo"],
  [/sign.?in|session|login/, <LogIn key="i" />, "slate"],
  [/role|member|operator/, <UserCog key="i" />, "indigo"],
];
const look = (e: AuditEvent): [ReactNode, Tone] => {
  if (e.outcome !== "success") return [<ShieldX key="i" />, "rose"];
  const v = VERBS.find(([re]) => re.test(e.action));
  return v ? [v[1], v[2]] : [<Pencil key="i" />, "blue"];
};
/** "core.tenancy.site.created" → "Site created". */
const sentence = (action: string) => {
  const parts = action.split(".");
  const tail = parts.slice(parts[0] === "core" ? 2 : 1).join(" ").replace(/[-_]/g, " ");
  return tail.charAt(0).toUpperCase() + tail.slice(1);
};
const areaOf = (action: string) => { const p = action.split("."); return p[0] === "core" ? p[1]! : p[0]!; };

export function AuditPage({ scope }: { scope: "tenant" | "platform" }) {
  const t = useT();
  const base = scope === "tenant" ? "/api/core/audit" : "/api/platform/audit";
  const events = useApi<AuditEvent[]>(`${base}/events?limit=200`);
  const members = useApi<Member[]>(scope === "tenant" ? "/api/core/identity/members" : null);
  const [verification, setVerification] = useState<AuditVerification | null>(null);
  const [checking, setChecking] = useState(false);
  const [query, setQuery] = useState("");
  const [area, setArea] = useState<string | null>(null);
  const [onlyDenied, setOnlyDenied] = useState(false);

  async function verify() {
    setChecking(true);
    try {
      setVerification(await api<AuditVerification>(`${base}/verify`));
    } finally {
      setChecking(false);
    }
  }

  const list = events.data ?? [];
  const nameOf = (id: string | null) => (id ? members.data?.find((m) => m.userId === id)?.displayName ?? id.slice(0, 8) : t("System"));
  const areas = useMemo(() => [...new Set(list.map((e) => areaOf(e.action)))].sort(), [list]);
  const shown = list.filter((e) => (!area || areaOf(e.action) === area) && (!onlyDenied || e.outcome !== "success")
    && `${e.action} ${e.resourceType} ${e.resourceId ?? ""} ${nameOf(e.actorUserId)}`.toLowerCase().includes(query.trim().toLowerCase()));
  const byDay = useMemo(() => {
    const m = new Map<string, AuditEvent[]>();
    for (const e of shown) {
      const d = new Date(e.occurredAt).toLocaleDateString(currentLocale(), { weekday: "long", day: "numeric", month: "long", year: "numeric" });
      m.set(d, [...(m.get(d) ?? []), e]);
    }
    return [...m.entries()];
  }, [shown]);
  const today = new Date().toDateString();

  return (
    <div className="space-y-6">
      <PageHeader icon={<ScrollText />} tone="slate" illustration="documents" title={scope === "tenant" ? t("Audit log") : t("Platform audit log")}
        description={t("Every administrative action and every refused request, in order. Entries cannot be edited or deleted, and each is linked to the previous one by a cryptographic fingerprint.")} />

      <div className="grid gap-4 lg:grid-cols-[2fr_1fr]">
        <div className="grid gap-4 sm:grid-cols-3">
          <StatCard icon={<ScrollText />} tone="slate" label={t("Recent events")} value={list.length} />
          <StatCard icon={<CheckCircle2 />} tone="green" label={t("Today")} value={list.filter((e) => new Date(e.occurredAt).toDateString() === today).length} />
          <StatCard icon={<ShieldAlert />} tone="rose" label={t("Refused")} value={list.filter((e) => e.outcome !== "success").length} />
        </div>
        <section aria-label={t("Integrity")} className={`flex items-center gap-4 rounded-2xl border p-4 shadow-sm ${verification === null ? "border-border bg-surface-raised" : verification.intact ? "border-success-600/40 bg-success-50" : "border-danger-600/40 bg-danger-50"}`}>
          <IconTile tone={verification === null ? "slate" : verification.intact ? "green" : "rose"} solid size="lg">
            {verification === null ? <Fingerprint /> : verification.intact ? <ShieldCheck /> : <ShieldX />}
          </IconTile>
          <div className="min-w-0 flex-1">
            <p className="font-semibold">{verification === null ? t("Integrity not checked yet") : verification.intact ? t("Chain verified: nothing altered") : t("Chain broken at entry #{n}", { n: verification.firstInvalidSeq ?? "?" })}</p>
            <p className="text-xs text-text-muted">{t("Verification recomputes every fingerprint.")}</p>
          </div>
          <Button variant="secondary" onClick={() => void verify()} disabled={checking}>{checking ? t("Checking…") : t("Verify chain")}</Button>
        </section>
      </div>
      {verification && !verification.intact ? (
        <Alert tone="danger" title={t("Entries from this point cannot be trusted.")}>{t("Report this to your security officer immediately.")}</Alert>
      ) : null}

      <div className="flex flex-wrap items-center gap-2">
        <label className="relative block w-full sm:w-72">
          <span className="sr-only">{t("Search the audit log")}</span>
          <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-text-muted" aria-hidden="true" />
          <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t("Search actions, records or people")}
            className="w-full rounded-lg border border-border bg-surface-raised py-2 pl-9 pr-3 text-sm" />
        </label>
        <div className="flex flex-wrap gap-1.5" role="group" aria-label={t("Filter by area")}>
          <Chip on={area === null} onClick={() => setArea(null)}>{t("All")}</Chip>
          {areas.map((a) => <Chip key={a} on={area === a} onClick={() => setArea(area === a ? null : a)}>{a}</Chip>)}
          <Chip on={onlyDenied} onClick={() => setOnlyDenied(!onlyDenied)}><ShieldX className="h-3 w-3" aria-hidden="true" />{t("Refused only")}</Chip>
        </div>
      </div>

      <QueryState error={events.error} isPending={events.isPending} label={t("audit events")} />
      {events.data && shown.length === 0 ? <p className="rounded-2xl border-2 border-dashed border-border p-8 text-center text-sm text-text-muted">{list.length === 0 ? t("No events yet. Actions in this organization will appear here.") : t("Nothing matches these filters.")}</p> : null}

      {byDay.map(([day, items]) => (
        <section key={day} aria-label={day}>
          <h2 className="sticky top-16 z-10 mb-2 inline-block rounded-full bg-surface-sunken px-3 py-1 text-xs font-semibold text-text-muted">{day}</h2>
          <ol className="relative ml-4 space-y-2 border-l-2 border-border pl-6">
            {items.map((e) => {
              const [icon, tone] = look(e);
              return (
                <li key={e.seq} className="relative">
                  <span className="absolute -left-[39px] top-2"><IconTile tone={tone} size="sm">{icon}</IconTile></span>
                  <div className={`rounded-xl border bg-surface-raised px-4 py-2.5 shadow-sm ${e.outcome === "success" ? "border-border" : "border-danger-600/40"}`}>
                    <div className="flex flex-wrap items-baseline justify-between gap-x-3">
                      <p className="text-sm font-medium">{sentence(e.action)}{e.outcome !== "success" ? <span className="ml-2 text-xs font-semibold text-danger-text">{t("refused")}</span> : null}</p>
                      <time className="text-xs tabular-nums text-text-muted" dateTime={e.occurredAt}>{new Date(e.occurredAt).toLocaleTimeString(currentLocale(), { hour: "2-digit", minute: "2-digit" })}</time>
                    </div>
                    <p className="text-xs text-text-muted">
                      <span className="font-medium text-text">{nameOf(e.actorUserId)}</span> · {e.resourceType}{e.resourceId ? <span className="font-mono"> {e.resourceId.slice(0, 8)}</span> : null} · <span className="font-mono">#{e.seq}</span>
                    </p>
                  </div>
                </li>
              );
            })}
          </ol>
        </section>
      ))}
    </div>
  );
}

function Chip({ on, onClick, children }: { on: boolean; onClick: () => void; children: ReactNode }) {
  return (
    <button type="button" aria-pressed={on} onClick={onClick}
      className={`inline-flex items-center gap-1 rounded-full border px-3 py-1 text-xs font-medium capitalize transition ${on ? "border-brand-600 bg-brand-600 text-white" : "border-border bg-surface-raised text-text-muted hover:text-text"}`}>
      {children}
    </button>
  );
}
