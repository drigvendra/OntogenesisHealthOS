import { useId } from "react";
import { currentLocale, useT } from "../i18n";

export interface TrendSeries { name: string; tone: "rose" | "blue" | "teal" | "violet"; points: { at: number; value: number; note?: string }[] }

const STROKE = { rose: "stroke-rose-700", blue: "stroke-blue-700", teal: "stroke-teal-700", violet: "stroke-violet-700" } as const;
const FILL = { rose: "fill-rose-700", blue: "fill-blue-700", teal: "fill-teal-700", violet: "fill-violet-700" } as const;

const W = 480, H = 190, L = 40, R = 64, T = 14, B = 26;

/** Rounded axis steps (1, 2, 5 × 10ⁿ) covering the values. */
function ticks(min: number, max: number) {
  const span = Math.max(max - min, 1);
  const raw = span / 4;
  const mag = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 5, 10].map((m) => m * mag).find((s) => s >= raw)!;
  const lo = Math.floor(min / step) * step;
  const hi = Math.ceil(max / step) * step;
  const out: number[] = [];
  for (let v = lo; v <= hi + step / 2; v += step) out.push(Number(v.toFixed(6)));
  return out;
}

/**
 * A small line chart of one measure over time: one axis, thin lines, markers on every reading with a hover note, series
 * named at the end of their line (and in a legend when there are two), optional dashed reference lines. The readings table
 * on the same page is the text alternative.
 */
export function TrendChart({ title, unit, series, references = [] }: { title: string; unit: string; series: TrendSeries[]; references?: { value: number; label: string }[] }) {
  const t = useT();
  const id = useId();
  const all = series.flatMap((s) => s.points);
  if (all.length < 2) return null;
  const values = [...all.map((p) => p.value), ...references.map((r) => r.value)];
  const ys = ticks(Math.min(...values), Math.max(...values));
  const yMin = ys[0]!, yMax = ys[ys.length - 1]!;
  const tMin = Math.min(...all.map((p) => p.at)), tMax = Math.max(...all.map((p) => p.at));
  const x = (at: number) => L + (tMax === tMin ? (W - L - R) / 2 : ((at - tMin) / (tMax - tMin)) * (W - L - R));
  const y = (v: number) => T + (1 - (v - yMin) / (yMax - yMin || 1)) * (H - T - B);
  const day = (at: number) => new Date(at).toLocaleDateString(currentLocale(), { day: "numeric", month: "short", year: "2-digit" });
  const fmt = (v: number) => v.toLocaleString(currentLocale(), { maximumFractionDigits: 1 });
  const latest = series.map((s) => `${s.name} ${fmt(s.points[s.points.length - 1]!.value)}`).join(", ");
  return (
    <figure className="min-w-0">
      <figcaption className="flex flex-wrap items-baseline justify-between gap-2">
        <span className="text-sm font-semibold" id={`${id}-title`}>{title} <span className="font-normal text-text-muted">({unit})</span></span>
        {series.length > 1 ? (
          <span className="flex gap-3 text-xs text-text-muted" aria-hidden="true">
            {series.map((s) => <span key={s.name} className="inline-flex items-center gap-1.5"><svg width="14" height="4"><line x1="0" y1="2" x2="14" y2="2" className={STROKE[s.tone]} strokeWidth="2" /></svg>{s.name}</span>)}
          </span>
        ) : null}
      </figcaption>
      <svg viewBox={`0 0 ${W} ${H}`} className="mt-1 h-auto w-full overflow-visible" role="img"
        aria-label={t("{title} over time, {n} readings from {from} to {to}; latest: {latest}.", { title, n: all.length, from: day(tMin), to: day(tMax), latest })}>
        {ys.map((v) => (
          <g key={v}>
            <line x1={L} x2={W - R} y1={y(v)} y2={y(v)} className="stroke-border" strokeWidth="1" />
            <text x={L - 6} y={y(v)} dy="0.32em" textAnchor="end" className="fill-text-muted text-[11px] tabular-nums">{fmt(v)}</text>
          </g>
        ))}
        {references.map((r) => (
          <g key={r.label}>
            <line x1={L} x2={W - R} y1={y(r.value)} y2={y(r.value)} className="stroke-text-muted" strokeWidth="1" strokeDasharray="4 4" opacity="0.6" />
          </g>
        ))}
        <text x={L} y={H - 6} className="fill-text-muted text-[11px]">{day(tMin)}</text>
        <text x={W - R} y={H - 6} textAnchor="end" className="fill-text-muted text-[11px]">{day(tMax)}</text>
        {series.map((s) => {
          const pts = [...s.points].sort((a, b) => a.at - b.at);
          const last = pts[pts.length - 1]!;
          return (
            <g key={s.name}>
              {pts.length > 1 ? <polyline points={pts.map((p) => `${x(p.at)},${y(p.value)}`).join(" ")} fill="none" className={STROKE[s.tone]} strokeWidth="2" strokeLinejoin="round" strokeLinecap="round" /> : null}
              {pts.map((p) => (
                <g key={p.at} className="group">
                  <circle cx={x(p.at)} cy={y(p.value)} r="12" className="fill-transparent" />
                  <circle cx={x(p.at)} cy={y(p.value)} r="4" className={`${FILL[s.tone]} stroke-surface-raised`} strokeWidth="2" />
                  <title>{`${s.name}: ${fmt(p.value)} ${unit} · ${day(p.at)}${p.note ? ` · ${p.note}` : ""}`}</title>
                </g>
              ))}
              <text x={x(last.at) + 8} y={y(last.value)} dy="0.32em" className="fill-text text-[11px] font-medium tabular-nums">{fmt(last.value)}{series.length > 1 ? ` ${s.name}` : ""}</text>
            </g>
          );
        })}
      </svg>
      {references.length ? <p className="mt-1 text-xs text-text-muted">{t("Dashed lines: {values}", { values: references.map((r) => r.label).join(", ") })}</p> : null}
    </figure>
  );
}
