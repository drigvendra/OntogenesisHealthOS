import { afterEach, describe, expect, it } from "vitest";
import { hi } from "./i18n.hi";
import { getLanguage, setLanguage, translate } from "./i18n";

const sources = import.meta.glob(["./**/*.tsx", "!./**/*.test.tsx"], { query: "?raw", import: "default", eager: true }) as Record<string, string>;

afterEach(() => setLanguage("en"));

describe("Translations", () => {
  it("has a Hindi entry for every string the UI translates", () => {
    const used = new Set<string>();
    for (const text of Object.values(sources)) {
      for (const m of text.matchAll(/\bt\("((?:[^"\\]|\\.)*)"/g)) used.add(JSON.parse(`"${m[1]}"`) as string);
    }
    expect(used.size).toBeGreaterThan(50);
    expect([...used].filter((k) => !(k in hi))).toEqual([]);
  });

  it("keeps every placeholder of the English text in the Hindi text", () => {
    const placeholders = (s: string) => [...s.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort();
    expect(Object.entries(hi).filter(([en, h]) => placeholders(en).join() !== placeholders(h).join()).map(([en]) => en)).toEqual([]);
  });

  it("falls back to English and fills placeholders", () => {
    setLanguage("hi");
    expect(getLanguage()).toBe("hi");
    expect(document.documentElement.lang).toBe("hi");
    expect(translate("born {date}", { date: "1 Jan 1990" })).toBe("जन्म 1 Jan 1990");
    expect(translate("A sentence nobody translated")).toBe("A sentence nobody translated");
  });
});
