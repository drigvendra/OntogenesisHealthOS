import { Illustration, type IllustrationName } from "./Illustrations";
import { IconTile, toneSolid, toneTile, type Tone } from "./Tone";
import { CheckCircle2, X } from "lucide-react";
import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from "react";

/** Soft area-coloured backdrops for illustrated page headers (literal classes for Tailwind). */
const toneBackdrop: Record<Tone, string> = {
  teal: "from-teal-50", blue: "from-blue-50", green: "from-green-50", violet: "from-violet-50",
  amber: "from-amber-50", indigo: "from-indigo-50", rose: "from-rose-50", slate: "from-slate-50",
};

/**
 * Page header. With an illustration it becomes a banner: the area's colour as a soft backdrop, a drawing on the right and
 * up to four short tips saying what can be done on the page.
 */
export function PageHeader({ icon, title, description, actions, tone = "teal", illustration, tips }: {
  icon?: ReactNode; title: string; description?: ReactNode; actions?: ReactNode; tone?: Tone; illustration?: IllustrationName; tips?: string[];
}) {
  const banner = illustration !== undefined;
  return (
    <div className={`relative mb-6 overflow-hidden rounded-2xl border border-border shadow-[var(--shadow-card)] ${banner ? `bg-gradient-to-br ${toneBackdrop[tone]} via-surface-raised to-surface-raised` : "bg-surface-raised"}`}>
      <HeaderPattern tone={tone} />
      <div className="relative flex flex-wrap items-start justify-between gap-4 px-5 py-5 md:px-6">
        <div className="flex min-w-0 flex-1 items-start gap-4">
          {icon ? <IconTile tone={tone} solid size="lg">{icon}</IconTile> : null}
          <div className="min-w-0">
            <h1 className="text-xl font-semibold tracking-tight md:text-2xl">{title}</h1>
            {description ? <p className="mt-1 max-w-3xl text-sm text-text-muted">{description}</p> : null}
            {tips && tips.length > 0 ? (
              <ul className="mt-3 flex flex-wrap gap-2" aria-label="What you can do here">
                {tips.slice(0, 4).map((tip) => (
                  <li key={tip} className="inline-flex items-center gap-1.5 rounded-full border border-border bg-surface-raised/80 px-3 py-1 text-xs text-text">
                    <span className={`h-1.5 w-1.5 rounded-full ${toneSolid[tone]}`} aria-hidden="true" />{tip}
                  </li>
                ))}
              </ul>
            ) : null}
            {actions ? <div className="mt-4 flex flex-wrap items-center gap-2">{actions}</div> : null}
          </div>
        </div>
        {banner ? <Illustration name={illustration} className="hidden h-32 w-44 shrink-0 lg:block" /> : null}
      </div>
    </div>
  );
}

export function StatCard({ icon, label, value, hint, tone = "teal", trend }: { icon: ReactNode; label: string; value: ReactNode; hint?: string; tone?: Tone; trend?: ReactNode }) {
  return (
    <div className="relative overflow-hidden rounded-xl border border-border bg-surface-raised p-4 shadow-[var(--shadow-card)] md:p-5">
      <span className={`absolute inset-x-0 top-0 h-1 ${toneSolid[tone]}`} aria-hidden="true" />
      <div className="flex items-center justify-between gap-2">
        <p className="text-sm font-medium text-text-muted">{label}</p>
        <IconTile tone={tone}>{icon}</IconTile>
      </div>
      <p className="mt-2 text-2xl font-semibold tracking-tight tabular-nums md:text-[1.75rem]">{value}</p>
      {trend ? <div className="mt-2">{trend}</div> : null}
      {hint ? <p className="mt-1 text-xs text-text-muted">{hint}</p> : null}
    </div>
  );
}

/** Decorative pattern for page headers: soft rings in the area's colour at the right edge (hidden from assistive technology). */
function HeaderPattern({ tone }: { tone: Tone }) {
  return (
    <svg className={`pointer-events-none absolute -right-10 -top-16 h-56 w-56 opacity-60 ${toneTile[tone].split(" ")[1]}`} viewBox="0 0 200 200" aria-hidden="true">
      {[90, 70, 50, 30].map((r) => <circle key={r} cx="120" cy="80" r={r} fill="none" stroke="currentColor" strokeOpacity={0.18} strokeWidth="1.2" />)}
      <circle cx="150" cy="50" r="6" fill="currentColor" fillOpacity={0.25} />
      <circle cx="70" cy="140" r="3" fill="currentColor" fillOpacity={0.2} />
    </svg>
  );
}

