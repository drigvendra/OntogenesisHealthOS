import { Button, Illustration, type IllustrationName } from "@healthos/ui-kit";
import { ArrowLeft, ArrowRight, Keyboard, X } from "lucide-react";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { useNavigate } from "react-router";
import { useT } from "./i18n";

export interface GoTarget { key: string; label: string; href: string }

const TOUR_KEY = "healthos.tour.v1";
const OPEN_TOUR = "healthos:open-tour";

function typing(target: EventTarget | null): boolean {
  const el = target as HTMLElement | null;
  return !!el && (el.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(el.tagName));
}

/** A small modal built on <dialog>, closed with Esc or the close button. */
function Modal({ open, onClose, labelledBy, children, wide = false }: { open: boolean; onClose: () => void; labelledBy: string; children: ReactNode; wide?: boolean }) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const d = ref.current;
    if (!d) return;
    if (open && !d.open) {
      if (typeof d.showModal === "function") d.showModal();
      else d.setAttribute("open", "");
    }
    if (!open && d.open) {
      if (typeof d.close === "function") d.close();
      else d.removeAttribute("open");
    }
  }, [open]);
  if (!open) return null;
  return (
    <dialog ref={ref} aria-labelledby={labelledBy} onCancel={(e) => { e.preventDefault(); onClose(); }}
      className={`m-auto w-[calc(100%-2rem)] ${wide ? "max-w-2xl" : "max-w-lg"} rounded-2xl border border-border bg-surface-raised p-0 text-text shadow-2xl backdrop:bg-black/50`}>
      {children}
    </dialog>
  );
}

function Kbd({ children }: { children: ReactNode }) {
  return <kbd className="inline-flex min-w-6 items-center justify-center rounded-md border border-border border-b-2 bg-surface px-1.5 py-0.5 font-sans text-xs font-semibold">{children}</kbd>;
}

/**
 * Keyboard shortcuts for people who work fast at the front desk: "?" shows them all, "/" jumps to patient search and
 * "g" followed by a letter opens a page. Nothing fires while typing in a field.
 */
export function KeyboardShortcuts({ targets }: { targets: GoTarget[] }) {
  const t = useT();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const pendingG = useRef<number | null>(null);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey || typing(e.target)) return;
      if (pendingG.current !== null) {
        window.clearTimeout(pendingG.current);
        pendingG.current = null;
        const hit = targets.find((x) => x.key === e.key.toLowerCase());
        if (hit) { e.preventDefault(); navigate(hit.href); }
        return;
      }
      if (e.key === "?") { e.preventDefault(); setOpen(true); }
      else if (e.key === "/") {
        const search = document.querySelector<HTMLInputElement>("[data-shortcut='patient-search']");
        if (search) { e.preventDefault(); search.focus(); }
      } else if (e.key === "g" && targets.length) {
        pendingG.current = window.setTimeout(() => { pendingG.current = null; }, 1500);
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [targets, navigate]);

  const mac = typeof navigator !== "undefined" && /Mac|iPhone|iPad/.test(navigator.platform);
  const rows: [ReactNode, string][] = [
    [<><Kbd>{mac ? "⌘" : "Ctrl"}</Kbd> <Kbd>K</Kbd></>, t("Search or jump to any page")],
    [<Kbd>/</Kbd>, t("Find a patient")],
    [<Kbd>?</Kbd>, t("Show this list")],
    [<Kbd>Esc</Kbd>, t("Close a window or list")],
    ...targets.map((x): [ReactNode, string] => [<><Kbd>g</Kbd> <Kbd>{x.key}</Kbd></>, t("Go to {page}", { page: x.label })]),
  ];
  return (
    <>
      <Button variant="ghost" icon={<Keyboard />} aria-label={t("Keyboard shortcuts")} title={t("Keyboard shortcuts (?)")} onClick={() => setOpen(true)} className="hidden lg:inline-flex" />
      <Modal open={open} onClose={() => setOpen(false)} labelledBy="shortcuts-title">
        <div className="flex items-center justify-between border-b border-border px-6 py-4">
          <h2 id="shortcuts-title" className="text-lg font-semibold">{t("Keyboard shortcuts")}</h2>
          <Button variant="ghost" icon={<X />} aria-label={t("Close")} onClick={() => setOpen(false)} />
        </div>
        <table className="w-full text-sm">
          <caption className="sr-only">{t("Keyboard shortcuts")}</caption>
          <tbody>
            {rows.map(([keys, what], i) => (
              <tr key={i} className="border-b border-border last:border-0">
                <td className="w-40 whitespace-nowrap px-6 py-2.5">{keys}</td>
                <td className="px-6 py-2.5 text-text-muted">{what}</td>
              </tr>
            ))}
          </tbody>
        </table>
        <div className="flex justify-end border-t border-border px-6 py-4">
          <Button variant="secondary" onClick={() => { setOpen(false); window.dispatchEvent(new Event(OPEN_TOUR)); }}>{t("Show the welcome tour")}</Button>
        </div>
      </Modal>
    </>
  );
}

