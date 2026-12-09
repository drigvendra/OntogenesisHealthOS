import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Alert, useToast } from "@healthos/ui-kit";
import { useState, type FormEvent } from "react";
import { api, ApiError } from "./api";
import { currentLocale } from "./i18n";

export function useApi<T>(path: string | null) {
  return useQuery({ queryKey: [path], queryFn: () => api<T>(path!), enabled: path !== null, retry: false });
}

export function QueryState({ error, isPending, label }: { error: unknown; isPending: boolean; label: string }) {
  if (isPending) {
    return (
      <div role="status" className="space-y-2.5 py-1" aria-busy="true">
        <span className="sr-only">Loading {label}…</span>
        {[92, 78, 85].map((w) => <div key={w} className="h-3.5 animate-pulse rounded bg-surface-sunken" style={{ width: `${w}%` }} aria-hidden="true" />)}
      </div>
    );
  }
  if (error) return <Alert tone="danger" title={`Could not load ${label}`}>{error instanceof Error ? error.message : null}</Alert>;
  return null;
}

/** Form submission with server validation errors mapped to fields, and query invalidation on success. */
export function useSubmit(invalidate: string[], successMessage?: string) {
  const qc = useQueryClient();
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  async function run(e: FormEvent | null, action: () => Promise<unknown>): Promise<boolean> {
    e?.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await action();
      await Promise.all(invalidate.map((k) => qc.invalidateQueries({ queryKey: [k] })));
      if (successMessage) toast(successMessage);
      return true;
    } catch (err) {
      setError(err instanceof ApiError ? err : new ApiError(0, "Something went wrong. Try again."));
      return false;
    } finally {
      setBusy(false);
    }
  }

  const field = (name: string) => error?.fieldErrors[name]?.[0];
  return { run, busy, error, field };
}

export function SubmitError({ error }: { error: ApiError | null }) {
  if (!error || Object.keys(error.fieldErrors).length > 0) return null;
  return <Alert tone="danger" title={error.message} />;
}

export function formatDate(iso: string | null): string {
  return iso ? new Date(iso).toLocaleString(currentLocale()) : "—";
}
