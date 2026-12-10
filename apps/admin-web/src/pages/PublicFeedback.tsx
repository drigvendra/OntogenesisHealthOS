import { Alert, Button } from "@healthos/ui-kit";
import { useQuery } from "@tanstack/react-query";
import { CheckCircle2, ExternalLink, Star } from "lucide-react";
import { useState } from "react";
import { ApiError, api, post } from "../api";
import { useT } from "../i18n";
import { PublicShell, useBrandColor } from "./PublicBooking";

interface FeedbackPage { clinicName: string; hasLogo: boolean; brandColor: string | null; practitionerName: string | null; answered: boolean; expired: boolean }
interface Thanks { reviewUrl: string | null }

/**
 * A patient's personal feedback link (no sign-in): one to five stars and an optional comment, once. Happy patients are
 * offered the clinic's public review page afterwards; nobody is asked to post a review before rating.
 */
export function PublicFeedbackPage({ code, token }: { code: string; token: string }) {
  const t = useT();
  const base = `/api/public/clinics/${encodeURIComponent(code)}/feedback/${encodeURIComponent(token)}`;
  const page = useQuery({ queryKey: [base], queryFn: () => api<FeedbackPage>(base), retry: false });
  const p = page.data;
  useBrandColor(p?.brandColor);
  const [rating, setRating] = useState(0);
  const [hover, setHover] = useState(0);
  const [comment, setComment] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [thanks, setThanks] = useState<Thanks | null>(null);

  const submit = async () => {
    setBusy(true);
    setError(null);
    try {
      setThanks(await post<Thanks>(base, { rating, comment: comment.trim() || null }));
    } catch (e) {
      setError(e instanceof ApiError ? e.message : t("Something went wrong. Please try again."));
    } finally {
      setBusy(false);
    }
  };

  if (page.isPending) return <PublicShell><div className="h-64 animate-pulse rounded-2xl bg-surface-sunken" /></PublicShell>;
  if (!p) return <PublicShell><Alert tone="warning" title={t("This link is not valid")}>{t("Please check the link the clinic sent you.")}</Alert></PublicShell>;

  const labels = [t("Poor"), t("Fair"), t("Good"), t("Very good"), t("Excellent")];
  const shown = hover || rating;
  return (
    <PublicShell>
      <section className="overflow-hidden rounded-2xl border border-border bg-surface-raised shadow-[var(--shadow-card)]">
        <div className="bg-gradient-to-br from-brand-600 to-brand-800 px-6 py-8 text-white">
          <p className="text-sm opacity-90">{p.clinicName}</p>
          <h1 className="mt-1 text-2xl font-semibold tracking-tight">{t("How was your visit?")}</h1>
          {p.practitionerName ? <p className="mt-1 text-sm opacity-90">{t("You saw {name}", { name: p.practitionerName })}</p> : null}
        </div>
        <div className="p-6">
          {thanks ? (
            <div className="text-center" role="status">
              <CheckCircle2 className="mx-auto h-14 w-14 text-success-600 motion-safe:animate-pop" aria-hidden="true" />
              <h2 className="mt-3 text-xl font-semibold">{t("Thank you!")}</h2>
              <p className="mt-1 text-text-muted">{t("Your feedback helps the clinic look after every patient better.")}</p>
              {thanks.reviewUrl ? (
                <div className="mt-6 rounded-xl bg-surface-sunken p-4">
                  <p className="text-sm">{t("Would you share your experience publicly too? It helps other patients find the clinic.")}</p>
                  <a href={thanks.reviewUrl} target="_blank" rel="noopener noreferrer" className="mt-3 inline-flex items-center gap-2 rounded-lg bg-brand-600 px-4 py-2 text-sm font-semibold text-white hover:bg-brand-800">
                    {t("Write a public review")} <ExternalLink className="h-4 w-4" aria-hidden="true" />
                  </a>
                </div>
              ) : null}
            </div>
          ) : p.answered ? (
            <Alert tone="info" title={t("Thank you!")}>{t("We have already received your feedback.")}</Alert>
          ) : p.expired ? (
            <Alert tone="warning" title={t("This link has expired")}>{t("Feedback links work for 30 days after the visit.")}</Alert>
          ) : (
            <form onSubmit={(e) => { e.preventDefault(); if (rating) void submit(); }} className="space-y-5">
              <fieldset>
                <legend className="text-sm font-medium">{t("Your rating")}</legend>
                <div className="mt-3 flex items-center gap-1" onMouseLeave={() => setHover(0)}>
                  {[1, 2, 3, 4, 5].map((n) => (
                    <label key={n} className="cursor-pointer rounded-lg p-1 focus-within:ring-2 focus-within:ring-brand-500" onMouseEnter={() => setHover(n)}>
                      <input type="radio" name="rating" value={n} checked={rating === n} onChange={() => setRating(n)} className="sr-only" aria-label={`${n} – ${labels[n - 1]}`} />
                      <Star className={`h-10 w-10 transition-transform motion-safe:hover:scale-110 ${n <= shown ? "fill-amber-400 text-amber-500" : "text-border-strong"}`} aria-hidden="true" />
                    </label>
                  ))}
                  <span className="ml-3 text-sm font-medium text-text-muted" aria-live="polite">{shown ? labels[shown - 1] : ""}</span>
                </div>
              </fieldset>
              <label className="block text-sm font-medium">
                {t("Anything you would like to tell us? (optional)")}
                <textarea value={comment} maxLength={500} rows={4} onChange={(e) => setComment(e.target.value)}
                  className="mt-1.5 block w-full rounded-lg border border-border bg-surface px-3 py-2 text-sm focus:border-brand-500 focus:outline-none focus:ring-2 focus:ring-brand-500/30" />
                <span className="mt-1 block text-right text-xs text-text-muted">{comment.length}/500</span>
              </label>
              {error ? <Alert tone="danger" title={t("Could not send")}>{error}</Alert> : null}
              <Button type="submit" disabled={!rating || busy}>{busy ? t("Sending…") : t("Send feedback")}</Button>
              <p className="text-xs text-text-muted">{t("Your answer goes only to the clinic. Please don't include medical details here.")}</p>
            </form>
          )}
        </div>
      </section>
    </PublicShell>
  );
}
