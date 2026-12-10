import { Illustration } from "./Illustrations";
import { IconTile, type Tone } from "./Tone";
import { useId, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes, type TextareaHTMLAttributes } from "react";

const control =
  "mt-1.5 block w-full rounded-lg border border-border bg-surface-raised px-3 py-2 text-sm text-text shadow-sm " +
  "focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-brand-600 aria-[invalid=true]:border-danger-600";

interface FieldProps {
  label: string;
  error?: string | undefined;
  hint?: string;
}

export function TextField({ label, error, hint, ...props }: FieldProps & InputHTMLAttributes<HTMLInputElement>) {
  const id = useId();
  const describedBy = [error ? `${id}-err` : null, hint ? `${id}-hint` : null].filter(Boolean).join(" ") || undefined;
  return (
    <div>
      <label htmlFor={id} className="block text-sm font-medium">
        {label}
      </label>
      <input id={id} className={control} aria-invalid={error ? true : undefined} aria-describedby={describedBy} {...props} />
      {hint ? (
        <p id={`${id}-hint`} className="mt-1 text-xs text-text-muted">
          {hint}
        </p>
      ) : null}
      {error ? (
        <p id={`${id}-err`} className="mt-1 text-xs text-danger-text">
          {error}
        </p>
      ) : null}
    </div>
  );
}

export function TextAreaField({ label, error, hint, ...props }: FieldProps & TextareaHTMLAttributes<HTMLTextAreaElement>) {
  const id = useId();
  const describedBy = [error ? `${id}-err` : null, hint ? `${id}-hint` : null].filter(Boolean).join(" ") || undefined;
  return (
    <div>
      <label htmlFor={id} className="block text-sm font-medium">
        {label}
      </label>
      <textarea id={id} className={control + " min-h-24 font-[inherit] leading-relaxed"} aria-invalid={error ? true : undefined} aria-describedby={describedBy} {...props} />
      {hint ? (
        <p id={`${id}-hint`} className="mt-1 text-xs text-text-muted">
          {hint}
        </p>
      ) : null}
      {error ? (
        <p id={`${id}-err`} className="mt-1 text-xs text-danger-text">
          {error}
        </p>
      ) : null}
    </div>
  );
}

export function SelectField({
  label,
  error,
  children,
  ...props
}: FieldProps & SelectHTMLAttributes<HTMLSelectElement> & { children: ReactNode }) {
  const id = useId();
  return (
    <div>
      <label htmlFor={id} className="block text-sm font-medium">
        {label}
      </label>
      <select id={id} className={control} aria-invalid={error ? true : undefined} aria-describedby={error ? `${id}-err` : undefined} {...props}>
        {children}
      </select>
      {error ? (
        <p id={`${id}-err`} className="mt-1 text-xs text-danger-text">
          {error}
        </p>
      ) : null}
    </div>
  );
}

export function Card({ title, description, icon, actions, children, tone }: {
  title: string;
  description?: ReactNode;
  icon?: ReactNode;
  actions?: ReactNode;
  children: ReactNode;
  /** Area colour for the icon tile. */
  tone?: Tone;
}) {
  return (
    <section className="rounded-xl border border-border bg-surface-raised p-5 shadow-[var(--shadow-card)] md:p-6" aria-label={title}>
      <div className="mb-4 flex flex-wrap items-start justify-between gap-3">
        <div className="flex items-center gap-3">
          {icon ? (tone ? <IconTile tone={tone} size="sm">{icon}</IconTile> : <span className="text-link [&>svg]:h-5 [&>svg]:w-5" aria-hidden="true">{icon}</span>) : null}
          <div>
            <h2 className="text-base font-semibold">{title}</h2>
            {description ? <p className="mt-0.5 text-sm text-text-muted">{description}</p> : null}
          </div>
        </div>
        {actions}
      </div>
      {children}
    </section>
  );
}

export function Badge({ tone = "neutral", children }: { tone?: "neutral" | "success" | "warning" | "danger" | "info"; children: ReactNode }) {
  const tones = {
    neutral: { box: "bg-surface-sunken text-text-muted", dot: "bg-text-muted" },
    success: { box: "bg-success-50 text-text", dot: "bg-success-600" },
    warning: { box: "bg-warning-50 text-text", dot: "bg-warning-700" },
    danger: { box: "bg-danger-50 text-text", dot: "bg-danger-600" },
    info: { box: "bg-brand-50 text-text", dot: "bg-brand-600" },
  } as const;
  return (
    <span className={`inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-xs font-medium ${tones[tone].box}`}>
      <span className={`h-1.5 w-1.5 rounded-full ${tones[tone].dot}`} aria-hidden="true" />
      {children}
    </span>
  );
}

export interface Column<T> {
  header: string;
  cell: (row: T) => ReactNode;
}

export function DataTable<T>({ caption, columns, rows, rowKey, empty }: {
  caption: string;
  columns: Column<T>[];
  rows: T[];
  rowKey: (row: T) => string;
  empty: ReactNode;
}) {
  if (rows.length === 0) {
    return typeof empty === "string" ? (
      <div className="flex flex-col items-center rounded-lg bg-surface-sunken/60 px-4 py-5 text-center">
        <Illustration name="empty" className="h-16 w-24" />
        <p className="mt-1 text-sm text-text-muted">{empty}</p>
      </div>
    ) : <>{empty}</>;
  }

  // Phones: each row becomes a small card with "label: value" lines (CSS only, so there is one table in the page and
  // explicit roles keep it a table for screen readers). Tablets and up: a normal table that scrolls sideways if needed.
  const label = "max-sm:before:w-28 max-sm:before:shrink-0 max-sm:before:pt-0.5 max-sm:before:text-[11px] max-sm:before:font-semibold max-sm:before:uppercase max-sm:before:tracking-wide max-sm:before:text-text-muted max-sm:before:content-[attr(data-label)]";
  return (
    <div className="overflow-x-auto rounded-lg border border-border">
      <table role="table" className="min-w-full text-left text-sm max-sm:block">
        <caption className="sr-only">{caption}</caption>
        <thead role="rowgroup" className="bg-surface-sunken max-sm:sr-only">
          <tr role="row">
            {columns.map((c) => (
              <th key={c.header} role="columnheader" scope="col" className="px-4 py-2.5 text-xs font-semibold uppercase tracking-wide text-text-muted">
                {c.header}
              </th>
            ))}
          </tr>
        </thead>
        <tbody role="rowgroup" className="divide-y divide-border max-sm:block">
          {rows.map((r) => (
            <tr key={rowKey(r)} role="row" className="transition-colors hover:bg-surface-sunken/60 max-sm:block max-sm:px-4 max-sm:py-3">
              {columns.map((c) => (
                <td key={c.header} role="cell" data-label={c.header || undefined} className={`px-4 py-3 align-top max-sm:flex max-sm:items-start max-sm:gap-3 max-sm:px-0 max-sm:py-1 max-sm:empty:hidden ${c.header ? label : ""}`}>
                  {c.cell(r)}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
