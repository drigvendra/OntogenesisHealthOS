import type { ReactNode } from "react";

/**
 * Original flat illustrations for empty states and welcome screens. Drawn with theme colours (they adapt to light and dark
 * themes and to the organization's brand colour) and hidden from assistive technology; the text beside them says what matters.
 */
export type IllustrationName = "empty" | "calendar" | "patients" | "tooth" | "eye" | "chart" | "documents" | "done" | "clinic"
  | "billing" | "team" | "settings" | "booking" | "chair" | "hospital" | "welcome";

const ink = "fill-surface-raised stroke-border-strong";

export function Illustration({ name, className = "h-28 w-40" }: { name: IllustrationName; className?: string }) {
  return (
    <svg viewBox="0 0 160 112" className={className} aria-hidden="true" focusable="false">
      {/* soft backdrop shared by every scene */}
      <ellipse cx="80" cy="100" rx="58" ry="7" className="fill-surface-sunken" />
      <circle cx="80" cy="52" r="44" className="fill-brand-50" />
      <circle cx="128" cy="20" r="5" className="fill-brand-100" />
      <circle cx="28" cy="78" r="3.5" className="fill-brand-100" />
      {scenes[name]}
    </svg>
  );
}

const scenes: Record<IllustrationName, ReactNode> = {
  empty: (
    <g strokeWidth="2" strokeLinejoin="round">
      <path d="M48 46 L80 34 L112 46 L112 82 L80 94 L48 82 Z" className={ink} />
      <path d="M48 46 L80 58 L112 46 M80 58 L80 94" className="fill-none stroke-border-strong" />
      <path d="M48 46 L36 58 L68 70 L80 58" className="fill-brand-100 stroke-border-strong" />
      <path d="M112 46 L124 58 L92 70 L80 58" className="fill-brand-100 stroke-border-strong" />
    </g>
  ),
  calendar: (
    <g strokeWidth="2">
      <rect x="44" y="30" width="72" height="62" rx="8" className={ink} />
      <rect x="44" y="30" width="72" height="16" rx="8" className="fill-brand-600 stroke-brand-600" />
      <path d="M58 24 v12 M102 24 v12" className="stroke-text" strokeLinecap="round" />
      {[0, 1, 2, 3].map((c) => [0, 1, 2].map((r) => (
        <rect key={`${c}${r}`} x={52 + c * 15} y={54 + r * 12} width="9" height="7" rx="2"
          className={c === 2 && r === 1 ? "fill-accent-500 stroke-none" : "fill-surface-sunken stroke-none"} />
      )))}
    </g>
  ),
  patients: (
    <g strokeWidth="2">
      <circle cx="64" cy="46" r="11" className={ink} />
      <path d="M44 86 c2 -16 12 -24 20 -24 s18 8 20 24 Z" className={ink} />
      <circle cx="98" cy="42" r="13" className="fill-brand-100 stroke-border-strong" />
      <path d="M74 88 c2 -18 14 -28 24 -28 s22 10 24 28 Z" className="fill-brand-600 stroke-brand-600" />
    </g>
  ),
  tooth: (
    <g strokeWidth="2" strokeLinejoin="round">
      <path d="M60 30 c-12 0 -18 10 -16 24 c2 12 6 18 8 30 c1 8 4 12 8 12 c5 0 6 -8 8 -16 c1 -5 4 -8 6 -8 s5 3 6 8 c2 8 3 16 8 16 c4 0 7 -4 8 -12 c2 -12 6 -18 8 -30 c2 -14 -4 -24 -16 -24 c-6 0 -10 3 -14 3 s-8 -3 -14 -3 Z"
        className={ink} />
      <path d="M62 44 c4 -4 10 -4 14 -1" className="fill-none stroke-brand-600" strokeLinecap="round" />
      <circle cx="104" cy="34" r="8" className="fill-accent-500 stroke-none" />
      <path d="M100 34 l3 3 l5 -6" className="fill-none stroke-white" strokeLinecap="round" />
    </g>
  ),
  eye: (
    <g strokeWidth="2">
      <path d="M36 56 C52 32 108 32 124 56 C108 80 52 80 36 56 Z" className={ink} />
      <circle cx="80" cy="56" r="15" className="fill-brand-600 stroke-brand-600" />
      <circle cx="80" cy="56" r="6" className="fill-text stroke-none" />
      <circle cx="85" cy="51" r="3" className="fill-white stroke-none" />
    </g>
  ),
  chart: (
    <g strokeWidth="2">
      <rect x="42" y="28" width="76" height="62" rx="8" className={ink} />
      {[["52", "60", "22"], ["66", "50", "32"], ["80", "64", "18"], ["94", "42", "40"]].map(([x, y, h]) => (
        <rect key={x} x={x} y={y} width="9" height={h} rx="3" className="fill-brand-600 stroke-none" />
      ))}
      <path d="M50 46 L66 40 L82 48 L104 34" className="fill-none stroke-accent-500" strokeLinecap="round" strokeLinejoin="round" />
    </g>
  ),
  documents: (
    <g strokeWidth="2">
      <rect x="58" y="26" width="52" height="66" rx="6" className="fill-brand-100 stroke-border-strong" />
      <rect x="48" y="32" width="52" height="66" rx="6" className={ink} />
      {[46, 56, 66, 76].map((y, i) => <path key={y} d={`M58 ${y} h${i === 3 ? 18 : 32}`} className="stroke-border-strong" strokeLinecap="round" />)}
      <circle cx="96" cy="88" r="9" className="fill-brand-600 stroke-none" />
      <path d="M92 88 l3 3 l5 -6" className="fill-none stroke-white" strokeLinecap="round" />
    </g>
  ),
  done: (
    <g strokeWidth="3">
      <circle cx="80" cy="54" r="26" className="fill-success-600 stroke-none" />
      <path d="M68 54 l8 8 l16 -18" className="fill-none stroke-white" strokeLinecap="round" strokeLinejoin="round" />
    </g>
  ),
  clinic: (
    <g strokeWidth="2" strokeLinejoin="round">
      <path d="M40 92 V52 L80 30 L120 52 V92 Z" className={ink} />
      <rect x="70" y="66" width="20" height="26" rx="2" className="fill-brand-100 stroke-border-strong" />
      <rect x="50" y="60" width="12" height="12" rx="2" className="fill-surface-sunken stroke-border-strong" />
      <rect x="98" y="60" width="12" height="12" rx="2" className="fill-surface-sunken stroke-border-strong" />
      <circle cx="80" cy="48" r="9" className="fill-brand-600 stroke-none" />
      <path d="M80 43 v10 M75 48 h10" className="stroke-white" strokeLinecap="round" />
    </g>
  ),
  billing: (
    <g strokeWidth="2" strokeLinejoin="round">
      <path d="M50 24 h52 v68 l-6 -5 l-6 5 l-6 -5 l-6 5 l-6 -5 l-6 5 l-6 -5 l-6 5 l-4 -4 Z" className={ink} />
      {[38, 48, 58].map((y, i) => <path key={y} d={`M60 ${y} h${i === 2 ? 20 : 32}`} className="stroke-border-strong" strokeLinecap="round" />)}
      <path d="M60 72 h32" className="stroke-brand-600" strokeWidth="3" strokeLinecap="round" />
      <circle cx="112" cy="74" r="14" className="fill-amber-600 stroke-none" />
      <path d="M106 68 h12 M106 73 h12 M110 68 c6 0 6 9 0 9 l7 7" className="fill-none stroke-white" strokeLinecap="round" strokeWidth="2" />
    </g>
  ),
  team: (
    <g strokeWidth="2">
      <circle cx="58" cy="44" r="10" className={ink} />
      <path d="M40 84 c2 -14 10 -22 18 -22 s16 8 18 22 Z" className={ink} />
      <circle cx="102" cy="44" r="10" className={ink} />
      <path d="M84 84 c2 -14 10 -22 18 -22 s16 8 18 22 Z" className={ink} />
      <circle cx="80" cy="38" r="12" className="fill-brand-100 stroke-border-strong" />
      <path d="M58 90 c2 -18 12 -28 22 -28 s20 10 22 28 Z" className="fill-brand-600 stroke-brand-600" />
      <path d="M74 70 h12 M80 64 v12" className="stroke-white" strokeLinecap="round" strokeWidth="2.5" />
    </g>
  ),
  settings: (
    <g strokeWidth="2">
      <circle cx="68" cy="54" r="22" className={ink} strokeDasharray="7 5" strokeWidth="7" />
      <circle cx="68" cy="54" r="9" className="fill-brand-600 stroke-none" />
      <circle cx="104" cy="74" r="13" className="fill-surface-raised stroke-border-strong" strokeDasharray="5 4" strokeWidth="5" />
      <circle cx="104" cy="74" r="5" className="fill-accent-500 stroke-none" />
    </g>
  ),
  booking: (
    <g strokeWidth="2">
      <rect x="58" y="20" width="44" height="76" rx="8" className={ink} />
      <rect x="64" y="30" width="32" height="44" rx="3" className="fill-brand-50 stroke-none" />
      {[0, 1, 2].map((r) => [0, 1, 2].map((c) => (
        <rect key={`${r}${c}`} x={67 + c * 10} y={36 + r * 11} width="7" height="7" rx="1.5" className={r === 1 && c === 1 ? "fill-brand-600" : "fill-surface-raised"} />
      )))}
      <rect x="70" y="80" width="20" height="6" rx="3" className="fill-brand-600 stroke-none" />
      <circle cx="114" cy="36" r="10" className="fill-success-600 stroke-none" />
      <path d="M109 36 l3 3 l6 -6" className="fill-none stroke-white" strokeLinecap="round" />
    </g>
  ),
  chair: (
    <g strokeWidth="2" strokeLinejoin="round">
      <path d="M46 60 c0 -18 6 -28 14 -28 c6 0 8 6 8 12 v22 Z" className={ink} />
      <path d="M60 66 h44 c8 0 12 4 14 12 h-58 Z" className="fill-brand-600 stroke-brand-600" />
      <path d="M86 78 v12 M70 92 h34" className="stroke-text" strokeLinecap="round" strokeWidth="3" />
      <path d="M100 30 v14 M92 44 h16" className="stroke-border-strong" strokeLinecap="round" />
      <circle cx="100" cy="26" r="6" className="fill-accent-500 stroke-none" />
      <path d="M118 52 c6 -4 10 -2 10 4" className="fill-none stroke-border-strong" strokeLinecap="round" />
    </g>
  ),
  hospital: (
    <g strokeWidth="2" strokeLinejoin="round">
      <rect x="40" y="40" width="80" height="52" rx="4" className={ink} />
      <rect x="62" y="24" width="36" height="20" rx="3" className="fill-brand-100 stroke-border-strong" />
      <path d="M80 28 v12 M74 34 h12" className="stroke-brand-600" strokeLinecap="round" strokeWidth="3" />
      {[0, 1, 2, 3].map((c) => [0, 1].map((r) => (
        <rect key={`${c}${r}`} x={48 + c * 18} y={50 + r * 14} width="10" height="8" rx="1.5" className="fill-surface-sunken stroke-border-strong" />
      )))}
      <rect x="72" y="78" width="16" height="14" rx="2" className="fill-brand-600 stroke-none" />
    </g>
  ),
  welcome: (
    <g strokeWidth="2" strokeLinejoin="round">
      <circle cx="72" cy="38" r="12" className="fill-brand-100 stroke-border-strong" />
      <path d="M50 92 c2 -22 12 -34 22 -34 s20 12 22 34 Z" className="fill-brand-600 stroke-brand-600" />
      <path d="M90 66 l14 -16" className="stroke-brand-600" strokeLinecap="round" strokeWidth="6" />
      <circle cx="106" cy="47" r="5" className="fill-brand-100 stroke-border-strong" />
      <rect x="98" y="62" width="22" height="28" rx="3" className={ink} />
      {[70, 76, 82].map((y) => <path key={y} d={`M103 ${y} h12`} className="stroke-border-strong" strokeLinecap="round" />)}
      <path d="M118 22 l3 6 l6 1 l-5 4 l1 6 l-5 -3 l-5 3 l1 -6 l-5 -4 l6 -1 Z" className="fill-amber-600 stroke-none" />
    </g>
  ),
};
