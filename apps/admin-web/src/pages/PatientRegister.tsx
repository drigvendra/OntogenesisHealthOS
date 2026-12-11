import { Badge, Button, Card, DataTable, SelectField } from "@healthos/ui-kit";
import { AlertTriangle, CalendarClock, ChevronLeft, ChevronRight, ListChecks, Phone, Search, Users, X } from "lucide-react";
import { useEffect, useState } from "react";
import { Link, useSearchParams } from "react-router";
import { QueryState, useApi } from "../common";
import { currentLocale, useT } from "../i18n";
import { money } from "./Clinic";
import { usePreferences } from "./Estimates";

interface RegisterRow {
  id: string; mrn: string; givenName: string; familyName: string; dateOfBirth: string; sex: string; phone: string | null; registeredAt: string;
  lastVisitAt: string | null; nextAppointmentAt: string | null; openFollowUps: number; overdueFollowUps: number; balanceMinor: number;
  treatmentConsent: boolean; activeAllergies: number; hasPhoto: boolean;
}
interface RegisterPage { total: number; page: number; pageSize: number; counts: Record<string, number>; items: RegisterRow[] }

const FILTERS = [
  ["all", "All patients"], ["upcoming", "Upcoming visit"], ["follow-ups", "Open follow-ups"], ["due", "Balance due"], ["lapsed", "Not seen for 6+ months"], ["new", "New this month"],
] as const;
const SORTS = [["name", "Name (A–Z)"], ["recent", "Newest registered"], ["last-visit", "Most recent visit"], ["mrn", "Patient ID"]] as const;

const ageOf = (dob: string) => {
  const [y, m, d] = dob.split("-").map(Number);
  const now = new Date();
  return now.getFullYear() - y! - (now.getMonth() + 1 < m! || (now.getMonth() + 1 === m && now.getDate() < d!) ? 1 : 0);
};
const shortDate = (iso: string) => new Date(iso).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "numeric" });
const shortDateTime = (iso: string) => new Date(iso).toLocaleString(currentLocale(), { day: "numeric", month: "short", hour: "numeric", minute: "2-digit" });

function Avatar({ row }: { row: RegisterRow }) {
  if (row.hasPhoto) return <img src={`/api/clinicos/patients/${row.id}/photo`} alt="" className="h-9 w-9 shrink-0 rounded-full object-cover ring-1 ring-border" loading="lazy" />;
  const tones = ["bg-teal-50 text-teal-700", "bg-blue-50 text-blue-700", "bg-violet-50 text-violet-700", "bg-amber-50 text-amber-700", "bg-rose-50 text-rose-700", "bg-green-50 text-green-700"];
  const hash = [...row.mrn].reduce((h, c) => (h * 31 + c.charCodeAt(0)) >>> 0, 7);
  return <span className={`flex h-9 w-9 shrink-0 items-center justify-center rounded-full text-xs font-semibold ${tones[hash % tones.length]}`} aria-hidden="true">{`${row.givenName[0] ?? ""}${row.familyName[0] ?? ""}`.toUpperCase()}</span>;
}

/**
 * The patient register: every registered patient, page by page, with search, quick filters (with counts), sorting and where
 * each patient stands — last and next visit, follow-ups, balance due, consent and allergies. Search, filter, sort and page
 * live in the address, so Back returns to the same view.
 */
