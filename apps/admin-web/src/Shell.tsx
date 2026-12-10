import { LogoMark } from "@healthos/ui-kit";
import { Search, User } from "lucide-react";
import { useEffect, useId, useMemo, useRef, useState } from "react";
import { useNavigate } from "react-router";
import { useQuery } from "@tanstack/react-query";
import { fetchSession } from "./api";
import { useApi } from "./common";
import { useT } from "./i18n";

export interface AppBrand { displayName: string; brandColor: string | null; hasLogo: boolean; updatedAt: string | null; hasCover?: boolean }
interface PatientHit { id: string; mrn: string; givenName: string; familyName: string; dateOfBirth: string; sex: string }

/** The signed-in member's permissions in the active tenant (empty outside a tenant). Screens use it to offer only allowed actions. */
export function usePermissions(inTenant: boolean) {
  const q = useApi<string[]>(inTenant ? "/api/core/identity/me/permissions" : null);
  const set = useMemo(() => new Set(q.data ?? []), [q.data]);
  return { loaded: q.isSuccess || !inTenant, can: (code: string) => set.has(code) };
}

/** The short code of the organization the member is working in (used in its public page addresses), or null. */
export function useActiveTenantCode(): string | null {
  const session = useQuery({ queryKey: ["session"], queryFn: fetchSession, retry: false });
  const tenants = useApi<{ id: string; code: string }[]>(session.data?.kind === "authenticated" && session.data.user.activeTenantId ? "/api/core/identity/me/tenants" : null);
  const active = session.data?.kind === "authenticated" ? session.data.user.activeTenantId : null;
  return tenants.data?.find((x) => x.id === active)?.code ?? null;
}

/** The organization's own identity at the top of the sidebar: its logo (or initials) and name, with the product underneath. */
export function ClinicBrand({ fallback }: { fallback: string }) {
  const brand = useApi<AppBrand>("/api/core/tenancy/brand");
  const b = brand.data;
  const name = b?.displayName ?? fallback;
  const initials = name.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("");
  return (
    <span className="flex items-center gap-3">
      {b?.hasLogo ? (
        <img src={`/api/core/tenancy/brand/logo?v=${encodeURIComponent(b.updatedAt ?? "")}`} alt="" className="h-10 w-10 shrink-0 rounded-lg bg-white object-contain p-0.5" />
      ) : b ? (
        <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-lg bg-brand-600 text-sm font-bold text-white" aria-hidden="true">{initials}</span>
      ) : (
        <LogoMark size={40} />
      )}
      <span className="min-w-0 leading-tight">
        <span className="block truncate text-[15px] font-semibold text-white" title={name}>{name}</span>
        <span className="block text-[11px] text-sidebar-muted">HealthOS · by Ontogenesis</span>
      </span>
    </span>
  );
}

/** Applies the organization's brand colour to buttons, highlights and accents (text colours keep their readable defaults). */
export function BrandTheme() {
  const brand = useApi<AppBrand>("/api/core/tenancy/brand");
  const color = brand.data?.brandColor;
  useEffect(() => {
    const root = document.documentElement.style;
    const vars = ["--color-brand-500", "--color-brand-600", "--color-brand-800"];
    if (!color || !/^#[0-9a-fA-F]{6}$/.test(color)) {
      vars.forEach((v) => root.removeProperty(v));
      return;
    }

    root.setProperty("--color-brand-600", color);
    root.setProperty("--color-brand-500", `color-mix(in oklch, ${color} 80%, white)`);
    root.setProperty("--color-brand-800", `color-mix(in oklch, ${color} 78%, black)`);
    return () => vars.forEach((v) => root.removeProperty(v));
  }, [color]);
  return null;
}

/** Find a patient by name, record number or phone from any page. */
export function PatientSearch() {
  const t = useT();
  const navigate = useNavigate();
  const [q, setQ] = useState("");
  const [debounced, setDebounced] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  const listId = useId();
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const h = setTimeout(() => setDebounced(q.trim()), 250);
    return () => clearTimeout(h);
  }, [q]);
  const hits = useApi<PatientHit[]>(debounced.length >= 2 ? `/api/clinicos/patients?q=${encodeURIComponent(debounced)}` : null);
  const results = (hits.data ?? []).slice(0, 8);
  useEffect(() => {
    const close = (e: MouseEvent) => { if (!box.current?.contains(e.target as Node)) setOpen(false); };
    document.addEventListener("mousedown", close);
    return () => document.removeEventListener("mousedown", close);
  }, []);
  const go = (p: PatientHit) => { setOpen(false); setQ(""); navigate(`/clinic/patients/${p.id}`); };
  return (
    <div ref={box} className="relative w-full max-w-md">
      <label className="relative block">
        <span className="sr-only">{t("Find a patient")}</span>
        <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-text-muted" aria-hidden="true" />
        <input
          type="search" role="combobox" data-shortcut="patient-search" aria-expanded={open && results.length > 0} aria-controls={listId} aria-autocomplete="list"
          aria-activedescendant={open && results[active] ? `${listId}-${active}` : undefined}
          placeholder={t("Find a patient: name, ID or phone")} value={q}
          className="w-full rounded-lg border border-border bg-surface py-2 pl-9 pr-3 text-sm text-text placeholder:text-text-muted focus:border-brand-600 focus:outline-none focus:ring-2 focus:ring-brand-600/30"
          onChange={(e) => { setQ(e.target.value); setOpen(true); setActive(0); }}
          onFocus={() => setOpen(true)}
          onKeyDown={(e) => {
            if (e.key === "ArrowDown") { e.preventDefault(); setActive((a) => Math.min(a + 1, results.length - 1)); }
            else if (e.key === "ArrowUp") { e.preventDefault(); setActive((a) => Math.max(a - 1, 0)); }
            else if (e.key === "Enter" && results[active]) { e.preventDefault(); go(results[active]!); }
            else if (e.key === "Escape") { setOpen(false); }
          }}
        />
      </label>
      {open && debounced.length >= 2 ? (
        <ul id={listId} role="listbox" aria-label={t("Patients found")}
          className="absolute left-0 right-0 top-full z-40 mt-1 max-h-80 overflow-y-auto rounded-lg border border-border bg-surface-raised py-1 shadow-[var(--shadow-pop)]">
          {results.length === 0 ? (
            <li className="px-3 py-2 text-sm text-text-muted">{hits.isPending ? t("Searching…") : t("No patient found")}</li>
          ) : results.map((p, i) => (
            <li key={p.id} id={`${listId}-${i}`} role="option" aria-selected={i === active} onMouseEnter={() => setActive(i)} onClick={() => go(p)}
              className={`flex cursor-pointer items-center gap-3 px-3 py-2 text-sm ${i === active ? "bg-surface-sunken" : ""}`}>
                <span className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-brand-50 text-link" aria-hidden="true"><User className="h-4 w-4" /></span>
                <span className="min-w-0">
                  <span className="block truncate font-medium">{p.givenName} {p.familyName}</span>
                  <span className="block text-xs text-text-muted">{p.mrn} · {p.dateOfBirth} · {p.sex}</span>
                </span>
            </li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}
