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
        {[92, 78, 85].map((w) => <div key={w} className="skeleton h-3.5 rounded" style={{ width: `${w}%` }} aria-hidden="true" />)}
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
  return iso ? new Date(iso).toLocaleString(currentLocale(), { day: "numeric", month: "short", year: "numeric", hour: "numeric", minute: "2-digit" }) : "—";
}

/** Shrinks a picture to at most <max> px as JPEG before upload (keeps the original if the browser cannot). */
export async function shrinkPhoto(file: File, max = 512): Promise<Blob> {
  try {
    const bitmap = await createImageBitmap(file);
    const scale = Math.min(1, max / Math.max(bitmap.width, bitmap.height));
    const canvas = document.createElement("canvas");
    canvas.width = Math.round(bitmap.width * scale);
    canvas.height = Math.round(bitmap.height * scale);
    canvas.getContext("2d")!.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    return await new Promise<Blob>((resolve, reject) => canvas.toBlob((b) => (b ? resolve(b) : reject(new Error("no image"))), "image/jpeg", 0.85));
  } catch {
    return file;
  }
}

/** Uploads one image file to an endpoint that takes a multipart "file" field (PUT). */
export function uploadImage(path: string, file: Blob, name = "image.jpg") {
  const form = new FormData();
  form.append("file", file, name);
  return api(path, { method: "PUT", body: form });
}