export function PatientRegisterTable() {
  const t = useT();
  const currency = usePreferences()?.currency ?? "INR";
  const [params, setParams] = useSearchParams();
  const q = params.get("q") ?? "";
  const filter = params.get("filter") ?? "all";
  const sort = params.get("sort") ?? "name";
  const page = Math.max(1, Number(params.get("page") ?? 1) || 1);
  const size = Number(params.get("size") ?? 25) || 25;
  const [text, setText] = useState(q);
  const update = (changes: Record<string, string | null>, resetPage = true) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(changes)) { if (v === null || v === "") next.delete(k); else next.set(k, v); }
    if (resetPage) next.delete("page");
    setParams(next, { replace: true });
  };
  // Search as you type, after a short pause.
  useEffect(() => {
    const h = setTimeout(() => { if (text.trim() !== q) update({ q: text.trim() }); }, 300);
    return () => clearTimeout(h);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);

  const query = new URLSearchParams({ filter, sort, page: String(page), pageSize: String(size) });
  if (q.length >= 2) query.set("q", q);
  const data = useApi<RegisterPage>(`/api/clinicos/patient-register?${query}`);
  const r = data.data;
  const pages = r ? Math.max(1, Math.ceil(r.total / r.pageSize)) : 1;
  const from = r && r.total > 0 ? (r.page - 1) * r.pageSize + 1 : 0;
  const to = r ? Math.min(r.total, r.page * r.pageSize) : 0;

  return (
    <Card title={t("Patient register")} icon={<Users />} tone="blue"
      description={r ? t("{n} patients", { n: (r.counts.all ?? 0).toLocaleString(currentLocale()) }) : undefined}>
      <div className="space-y-4">
        <div className="flex flex-wrap items-end gap-3">
          <label className="relative block min-w-[14rem] flex-1">
            <span className="mb-1 block text-sm font-medium">{t("Search")}</span>
            <Search className="pointer-events-none absolute bottom-2.5 left-3 h-4 w-4 text-text-muted" aria-hidden="true" />
            <input type="search" value={text} onChange={(e) => setText(e.target.value)} placeholder={t("Name, patient ID, phone or date of birth (YYYY-MM-DD)")}
              className="w-full rounded-lg border border-border bg-surface py-2 pl-9 pr-9 text-sm placeholder:text-text-muted focus:border-brand-600 focus:outline-none focus:ring-2 focus:ring-brand-600/30" />
            {text ? <button type="button" aria-label={t("Clear search")} className="absolute bottom-2 right-2 rounded p-0.5 text-text-muted hover:text-text" onClick={() => setText("")}><X className="h-4 w-4" /></button> : null}
          </label>
          <div className="w-48"><SelectField label={t("Sort by")} value={sort} onChange={(e) => update({ sort: e.target.value === "name" ? null : e.target.value })}>
            {SORTS.map(([v, l]) => <option key={v} value={v}>{t(l)}</option>)}
          </SelectField></div>
          <div className="w-28"><SelectField label={t("Per page")} value={String(size)} onChange={(e) => update({ size: e.target.value === "25" ? null : e.target.value })}>
            {[10, 25, 50, 100].map((n) => <option key={n} value={n}>{n}</option>)}
          </SelectField></div>
        </div>

        <div role="group" aria-label={t("Show")} className="flex flex-wrap gap-2">
          {FILTERS.map(([v, l]) => {
            const on = filter === v;
            return (
              <button key={v} type="button" aria-pressed={on} onClick={() => update({ filter: v === "all" ? null : v })}
                className={`inline-flex items-center gap-2 rounded-full border px-3 py-1.5 text-sm font-medium transition-colors ${on ? "border-brand-600 bg-brand-600 text-white" : "border-border bg-surface-raised hover:bg-surface-sunken"}`}>
                {t(l)}
                <span className={`rounded-full px-1.5 text-xs tabular-nums ${on ? "bg-white/20" : "bg-surface-sunken text-text-muted"}`}>{r ? (r.counts[v] ?? 0).toLocaleString(currentLocale()) : "…"}</span>
              </button>
            );
          })}
        </div>

        <QueryState error={data.error} isPending={data.isPending} label={t("patients")} />
        {r ? (
          <>
            <DataTable caption={t("Patient register")} rows={r.items} rowKey={(p) => p.id}
              empty={q ? t("No patients match this search.") : filter !== "all" ? t("No patients in this list right now.") : t("No patients registered yet. Register the first one above, or import your old list.")}
              columns={[
                { header: t("Patient"), cell: (p) => (
                  <div className="flex items-center gap-3">
                    <Avatar row={p} />
                    <span className="min-w-0">
                      <Link to={`/clinic/patients/${p.id}`} className="block font-medium text-link hover:underline">{p.givenName} {p.familyName}</Link>
                      <span className="block whitespace-nowrap text-xs text-text-muted"><span className="tabular-nums">{p.mrn}</span> · {t("{age} yrs", { age: ageOf(p.dateOfBirth) })} · {t(p.sex)}</span>
                      {p.phone ? <a href={`tel:${p.phone.replace(/\s+/g, "")}`} className="inline-flex items-center gap-1 whitespace-nowrap text-xs tabular-nums text-text-muted hover:text-link"><Phone className="h-3 w-3" aria-hidden="true" />{p.phone}</a> : null}
                      <span className="mt-1 flex flex-wrap gap-1">
                        {p.activeAllergies > 0 ? <Badge tone="danger"><AlertTriangle className="mr-1 inline h-3 w-3" aria-hidden="true" />{t("Allergies")}</Badge> : null}
                        {p.treatmentConsent ? <Badge tone="success">{t("Consent")}</Badge> : <Badge tone="warning">{t("No consent")}</Badge>}
                      </span>
                    </span>
                  </div>
                ) },
                { header: t("Visits"), cell: (p) => (
                  <span className="block space-y-0.5 text-sm">
                    <span className="block"><span className="text-xs text-text-muted">{t("Last:")} </span>{p.lastVisitAt ? <span className="whitespace-nowrap">{shortDate(p.lastVisitAt)}</span> : <span className="text-text-muted">{t("Not yet")}</span>}</span>
                    <span className="block"><span className="text-xs text-text-muted">{t("Next:")} </span>{p.nextAppointmentAt
                      ? <span className="inline-flex items-center gap-1 whitespace-nowrap"><CalendarClock className="h-3.5 w-3.5 text-link" aria-hidden="true" />{shortDateTime(p.nextAppointmentAt)}</span>
                      : <span className="text-text-muted">—</span>}</span>
                  </span>
                ) },
                { header: t("Follow-ups & dues"), cell: (p) => p.openFollowUps === 0 && p.balanceMinor <= 0 ? <span className="text-text-muted">—</span> : (
                  <span className="flex flex-col items-start gap-1">
                    {p.overdueFollowUps > 0 ? <Badge tone="danger">{t("{n} overdue", { n: p.overdueFollowUps })}{p.openFollowUps > p.overdueFollowUps ? ` · ${p.openFollowUps - p.overdueFollowUps} ${t("open")}` : ""}</Badge>
                      : p.openFollowUps > 0 ? <Badge tone="info">{t("{n} open", { n: p.openFollowUps })}</Badge> : null}
                    {p.balanceMinor > 0 ? <span className="whitespace-nowrap text-sm font-semibold tabular-nums text-warning-text">{money(p.balanceMinor, currency)} <span className="text-xs font-normal">{t("to pay")}</span></span> : null}
                  </span>
                ) },
                { header: t("Actions"), cell: (p) => (
                  <span className="flex flex-col items-end gap-1 whitespace-nowrap text-sm font-medium">
                    <Link to={`/clinic/patients/${p.id}`} className="text-link hover:underline">{t("Open")}</Link>
                    {p.overdueFollowUps > 0 ? <Link to="/clinic/follow-ups" className="inline-flex items-center gap-1 text-link hover:underline"><ListChecks className="h-3.5 w-3.5" aria-hidden="true" />{t("Follow-ups")}</Link> : null}
                  </span>
                ) },
              ]} />

            {r.total > 0 ? (
              <nav aria-label={t("Pages")} className="flex flex-wrap items-center justify-between gap-3 text-sm">
                <p className="text-text-muted">{t("Showing {from}–{to} of {total}", { from, to, total: r.total.toLocaleString(currentLocale()) })}</p>
                <div className="flex items-center gap-1">
                  <Button variant="secondary" icon={<ChevronLeft />} disabled={page <= 1} onClick={() => update({ page: String(page - 1) }, false)}>{t("Previous")}</Button>
                  <span className="px-3 tabular-nums" aria-current="page">{t("Page {n} of {total}", { n: page, total: pages })}</span>
                  <Button variant="secondary" disabled={page >= pages} onClick={() => update({ page: String(page + 1) }, false)}>{t("Next")}<ChevronRight className="h-4 w-4" aria-hidden="true" /></Button>
                </div>
              </nav>
            ) : null}
          </>
        ) : null}
      </div>
    </Card>
  );
}