interface Step { art: IllustrationName; title: string; body: string }

/**
 * A short welcome for someone's first visit in this browser: what HealthOS does and how to move around. It is shown once
 * (remembered in this browser only) and can be opened again from the keyboard-shortcuts window.
 */
export function WelcomeTour({ name }: { name: string }) {
  const t = useT();
  const [open, setOpen] = useState(() => {
    try { return window.localStorage.getItem(TOUR_KEY) !== "done"; } catch { return false; }
  });
  const [step, setStep] = useState(0);
  useEffect(() => {
    const show = () => { setStep(0); setOpen(true); };
    window.addEventListener(OPEN_TOUR, show);
    return () => window.removeEventListener(OPEN_TOUR, show);
  }, []);
  const close = () => {
    try { window.localStorage.setItem(TOUR_KEY, "done"); } catch { /* ignore */ }
    setOpen(false);
  };
  const steps: Step[] = [
    { art: "welcome", title: t("Welcome to HealthOS, {name}", { name }), body: t("Patients, appointments, notes, billing and reports in one place. This quick tour shows you how to get around; it takes under a minute.") },
    { art: "calendar", title: t("Start from Today"), body: t("The home page shows the day's appointments, who is waiting and what needs your attention. The big tiles take you to everyday tasks.") },
    { art: "patients", title: t("Find anything fast"), body: t("Use the search box at the top to find a patient by name, ID or phone. Press Ctrl+K to jump to any page, and ? to see all keyboard shortcuts.") },
    { art: "documents", title: t("Your typing is kept"), body: t("If the page reloads or your sign-in ends, what you typed in notes and forms is kept in this tab. Save when you are ready.") },
    { art: "done", title: t("Help is always nearby"), body: t("Each page has a short guide in its help panel, and the sidebar shows tips. Practise freely: this environment holds synthetic data only.") },
  ];
  const s = steps[step]!;
  const last = step === steps.length - 1;
  return (
    <Modal open={open} onClose={close} labelledBy="tour-title" wide>
      <div className="grid sm:grid-cols-[14rem_1fr]">
        <div className="flex items-center justify-center rounded-t-2xl bg-gradient-to-br from-brand-50 to-surface-sunken p-6 sm:rounded-l-2xl sm:rounded-tr-none">
          <Illustration key={s.art} name={s.art} className="h-32 w-44 motion-safe:animate-pop" />
        </div>
        <div className="flex flex-col p-6">
          <div className="flex items-start justify-between gap-3">
            <p className="text-xs font-semibold uppercase tracking-wide text-link">{t("Step {n} of {total}", { n: step + 1, total: steps.length })}</p>
            <Button variant="ghost" icon={<X />} aria-label={t("Close the tour")} onClick={close} />
          </div>
          <h2 id="tour-title" className="mt-1 text-xl font-semibold tracking-tight">{s.title}</h2>
          <p className="mt-2 flex-1 text-sm leading-relaxed text-text-muted">{s.body}</p>
          <div className="mt-6 flex items-center gap-2">
            <span className="mr-auto flex gap-1.5" aria-hidden="true">
              {steps.map((_, i) => <span key={i} className={`h-1.5 rounded-full transition-all ${i === step ? "w-6 bg-brand-600" : "w-1.5 bg-border-strong"}`} />)}
            </span>
            {step > 0 ? <Button variant="ghost" icon={<ArrowLeft />} onClick={() => setStep(step - 1)}>{t("Back")}</Button> : <Button variant="ghost" onClick={close}>{t("Skip")}</Button>}
            {last ? <Button onClick={close}>{t("Get started")}</Button> : <Button icon={<ArrowRight />} onClick={() => setStep(step + 1)}>{t("Next")}</Button>}
          </div>
        </div>
      </div>
    </Modal>
  );
}
