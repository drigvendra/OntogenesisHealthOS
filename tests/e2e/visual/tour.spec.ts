import { mkdirSync, writeFileSync } from "node:fs";
import { expect, test } from "@playwright/test";
import { respond } from "./fixtures";

// Visual tour: every main page at phone, tablet and laptop sizes, light and dark, against a mocked API with synthetic data.
// Screenshots go to tests/e2e/visual-output (not committed); unknown API calls are listed in unmatched.txt.
const OUT = new URL("../visual-output/", import.meta.url);
mkdirSync(OUT, { recursive: true });
const unmatched = new Set<string>();

const pages: [string, string][] = [
  ["home", "/"], ["today", "/clinic"], ["patients", "/clinic/patients"], ["patient", "/clinic/patients/p-1"], ["calendar", "/clinic/calendar"],
  ["billing", "/clinic/billing"], ["reports", "/clinic/reports"], ["recalls", "/clinic/recalls"], ["stock", "/clinic/stock"], ["expenses", "/clinic/expenses"],
  ["practitioners", "/clinic/practitioners"], ["export", "/organization/export"], ["plan-billing", "/organization/billing"], ["structure", "/structure"], ["members", "/members"], ["modules", "/modules"], ["licenses", "/licenses"], ["configuration", "/configuration"], ["audit", "/audit"], ["documents", "/documents"], ["workflows", "/workflows"], ["vitals", "/clinic/general/patients/p-1"], ["certificates", "/clinic/general"], ["rx-templates", "/clinic/prescription-templates"], ["not-found", "/clinic/nothing-here"],
  ["public-booking", "/book/sunrise"], ["public-feedback", "/feedback/sunrise/AbCdEfGhIjKlMnOpQrStUvWx"],
];
// TOUR_PAGES=billing,recalls limits a run to those pages (quicker while working on them).
const only = process.env.TOUR_PAGES?.split(",").map((p) => p.trim()).filter(Boolean);
const toured = only?.length ? pages.filter(([name]) => only.includes(name)) : pages;
const sizes = [["phone", 390, 844], ["tablet", 820, 1180], ["laptop", 1366, 768]] as const;

for (const theme of ["light", "dark"] as const) {
  for (const [size, width, height] of sizes) {
    test(`${theme} ${size}`, async ({ page }) => {
      await page.setViewportSize({ width, height });
      await page.emulateMedia({ colorScheme: theme, reducedMotion: "reduce" });
      await page.addInitScript(() => window.localStorage.setItem("healthos.tour.v1", "done"));
      await page.route("**/api/**", async (route) => {
        const url = new URL(route.request().url());
        const r = respond(url, route.request().method());
        if (!r) unmatched.add(`${route.request().method()} ${url.pathname}`);
        await route.fulfill({ status: r?.status ?? 404, contentType: "application/json", body: r?.body === undefined ? "" : JSON.stringify(r.body) });
      });
      const errors: string[] = [];
      page.on("pageerror", (e) => errors.push(e.message));
      for (const [name, path] of toured) {
        await page.goto(path);
        await page.waitForLoadState("networkidle");
        await page.waitForTimeout(300);
        await page.screenshot({ path: new URL(`${name}-${size}-${theme}.png`, OUT).pathname.replace(/^\/([A-Za-z]:)/, "$1"), fullPage: true });
        // Nothing may stick out sideways on any size.
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
        expect.soft(overflow, `${name} scrolls sideways by ${overflow}px at ${size}`).toBeLessThanOrEqual(1);
        // The error boundary swallows render crashes, so look for its screen too.
        expect.soft(await page.getByText("This page ran into a problem").count(), `${name} crashed at ${size}`).toBe(0);
      }
      expect.soft(errors, "page errors").toEqual([]);
    });
  }
}

test.afterAll(() => {
  writeFileSync(new URL("unmatched.txt", OUT), [...unmatched].sort().join("\n"));
});
