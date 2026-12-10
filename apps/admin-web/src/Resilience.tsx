import { Button, Illustration } from "@healthos/ui-kit";
import { Home, LogIn, RefreshCw, RotateCcw } from "lucide-react";
import { Component, useEffect, useRef, useState, type ErrorInfo, type ReactNode } from "react";
import { Link } from "react-router";
import { loginUrl, SESSION_EXPIRED_EVENT } from "./api";
import { useT } from "./i18n";

/** A friendly full-page message with an illustration and clear next steps. */
function FriendlyPage({ title, children, actions, art = "empty" }: { title: string; children: ReactNode; actions: ReactNode; art?: "empty" | "documents" }) {
  return (
    <section className="mx-auto flex max-w-xl flex-col items-center px-4 py-16 text-center">
      <Illustration name={art} className="h-40 w-56" />
      <h1 className="mt-6 text-2xl font-semibold tracking-tight">{title}</h1>
      <div className="mt-2 text-text-muted">{children}</div>
      <div className="mt-6 flex flex-wrap justify-center gap-3">{actions}</div>
    </section>
  );
}

export function NotFoundPage() {
  const t = useT();
  return (
    <FriendlyPage title={t("We couldn't find that page")} art="documents"
      actions={<Link to="/" className="inline-flex items-center gap-2 rounded-lg bg-brand-600 px-4 py-2 text-sm font-semibold text-white hover:bg-brand-800"><Home className="h-4 w-4" aria-hidden="true" />{t("Go to home")}</Link>}>
      {t("The link may be old, or the page may need a permission you don't have. Use the menu to find what you need.")}
    </FriendlyPage>
  );
}

function CrashPage({ onRetry }: { onRetry: () => void }) {
  const t = useT();
  return (
    <FriendlyPage title={t("This page ran into a problem")}
      actions={<>
        <Button icon={<RotateCcw />} onClick={onRetry}>{t("Try again")}</Button>
        <Button variant="secondary" icon={<RefreshCw />} onClick={() => window.location.reload()}>{t("Reload")}</Button>
        <Link to="/" className="inline-flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-semibold text-link hover:underline">{t("Go to home")}</Link>
      </>}>
      {t("Anything you were typing in a form is kept in this tab. Try again, or reload the page; if it keeps happening, tell your administrator what you were doing.")}
    </FriendlyPage>
  );
}

/** Catches a crash in one page so the rest of the app (menu, top bar) keeps working. Resets when the page changes. */
export class PageErrorBoundary extends Component<{ resetKey: string; children: ReactNode }, { failed: boolean; key: string }> {
  state = { failed: false, key: this.props.resetKey };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  static getDerivedStateFromProps(props: { resetKey: string }, state: { failed: boolean; key: string }) {
    return props.resetKey !== state.key ? { failed: false, key: props.resetKey } : null;
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    // No patient data is sent anywhere: the error stays in this browser's console for support.
    console.error("Page error", error, info.componentStack);
  }

  render() {
    return this.state.failed ? <CrashPage onRetry={() => this.setState({ failed: false })} /> : this.props.children;
  }
}

/**
 * When the sign-in ends while someone is working (the server answers 401), say so plainly and offer to sign in again,
 * returning to the same page. Typed work is kept in the tab (see drafts.ts), so nothing is lost.
 */
export function SessionExpiredDialog() {
  const t = useT();
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const show = () => setOpen(true);
    window.addEventListener(SESSION_EXPIRED_EVENT, show);
    return () => window.removeEventListener(SESSION_EXPIRED_EVENT, show);
  }, []);
  useEffect(() => {
    const d = ref.current;
    if (!open || !d || d.open) return;
    if (typeof d.showModal === "function") d.showModal();
    else d.setAttribute("open", "");
  }, [open]);
  if (!open) return null;
  return (
    <dialog ref={ref} aria-labelledby="session-expired-title" className="m-auto w-full max-w-md rounded-2xl border border-border bg-surface-raised p-6 text-text shadow-2xl backdrop:bg-black/50"
      onCancel={(e) => e.preventDefault()}>
      <Illustration name="welcome" className="mx-auto h-28 w-40" />
      <h2 id="session-expired-title" className="mt-4 text-center text-xl font-semibold">{t("Your sign-in has ended")}</h2>
      <p className="mt-2 text-center text-sm text-text-muted">{t("For safety, HealthOS signs you out after a while. Sign in again to carry on; what you typed in forms is kept in this tab.")}</p>
      <a href={loginUrl(window.location.pathname + window.location.search)}
        className="mt-6 flex items-center justify-center gap-2 rounded-lg bg-brand-600 px-4 py-2.5 text-sm font-semibold text-white hover:bg-brand-800">
        <LogIn className="h-4 w-4" aria-hidden="true" />{t("Sign in again")}
      </a>
    </dialog>
  );
}

/** "Draft restored" note shown above a form that picked up kept work. */
export function DraftRestored({ onDiscard }: { onDiscard: () => void }) {
  const t = useT();
  return (
    <p role="status" className="flex flex-wrap items-center gap-2 rounded-lg bg-brand-50 px-3 py-2 text-sm text-text">
      <RotateCcw className="h-4 w-4 text-link" aria-hidden="true" />
      {t("We kept what you typed before. Review it and save.")}
      <button type="button" className="ml-auto font-medium text-link hover:underline" onClick={onDiscard}>{t("Discard")}</button>
    </p>
  );
}
