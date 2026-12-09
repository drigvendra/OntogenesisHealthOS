import type { ReactNode } from "react";

/** Area colours: each part of the product has its own accent so people always know where they are. */
export type Tone = "teal" | "blue" | "green" | "violet" | "amber" | "indigo" | "rose" | "slate";

// Literal class names (Tailwind only generates classes it can see in the source).
export const toneTile: Record<Tone, string> = {
  teal: "bg-teal-50 text-teal-700",
  blue: "bg-blue-50 text-blue-700",
  green: "bg-green-50 text-green-700",
  violet: "bg-violet-50 text-violet-700",
  amber: "bg-amber-50 text-amber-700",
  indigo: "bg-indigo-50 text-indigo-700",
  rose: "bg-rose-50 text-rose-700",
  slate: "bg-slate-50 text-slate-700",
};

export const toneSolid: Record<Tone, string> = {
  teal: "bg-teal-600",
  blue: "bg-blue-600",
  green: "bg-green-600",
  violet: "bg-violet-600",
  amber: "bg-amber-600",
  indigo: "bg-indigo-600",
  rose: "bg-rose-600",
  slate: "bg-slate-600",
};

/** A rounded square holding an icon in the area's colour (soft tile, or solid with a white icon). */
export function IconTile({ tone = "teal", solid = false, size = "md", children }: { tone?: Tone; solid?: boolean; size?: "sm" | "md" | "lg"; children: ReactNode }) {
  const box = size === "sm" ? "h-7 w-7 rounded-md [&>svg]:h-4 [&>svg]:w-4" : size === "lg" ? "h-12 w-12 rounded-xl [&>svg]:h-6 [&>svg]:w-6" : "h-9 w-9 rounded-lg [&>svg]:h-[18px] [&>svg]:w-[18px]";
  return (
    <span className={`flex shrink-0 items-center justify-center ${box} ${solid ? `${toneSolid[tone]} text-white` : toneTile[tone]}`} aria-hidden="true">
      {children}
    </span>
  );
}
