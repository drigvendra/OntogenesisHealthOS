// "Never lose work": forms keep what was typed in this browser tab until it is saved.
//
// Drafts live in sessionStorage, not localStorage, on purpose: they survive a reload, a crash of the page and a re-sign-in
// in the same tab, but disappear when the tab is closed, so clinical text is not left behind on a shared front-desk
// computer. Signing out clears them too.
import { useCallback, useEffect, useRef, useState } from "react";

const PREFIX = "healthos.draft:";

interface Stored<T> { base: string; value: T }

function read<T>(key: string): Stored<T> | null {
  try {
    const raw = window.sessionStorage.getItem(PREFIX + key);
    return raw ? (JSON.parse(raw) as Stored<T>) : null;
  } catch {
    return null;
  }
}

function write<T>(key: string, stored: Stored<T> | null) {
  try {
    if (stored) window.sessionStorage.setItem(PREFIX + key, JSON.stringify(stored));
    else window.sessionStorage.removeItem(PREFIX + key);
  } catch {
    // Storage full or blocked: the form still works, it just isn't kept.
  }
}

/** Removes every kept draft (on sign-out). */
export function clearAllDrafts() {
  try {
    for (let i = window.sessionStorage.length - 1; i >= 0; i--) {
      const k = window.sessionStorage.key(i);
      if (k?.startsWith(PREFIX)) window.sessionStorage.removeItem(k);
    }
  } catch {
    // ignore
  }
}

/**
 * Form state that is kept in this tab until saved. `initial` is what the server has now; a kept draft is only restored when
 * it was started from that same server version, so an older draft never overwrites newer saved work.
 */
export function useDraft<T>(key: string, initial: T) {
  const base = JSON.stringify(initial);
  const [state, setState] = useState<{ value: T; restored: boolean }>(() => {
    const kept = read<T>(key);
    return kept && kept.base === base && JSON.stringify(kept.value) !== base ? { value: kept.value, restored: true } : { value: initial, restored: false };
  });
  const baseRef = useRef(base);

  // The server copy changed (saved here or elsewhere): start again from it.
  useEffect(() => {
    if (baseRef.current === base) return;
    baseRef.current = base;
    write(key, null);
    setState({ value: JSON.parse(base) as T, restored: false });
  }, [key, base]);

  const set = useCallback((value: T) => {
    setState((s) => ({ ...s, value }));
    write(key, JSON.stringify(value) === baseRef.current ? null : { base: baseRef.current, value });
  }, [key]);

  const discard = useCallback(() => {
    write(key, null);
    setState({ value: JSON.parse(baseRef.current) as T, restored: false });
  }, [key]);

  /** Call after a successful save. */
  const saved = useCallback(() => write(key, null), [key]);

  const dirty = JSON.stringify(state.value) !== base;
  useUnsavedChangesWarning(dirty);
  return { value: state.value, set, dirty, restored: state.restored && dirty, discard, saved };
}

/** Asks before the tab is closed or reloaded while there are unsaved changes. */
export function useUnsavedChangesWarning(dirty: boolean) {
  useEffect(() => {
    if (!dirty) return;
    const handler = (e: BeforeUnloadEvent) => {
      e.preventDefault();
      e.returnValue = "";
    };
    window.addEventListener("beforeunload", handler);
    return () => window.removeEventListener("beforeunload", handler);
  }, [dirty]);
}