export function EmptyState({ icon, title, description, action, illustration }: { icon?: ReactNode; title: string; description?: string; action?: ReactNode; illustration?: IllustrationName }) {
  return (
    <div className="flex flex-col items-center rounded-xl border border-dashed border-border bg-surface-sunken/60 px-6 py-8 text-center">
      {illustration || !icon ? <Illustration name={illustration ?? "empty"} className="mb-2 h-24 w-36" />
        : <span className="mb-3 flex h-12 w-12 items-center justify-center rounded-full bg-surface-raised text-text-muted shadow-[var(--shadow-card)] [&>svg]:h-6 [&>svg]:w-6" aria-hidden="true">{icon}</span>}
      <p className="font-medium">{title}</p>
      {description ? <p className="mt-1 max-w-md text-sm text-text-muted">{description}</p> : null}
      {action ? <div className="mt-4">{action}</div> : null}
    </div>
  );
}

export function Avatar({ name }: { name: string }) {
  const initials = name.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]!.toUpperCase()).join("") || "?";
  return (
    <span className="flex h-9 w-9 items-center justify-center rounded-full bg-gradient-to-br from-brand-500 to-accent-500 text-sm font-semibold text-white" aria-hidden="true">
      {initials}
    </span>
  );
}

/** Short contextual explanation shown on a page ("what is this and why does it matter"). */
export function HelpPanel({ title, children }: { title: string; children: ReactNode }) {
  return (
    <div role="note" aria-label={title} className="rounded-xl border border-brand-100 bg-brand-50 p-5 text-sm">
      <p className="mb-2 font-semibold text-brand-900">{title}</p>
      <div className="space-y-2 text-text">{children}</div>
    </div>
  );
}

// ---- Toasts ------------------------------------------------------------------------------------

interface Toast { id: number; message: string }
const ToastContext = createContext<(message: string) => void>(() => undefined);

export function ToastProvider({ children }: { children: ReactNode }) {
  const [toasts, setToasts] = useState<Toast[]>([]);
  const push = useCallback((message: string) => {
    setToasts((t) => [...t, { id: Date.now() + Math.random(), message }]);
  }, []);

  return (
    <ToastContext.Provider value={push}>
      {children}
      <div className="pointer-events-none fixed bottom-4 right-4 z-50 flex flex-col gap-2" role="status" aria-live="polite">
        {toasts.map((t) => <ToastItem key={t.id} toast={t} onDone={() => setToasts((all) => all.filter((x) => x.id !== t.id))} />)}
      </div>
    </ToastContext.Provider>
  );
}

function ToastItem({ toast, onDone }: { toast: Toast; onDone: () => void }) {
  useEffect(() => {
    const timer = setTimeout(onDone, 4000);
    return () => clearTimeout(timer);
  }, [onDone]);
  return (
    <div className="pointer-events-auto flex items-center gap-3 rounded-lg border border-border bg-surface-raised px-4 py-3 text-sm shadow-lg">
      <CheckCircle2 className="h-4 w-4 text-success-text" aria-hidden="true" />
      <span>{toast.message}</span>
      <button type="button" className="ml-2 text-text-muted hover:text-text" aria-label="Dismiss" onClick={onDone}><X className="h-4 w-4" /></button>
    </div>
  );
}

export const useToast = () => useContext(ToastContext);

/** A small single-series trend line under a figure (decorative; the figure and its hint carry the numbers). */
export function Sparkline({ values, label }: { values: number[]; label: string }) {
  if (values.length < 2) return null;
  const max = Math.max(1, ...values);
  const step = 100 / (values.length - 1);
  const points = values.map((v, i) => `${(i * step).toFixed(2)},${(28 - (v / max) * 26).toFixed(2)}`).join(" ");
  return (
    <svg viewBox="0 0 100 30" preserveAspectRatio="none" className="h-8 w-full" role="img" aria-label={label}>
      <polyline points={`0,30 ${points} 100,30`} className="fill-brand-50 stroke-none" />
      <polyline points={points} fill="none" className="stroke-brand-600" strokeWidth="2" vectorEffect="non-scaling-stroke" strokeLinejoin="round" strokeLinecap="round" />
    </svg>
  );
}

/**
 * A number that counts up from zero when it first appears (about 0.8 s, easing out). Shows the final value at once for
 * people who prefer reduced motion and where animation is unavailable; screen readers always get the final value.
 */
export function CountUp({ value, format = (n) => n.toLocaleString() }: { value: number; format?: (n: number) => string }) {
  const animate = typeof window !== "undefined" && typeof window.matchMedia === "function" && typeof window.requestAnimationFrame === "function"
    && !window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const [shown, setShown] = useState(animate ? 0 : value);
  useEffect(() => {
    if (!animate) { setShown(value); return; }
    let frame = 0;
    const start = performance.now();
    const tick = (now: number) => {
      const p = Math.min(1, (now - start) / 800);
      setShown(value * (1 - Math.pow(1 - p, 3)));
      if (p < 1) frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
  }, [value, animate]);
  return (
    <>
      <span aria-hidden="true">{format(Math.round(shown))}</span>
      <span className="sr-only">{format(value)}</span>
    </>
  );
}
