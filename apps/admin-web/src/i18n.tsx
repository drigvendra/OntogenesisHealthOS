// UI translation. The English text is the key (so untranslated text still reads correctly); each extra language is a
// dictionary from that text to its translation. Placeholders are written {name} and filled from the vars argument.
// The chosen language is a per-browser preference; dates and numbers follow it.
import { useSyncExternalStore } from "react";
import { hi } from "./i18n.hi";

export type Language = "en" | "hi";
export const LANGUAGES: { code: Language; label: string; locale: string }[] = [
  { code: "en", label: "English", locale: "en-IN" },
  { code: "hi", label: "हिन्दी", locale: "hi-IN" },
];

const dictionaries: Record<Language, Record<string, string>> = { en: {}, hi };
const STORAGE_KEY = "hos-language";
const listeners = new Set<() => void>();

function initial(): Language {
  try {
    const stored = localStorage.getItem(STORAGE_KEY);
    if (stored === "hi" || stored === "en") return stored;
  } catch { /* storage unavailable */ }
  return "en";
}

let current: Language = initial();
applyDocumentLanguage(current);

function applyDocumentLanguage(language: Language) {
  if (typeof document !== "undefined") document.documentElement.lang = language;
}

export function getLanguage(): Language {
  return current;
}

export function setLanguage(language: Language) {
  current = language;
  try { localStorage.setItem(STORAGE_KEY, language); } catch { /* storage unavailable */ }
  applyDocumentLanguage(language);
  listeners.forEach((l) => l());
}

/** The BCP 47 locale for dates and numbers in the chosen language. */
export function currentLocale(): string {
  return LANGUAGES.find((l) => l.code === current)?.locale ?? "en-IN";
}

/** Translates English UI text into the chosen language (falls back to English), filling {placeholders}. */
export function translate(text: string, vars?: Record<string, string | number>, language: Language = current): string {
  const template = dictionaries[language][text] ?? text;
  return vars ? template.replace(/\{(\w+)\}/g, (m, k: string) => (k in vars ? String(vars[k]) : m)) : template;
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** Re-renders the component when the language changes; returns the translate function. */
export function useT() {
  const language = useSyncExternalStore(subscribe, getLanguage, getLanguage);
  return (text: string, vars?: Record<string, string | number>) => translate(text, vars, language);
}

export function useLanguage(): [Language, (l: Language) => void] {
  return [useSyncExternalStore(subscribe, getLanguage, getLanguage), setLanguage];
}

export function LanguageSwitcher() {
  const [language, set] = useLanguage();
  const t = useT();
  return (
    <label className="flex items-center gap-1 text-sm text-text-muted">
      <span className="sr-only">{t("Language")}</span>
      <select value={language} onChange={(e) => set(e.target.value as Language)}
        className="rounded-lg border border-border bg-surface-raised px-2 py-1 text-sm text-text">
        {LANGUAGES.map((l) => <option key={l.code} value={l.code} lang={l.code}>{l.label}</option>)}
      </select>
    </label>
  );
}
