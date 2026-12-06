/** HealthOS mark: a cell (ontogenesis) inside a shield-like rounded square, with a pulse line. */
export function LogoMark({ size = 32, className = "" }: { size?: number; className?: string }) {
  return (
    <svg width={size} height={size} viewBox="0 0 40 40" aria-hidden="true" className={className}>
      <defs>
        <linearGradient id="hos-logo-g" x1="0" y1="0" x2="1" y2="1">
          <stop offset="0" stopColor="oklch(0.62 0.12 185)" />
          <stop offset="1" stopColor="oklch(0.5 0.16 275)" />
        </linearGradient>
      </defs>
      <rect x="2" y="2" width="36" height="36" rx="10" fill="url(#hos-logo-g)" />
      <circle cx="20" cy="20" r="10.5" fill="none" stroke="white" strokeOpacity="0.9" strokeWidth="2" />
      <circle cx="23.5" cy="16.5" r="2.4" fill="white" fillOpacity="0.9" />
      <path d="M9 21.5h6l2.2-4.5 3.3 9 2.5-6h8" fill="none" stroke="white" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" />
    </svg>
  );
}

export function Logo({ product = "HealthOS", tone = "light" }: { product?: string; tone?: "light" | "dark" }) {
  return (
    <span className="inline-flex items-center gap-2.5">
      <LogoMark />
      <span className="leading-tight">
        <span className={`block text-[15px] font-semibold tracking-tight ${tone === "light" ? "text-white" : "text-text"}`}>{product}</span>
        <span className={`block text-[11px] ${tone === "light" ? "text-sidebar-muted" : "text-text-muted"}`}>by Ontogenesis</span>
      </span>
    </span>
  );
}
