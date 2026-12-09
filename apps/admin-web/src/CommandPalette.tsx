import { toneSolid, type Tone } from "@healthos/ui-kit";
import { ArrowRight, Command, Search, User } from "lucide-react";
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { useNavigate } from "react-router";
import { useApi } from "./common";
import { useT } from "./i18n";

export interface PaletteEntry { label: string; href: string; icon?: ReactNode; tone?: Tone; group: string; keywords?: string }
interface PatientHit { id: string; mrn: string; givenName: string; familyName: string; dateOfBirth: string }

/**
 * "Search or jump" box: Ctrl+K (⌘K on a Mac) or the top-bar button opens it. Type a page, an action or a patient's name; arrows
 * move, Enter opens, Esc closes. Only pages and actions the member may use are listed (the menu's own filtered entries).
 */
export function CommandPalette({ entries, searchPatients }: { entries: PaletteEntry[]; searchPatients: boolean }) {
  const t = useT();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const [q, setQ] = useState("");
  const [debounced, setDebounced] = useState("");
  const [active, setActive] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        setOpen((o) => !o);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);
  useEffect(() => {
    if (open) { setQ(""); setActive(0); setTimeout(() => input.current?.focus(), 0); }
  }, [open]);
  useEffect(() => {
    const h = setTimeout(() => setDebounced(q.trim()), 200);
    return () => clearTimeout(h);
  }, [q]);

  const patients = useApi<PatientHit[]>(open && searchPatients && debounced.length >= 2 ? `/api/clinicos/patients?q=${encodeURIComponent(debounced)}` : null);
  const items = useMemo(() => {
    const term = q.trim().toLowerCase();
    const pages = entries.filter((e) => !term || `${e.label} ${e.keywords ?? ""} ${e.group}`.toLowerCase().includes(term)).slice(0, 12);
    const people: PaletteEntry[] = (patients.data ?? []).slice(0, 6).map((p) => ({
      label: `${p.givenName} ${p.familyName}`, href: `/clinic/patients/${p.id}`, group: t("Patients"), keywords: `${p.mrn} · ${p.dateOfBirth}`, icon: <User />, tone: "blue" as Tone,
    }));
    return [...people, ...pages];
  }, [entries, q, patients.data, t]);

  const go = (e: PaletteEntry | undefined) => { if (!e) return; setOpen(false); navigate(e.href); };

  return (
    <>
      <button type="button" onClick={() => setOpen(true)} aria-keyshortcuts="Control+K"
        className="hidden shrink-0 items-center gap-2 rounded-lg border border-border bg-surface px-2.5 py-1.5 text-xs text-text-muted hover:bg-surface-sunken 2xl:inline-flex">
        <Command className="h-3.5 w-3.5" aria-hidden="true" />{t("Jump to…")}<kbd className="rounded border border-border bg-surface-raised px-1 font-sans text-[10px]">Ctrl K</kbd>
      </button>
      {open ? (
        <div className="fixed inset-0 z-50 flex items-start justify-center bg-black/40 p-4 pt-[12vh]" onMouseDown={(e) => { if (e.target === e.currentTarget) setOpen(false); }}>
          <div role="dialog" aria-modal="true" aria-label={t("Search or jump")} className="w-full max-w-xl overflow-hidden rounded-2xl border border-border bg-surface-raised shadow-[var(--shadow-pop)]">
            <label className="flex items-center gap-3 border-b border-border px-4">
              <Search className="h-4 w-4 text-text-muted" aria-hidden="true" />
              <span className="sr-only">{t("Search or jump")}</span>
              <input ref={input} value={q} role="combobox" aria-expanded="true" aria-controls={listId} aria-autocomplete="list"
                aria-activedescendant={items[active] ? `${listId}-${active}` : undefined}
                placeholder={t("Type a page, an action or a patient's name…")}
                className="w-full bg-transparent py-3.5 text-sm text-text outline-none placeholder:text-text-muted"
                onChange={(e) => { setQ(e.target.value); setActive(0); }}
                onKeyDown={(e) => {
                  if (e.key === "ArrowDown") { e.preventDefault(); setActive((a) => Math.min(a + 1, items.length - 1)); }
                  else if (e.key === "ArrowUp") { e.preventDefault(); setActive((a) => Math.max(a - 1, 0)); }
                  else if (e.key === "Enter") { e.preventDefault(); go(items[active]); }
                  else if (e.key === "Escape") { setOpen(false); }
                }} />
            </label>
            <ul id={listId} role="listbox" aria-label={t("Results")} className="max-h-[50vh] overflow-y-auto p-2">
              {items.length === 0 ? <li className="px-3 py-6 text-center text-sm text-text-muted">{t("Nothing found")}</li> : null}
              {items.map((e, i) => (
                <li key={`${e.group}${e.href}`} id={`${listId}-${i}`} role="option" aria-selected={i === active} onMouseEnter={() => setActive(i)} onClick={() => go(e)}
                  className={`flex cursor-pointer items-center gap-3 rounded-lg px-3 py-2 text-sm ${i === active ? "bg-surface-sunken" : ""}`}>
                    <span className={`flex h-7 w-7 shrink-0 items-center justify-center rounded-md text-white ${toneSolid[e.tone ?? "slate"]} [&>svg]:h-4 [&>svg]:w-4`} aria-hidden="true">{e.icon ?? <ArrowRight />}</span>
                    <span className="min-w-0 flex-1">
                      <span className="block truncate font-medium">{e.label}</span>
                      {e.keywords ? <span className="block truncate text-xs text-text-muted">{e.keywords}</span> : null}
                    </span>
                    <span className="text-xs text-text-muted">{e.group}</span>
                </li>
              ))}
            </ul>
            <p className="border-t border-border px-4 py-2 text-[11px] text-text-muted">{t("↑ ↓ to move · Enter to open · Esc to close")}</p>
          </div>
        </div>
      ) : null}
    </>
  );
}
