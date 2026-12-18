import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import axe from "axe-core";
import { afterEach, describe, expect, it, vi } from "vitest";
import { ToastProvider } from "@healthos/ui-kit";
import { App } from "./App";
import { setLanguage } from "./i18n";

type Handler = (init?: RequestInit, url?: string) => { status: number; body?: unknown };

/** URL-aware fetch mock: unknown routes return 404 so tests notice unexpected calls. */
/** Every tenant permission, for tests of a clinic administrator (tests of other roles pass their own list). */
const ALL_PERMISSIONS = [
  "core.tenancy.structure.read", "core.tenancy.structure.manage", "core.identity.users.read", "core.identity.users.manage", "core.identity.roles.manage",
  "core.modules.status.read", "core.configuration.settings.read", "core.licensing.entitlements.read", "core.audit.events.read", "core.documents.files.read",
  "core.workflows.instances.read", "clinicos.patients.read", "clinicos.patients.register", "clinicos.appointments.manage", "clinicos.billing.manage",
  "clinicos.notes.write", "clinicos.notes.sign", "clinicos.reports.read", "specialty.dental.chart.read", "specialty.dental.chart.write",
];

function mockApi(input: Record<string, Handler>) {
  const routes: Record<string, Handler> = { "/api/core/identity/me/permissions": () => ({ status: 200, body: ALL_PERMISSIONS }), ...input };
  const fn = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = typeof input === "string" ? input : input.toString();
    const key = Object.keys(routes).find((k) => url === k || url.startsWith(k + "?"));
    const { status, body } = key ? routes[key]!(init, url) : { status: 404 };
    return new Response(body === undefined ? null : JSON.stringify(body), { status });
  });
  vi.stubGlobal("fetch", fn);
  return fn;
}

const user = (overrides: Record<string, unknown> = {}) => ({
  userId: "u-1",
  subjectId: "synthetic-1",
  displayName: "Synthetic Admin",
  email: null,
  authenticationMethods: ["pwd"],
  multiFactorAuthenticated: false,
  activeTenantId: null,
  isPlatformOperator: false,
  ...overrides,
});

const tenant = { id: "t-1", code: "sunrise", name: "Sunrise Clinic", regionCell: "IN-1", status: "active" };

function renderApp() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <ToastProvider>
        <App />
      </ToastProvider>
    </QueryClientProvider>,
  );
}

async function expectNoAxeViolations(container: HTMLElement) {
  const results = await axe.run(container, { rules: { "color-contrast": { enabled: false } } });
  expect(results.violations.map((v) => `${v.id}: ${v.help}`)).toEqual([]);
}

afterEach(() => {
  window.sessionStorage.clear();
  setLanguage("en");
  vi.unstubAllGlobals();
  window.history.pushState({}, "", "/");
});

describe("App", () => {
  it("shows sign-in for anonymous users and links to the BFF login", async () => {
    mockApi({ "/api/core/identity/me": () => ({ status: 401 }) });
    const { container } = renderApp();

    const link = await screen.findByRole("link", { name: "Sign in" });
    expect(link.getAttribute("href")).toMatch(/^\/bff\/login\?returnUrl=/);
    await expectNoAxeViolations(container);
  });

  it("lets a patient rate a visit on the public feedback link and offers the review page to happy patients", async () => {
    const token = "AbCdEfGhIjKlMnOpQrStUvWx";
    const base = `/api/public/clinics/sunrise/feedback/${token}`;
    let sent: unknown = null;
    mockApi({
      [base]: (init) => {
        if (init?.method === "POST") { sent = JSON.parse(String(init.body)); return { status: 200, body: { reviewUrl: "https://example.org/review" } }; }
        return { status: 200, body: { clinicName: "Sunrise Clinic", hasLogo: false, brandColor: null, practitionerName: "Dr. Synthetic", answered: false, expired: false } };
      },
    });
    window.history.pushState({}, "", `/feedback/sunrise/${token}`);
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "How was your visit?" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Send feedback" })).toBeDisabled();
    await expectNoAxeViolations(container);
    fireEvent.click(screen.getByLabelText("5 – Excellent"));
    fireEvent.change(screen.getByLabelText(/Anything you would like to tell us/), { target: { value: "Kind staff" } });
    fireEvent.click(screen.getByRole("button", { name: "Send feedback" }));

    expect(await screen.findByRole("heading", { name: "Thank you!" })).toBeInTheDocument();
    expect(sent).toEqual({ rating: 5, comment: "Kind staff" });
    expect(screen.getByRole("link", { name: /Write a public review/ }).getAttribute("href")).toBe("https://example.org/review");
  });

  it("sends the anti-forgery header on API calls", async () => {
    const fetch = mockApi({ "/api/core/identity/me": () => ({ status: 401 }) });
    renderApp();
    await screen.findByRole("link", { name: "Sign in" });
    expect(new Headers(fetch.mock.calls[0]?.[1]?.headers).get("X-CSRF")).toBe("1");
  });

  it("shows the signed-in user, warns about missing MFA and asks to choose a tenant", async () => {
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user() }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "Welcome, Synthetic Admin" })).toBeInTheDocument();
    expect(screen.getByText("Multi-factor authentication not used")).toBeInTheDocument();
    expect(await screen.findByText("Choose a tenant")).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Organization" })).not.toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("shows tenant navigation only with an active tenant, and platform pages only for operators", async () => {
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1" }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
    });
    renderApp();

    expect(await screen.findByRole("link", { name: "Organization" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Tenants" })).not.toBeInTheDocument();
  });

  it("shows server validation errors next to the field", async () => {
    window.history.pushState({}, "", "/structure");
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/identity/me/permissions": () => ({ status: 200, body: ["core.tenancy.structure.read", "core.tenancy.structure.manage"] }),
      "/api/core/tenancy/structure": () => ({ status: 200, body: { organizations: [], sites: [], departments: [] } }),
      "/api/core/tenancy/organizations": (init) =>
        init?.method === "POST"
          ? { status: 400, body: { title: "Validation failed", errors: { name: ["Name is required (max 200 characters)."] } } }
          : { status: 200, body: [] },
    });
    const { container } = renderApp();

    fireEvent.click((await screen.findAllByRole("button", { name: "Add organization" }))[0]!);
    const field = await screen.findByLabelText("New organization name");
    fireEvent.change(field, { target: { value: "x" } });
    fireEvent.click(screen.getByRole("button", { name: "Add" }));

    await waitFor(() => expect(screen.getByText("Name is required (max 200 characters).")).toBeInTheDocument());
    expect(field).toHaveAttribute("aria-invalid", "true");
    await expectNoAxeViolations(container);
  });

  it("explains permission denials in plain language", async () => {
    window.history.pushState({}, "", "/structure");
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1" }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/identity/me/permissions": () => ({ status: 200, body: ["core.tenancy.structure.read", "core.tenancy.structure.manage"] }),
      "/api/core/tenancy/structure": () => ({ status: 200, body: { organizations: [], sites: [], departments: [] } }),
      "/api/core/tenancy/organizations": (init) => (init?.method === "POST" ? { status: 403 } : { status: 200, body: [] }),
    });
    renderApp();

    fireEvent.click((await screen.findAllByRole("button", { name: "Add organization" }))[0]!);
    fireEvent.change(await screen.findByLabelText("New organization name"), { target: { value: "Org" } });
    fireEvent.click(screen.getByRole("button", { name: "Add" }));
    expect(await screen.findByText(/multi-factor authentication/i, { selector: "p" })).toBeInTheDocument();
  });

  it("offers to enable required modules when a pack needs its parent", async () => {
    window.history.pushState({}, "", "/modules");
    const calls: string[] = [];
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/modules": () => ({ status: 200, body: [
        { id: "clinicos.core", displayName: "ClinicOS", kind: "product", version: "0.1.0", enabled: false, state: "Inactive", reasons: [{ code: "NOT_ENABLED", message: "Not enabled for this tenant." }], licenseFeature: "CLINICOS:core" },
        { id: "specialty.dental", displayName: "Dental pack", kind: "pack", version: "0.1.0", enabled: false, state: "Inactive", reasons: [], licenseFeature: "DENTAL:pack" },
      ] }),
      "/api/core/modules/specialty.dental/enable": (init) => {
        calls.push(String(init?.body));
        return calls.length === 1
          ? { status: 409, body: { title: "Other modules must be enabled first.", reasons: [], required: ["clinicos.core", "specialty.dental"] } }
          : { status: 200, body: [] };
      },
    });
    const { container } = renderApp();

    expect(await screen.findByText("Not enabled for this tenant.")).toBeInTheDocument();
    fireEvent.click(screen.getAllByRole("button", { name: "Enable" })[1]!);
    expect(await screen.findByText(/also enables: clinicos.core/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Enable all" }));
    await waitFor(() => expect(calls[1]).toContain('"includeDependencies":true'));
    await expectNoAxeViolations(container);
  });

  it("shows onboarding preview problems before anything is applied", async () => {
    window.history.pushState({}, "", "/platform/tenants/t-9");
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ isPlatformOperator: true, multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [] }),
      "/api/platform/tenants": () => ({ status: 200, body: [{ ...tenant, id: "t-9" }] }),
      "/api/platform/tenants/t-9/entitlements": () => ({ status: 200, body: [] }),
      "/api/platform/licensing/features": () => ({ status: 200, body: [] }),
      "/api/platform/configuration/profiles": () => ({ status: 200, body: [{ scope: "Country", key: "IN", displayName: "India", note: "" }] }),
      "/api/platform/onboarding/templates": () => ({ status: 200, body: [
        { code: "dental-clinic", displayName: "Dental clinic", description: "Dental.", industry: "clinic", specialty: "dental", modules: ["clinicos.core", "specialty.dental"], roles: ["dentist"], forms: 1, workflows: 1 },
      ] }),
      "/api/platform/tenants/t-9/onboarding/preview": () => ({ status: 200, body: {
        template: "dental-clinic", succeeded: false, problems: ["Module 'specialty.dental' is not installed in this deployment (bundle)."],
        steps: [{ kind: "module", item: "clinicos.core", status: "planned", detail: null }],
      } }),
    });
    renderApp();

    fireEvent.click(await screen.findByRole("button", { name: "Preview" }));
    expect(await screen.findByText(/not installed in this deployment/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply" })).toBeDisabled();
  });

  it("shows an error state when the API is unavailable", async () => {
    mockApi({ "/api/core/identity/me": () => ({ status: 503 }) });
    renderApp();
    expect(await screen.findByRole("alert")).toHaveTextContent("HealthOS is unavailable");
  });
});

describe("Workflows", () => {
  const tenantUser = () => user({ activeTenantId: "t-1", multiFactorAuthenticated: true, authenticationMethods: ["pwd", "otp"] });
  const item = {
    id: "w-1", definitionCode: "sop-approval", definitionVersion: 1, subjectType: "synthetic-sop", subjectId: "SOP-001", state: "in-review",
    stateLabel: "In review", completed: false, stateEnteredAt: "2026-01-01T00:00:00Z", dueAt: "2026-01-04T00:00:00Z", overdue: false,
    createdAt: "2026-01-01T00:00:00Z", createdBy: "u-2",
    history: [{ seq: 1, transitionId: "submit", fromState: "draft", toState: "in-review", actorUserId: "u-2", occurredAt: "2026-01-01T00:00:00Z", comment: null, signatureMeaning: null, signatureSha256: null }],
    available: [{ id: "approve", label: "Approve", to: "approved", requiresESignature: true, requiresDifferentActor: true }],
  };

  it("asks the signer to sign in again when the server requires re-authentication", async () => {
    window.history.pushState({}, "", "/workflows/w-1");
    const fetch = mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: tenantUser() }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/workflows/instances/w-1": () => ({ status: 200, body: item }),
      "/api/core/workflows/instances/w-1/transitions/approve": () => ({ status: 401, body: { title: "Sign in again", code: "REAUTH_REQUIRED" } }),
    });
    const { container } = renderApp();

    fireEvent.click(await screen.findByRole("button", { name: "Approve…" }));
    fireEvent.change(screen.getByLabelText("Meaning of signature"), { target: { value: "Approved as reviewer" } });
    fireEvent.click(screen.getByRole("button", { name: "Sign" }));

    const again = await screen.findByRole("link", { name: "Sign in again" });
    expect(again.getAttribute("href")).toBe("/bff/login?returnUrl=%2Fworkflows%2Fw-1&reauth=true");
    const call = fetch.mock.calls.find((c) => String(c[0]).endsWith("/transitions/approve"));
    expect(JSON.parse(String(call?.[1]?.body))).toMatchObject({ signatureMeaning: "Approved as reviewer" });
    await expectNoAxeViolations(container);
  });

  it("lists documents with their classification", async () => {
    window.history.pushState({}, "", "/documents");
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: tenantUser() }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/documents/": () => ({ status: 200, body: [{ id: "d-1", title: "Synthetic cleaning SOP", classification: "none", currentVersion: 2, createdAt: "2026-01-01T00:00:00Z" }] }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("link", { name: "Synthetic cleaning SOP" })).toBeInTheDocument();
    expect(screen.getByText("v2")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Upload" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });
});

describe("Notifications", () => {
  it("shows the unread count and opens the linked item, marking it read", async () => {
    const tenantUser = user({ activeTenantId: "t-1" });
    let read = false;
    const fetch = mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: tenantUser }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/core/notifications/unread-count": () => ({ status: 200, body: { count: read ? 0 : 1 } }),
      "/api/core/notifications/channels": () => ({ status: 200, body: { inApp: true, email: false } }),
      "/api/core/notifications/": () => ({
        status: 200,
        body: [{ id: "n-1", category: "workflow.action", title: "Change review: an item is In review and may need your action", link: "/workflows/w-1", createdAt: "2026-01-01T00:00:00Z", readAt: read ? "2026-01-01T01:00:00Z" : null }],
      }),
      "/api/core/notifications/n-1/read": () => { read = true; return { status: 204 }; },
      "/api/core/workflows/instances/w-1": () => ({ status: 404 }),
    });
    const { container } = renderApp();

    fireEvent.click(await screen.findByRole("link", { name: "Notifications, 1 unread" }));
    expect(await screen.findByText("Email delivery is not configured")).toBeInTheDocument();
    await expectNoAxeViolations(container);

    fireEvent.click(await screen.findByRole("button", { name: /Change review: an item is In review/ }));
    await waitFor(() => expect(window.location.pathname).toBe("/workflows/w-1"));
    expect(fetch.mock.calls.some((c) => String(c[0]) === "/api/core/notifications/n-1/read" && c[1]?.method === "POST")).toBe(true);
  });
});

describe("AI assistant", () => {
  const citation = { number: 1, documentId: "d-1", documentVersion: 1, title: "Synthetic analyser SOP", excerpt: "The analyser must dry for five minutes.", available: true, superseded: false };
  const base = {
    "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [{ moduleId: "ai.assistant", moduleName: "AI knowledge assistant", kind: "ai", app: "admin-web", path: "/ai", readOnly: false }] }),
    "/api/ai/assistant/usage": () => ({ status: 200, body: { monthStart: "2026-01-01T00:00:00Z", tokensUsed: 120, monthlyBudget: 200000, requests: { answered: 2 }, serviceConfigured: true } }),
    "/api/ai/assistant/drafts/mine": () => ({ status: 200, body: [] }),
  };

  it("labels answers as drafts needing review, with numbered citations", async () => {
    window.history.pushState({}, "", "/ai");
    mockApi({
      ...base,
      "/api/ai/assistant/ask": () => ({
        status: 200,
        body: { mode: "draft", reason: null, sources: [citation], draft: {
          id: "a-1", capability: "ai.knowledge-copilot", promptId: "knowledge.answer", promptVersion: "1", provider: "fake", modelId: "fake-deterministic-1",
          question: "How long must the analyser dry?", output: "The analyser must dry for five minutes. [1]", refused: false, citations: [citation],
          excludedSources: 0, status: "draft", createdAt: "2026-01-01T00:00:00Z", createdBy: "u-1", reviewedAt: null, reviewedBy: null, reviewNote: null } },
      }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("link", { name: "AI assistant" })).toBeInTheDocument();
    fireEvent.change(await screen.findByLabelText("Question"), { target: { value: "How long must the analyser dry?" } });
    fireEvent.click(screen.getByRole("button", { name: "Ask" }));

    expect(await screen.findByText("Draft · needs human review")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Synthetic analyser SOP" }).getAttribute("href")).toBe("/documents/d-1");
    await expectNoAxeViolations(container);
  });

  it("falls back to source passages when the AI service is unavailable", async () => {
    window.history.pushState({}, "", "/ai");
    mockApi({ ...base, "/api/ai/assistant/ask": () => ({ status: 200, body: { mode: "sources-only", reason: "AI_UNAVAILABLE", draft: null, sources: [citation] } }) });
    renderApp();

    fireEvent.change(await screen.findByLabelText("Question"), { target: { value: "analyser drying" } });
    fireEvent.click(screen.getByRole("button", { name: "Ask" }));

    expect(await screen.findByText("The AI service is unavailable")).toBeInTheDocument();
    expect(screen.getByText("The analyser must dry for five minutes.")).toBeInTheDocument();
  });
});

describe("CareOps Quality", () => {
  const caps = (over: Record<string, boolean> = {}) => ({
    readDocuments: true, author: false, approve: false, publish: false, training: true, manageTraining: false,
    reportDeviations: true, manageDeviations: false, reports: false, ...over,
  });
  const base = (capabilities: ReturnType<typeof caps>) => ({
    "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [{ moduleId: "careops.quality", moduleName: "CareOps Quality", kind: "product", app: "admin-web", path: "/quality", readOnly: false }] }),
    "/api/careops/me": () => ({ status: 200, body: capabilities }),
  });
  const doc = {
    id: "d-1", number: "SOP-0001", type: "sop", title: "Synthetic analyser cleaning", ownerUserId: "u-1", ownerName: "Synthetic Author", status: "active",
    reviewIntervalMonths: 24, effectiveRevision: null, effectiveFrom: null, nextReviewDue: null, reviewOverdue: false, latestRevision: 1, latestStatus: "in-review",
    coreDocumentId: null, createdAt: "2026-01-01T00:00:00Z", obsoletedAt: null, obsoleteReason: null,
  };
  const revSummary = {
    id: "r-1", revision: 1, title: "Synthetic analyser cleaning", status: "in-review", effectiveness: null, changeSummary: "First issue", createdAt: "2026-01-01T00:00:00Z",
    createdBy: "u-2", createdByName: "Synthetic Author", approvedAt: null, approvedBy: null, approvedByName: null, publishedAt: null, effectiveFrom: null,
  };

  it("shows quality figures counted by the server and the quality navigation", async () => {
    window.history.pushState({}, "", "/quality");
    mockApi({
      ...base(caps({ reports: true })),
      "/api/careops/reports/summary": () => ({ status: 200, body: {
        generatedAt: "2026-01-01T00:00:00Z",
        documents: { effective: 4, drafting: 1, inReview: 2, awaitingPublication: 0, obsolete: 1, reviewOverdue: 1 },
        training: { assigned: 10, completed: 7, open: 2, overdue: 1, completionRate: 70 },
        deviations: { open: 3, minor: 1, major: 1, critical: 1, openActions: 4, overdueActions: 2, closedLast90Days: 5 },
      } }),
    });
    const { container } = renderApp();

    expect(await screen.findByText("70%")).toBeInTheDocument();
    expect(screen.getByText("7 of 10 acknowledged · 1 overdue")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Controlled documents" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Training matrix (CSV)" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("offers no authoring controls to people who cannot author", async () => {
    window.history.pushState({}, "", "/quality/documents");
    mockApi({ ...base(caps()), "/api/careops/documents": () => ({ status: 200, body: [] }) });
    renderApp();

    expect(await screen.findByText("Nothing has been published for you yet.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Create draft" })).not.toBeInTheDocument();
  });

  it("lets an approver sign a document in review, showing its structured content", async () => {
    window.history.pushState({}, "", "/quality/documents/d-1");
    mockApi({
      ...base(caps({ approve: true })),
      "/api/careops/documents/d-1": () => ({ status: 200, body: { document: doc, revisions: [revSummary] } }),
      "/api/careops/documents/d-1/revisions/1": () => ({ status: 200, body: {
        summary: revSummary, content: "# Purpose\nKeep the analyser clean.\n\n- Wipe with alcohol\n- Let it dry", contentSha256: "a".repeat(64),
        approvalSignatureSha256: null, coreDocumentVersion: null, canEdit: false,
        workflow: { instanceId: "w-1", state: "review", stateLabel: "In review", dueAt: null, overdue: false,
          history: [{ seq: 1, action: "submit", from: "draft", to: "review", actorUserId: "u-2", actorName: "Synthetic Author", occurredAt: "2026-01-01T00:00:00Z", comment: null, signatureMeaning: null, signatureSha256: null }],
          available: [{ id: "approve", label: "Approve", to: "approved", requiresESignature: true }, { id: "send-back", label: "Send back", to: "draft", requiresESignature: false }] },
      } }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "Purpose" })).toBeInTheDocument();
    expect(screen.getByText("Wipe with alcohol").tagName).toBe("LI");
    fireEvent.click(await screen.findByRole("button", { name: "Approve…" }));
    expect(screen.getByRole("group", { name: "Electronic signature" })).toBeInTheDocument();
    expect(screen.getByLabelText("Meaning of signature")).toHaveValue("Approve");
    await expectNoAxeViolations(container);
  });

  it("requires the reader to confirm before acknowledging training", async () => {
    window.history.pushState({}, "", "/quality/training");
    let acknowledged: unknown = null;
    mockApi({
      ...base(caps()),
      "/api/careops/training/mine": () => ({ status: 200, body: [{
        id: "a-1", documentId: "d-1", documentNumber: "SOP-0001", documentTitle: "Synthetic analyser cleaning", revisionId: "r-1", revision: 1, userId: "u-1",
        userName: "Synthetic Admin", assignedAt: "2026-01-01T00:00:00Z", dueAt: "2026-01-15T00:00:00Z", acknowledgedAt: null, acknowledgementSha256: null, status: "open",
      }] }),
      "/api/careops/documents/d-1/revisions/1": () => ({ status: 200, body: {
        summary: { ...revSummary, status: "published", effectiveness: "effective" }, content: "Keep the analyser clean.", contentSha256: "a".repeat(64),
        approvalSignatureSha256: "b".repeat(64), coreDocumentVersion: 1, canEdit: false, workflow: null,
      } }),
      "/api/careops/training/a-1/acknowledge": (init) => { acknowledged = JSON.parse(String(init?.body)); return { status: 200, body: {} }; },
    });
    const { container } = renderApp();

    fireEvent.click(await screen.findByRole("button", { name: "Read & acknowledge" }));
    expect(await screen.findByText("Keep the analyser clean.")).toBeInTheDocument();
    const button = screen.getByRole("button", { name: "Acknowledge" });
    expect(button).toBeDisabled();
    fireEvent.click(screen.getByRole("checkbox"));
    expect(button).toBeEnabled();
    await expectNoAxeViolations(container);
    fireEvent.click(button);
    await waitFor(() => expect(acknowledged).toEqual({ statement: "I have read and understood this document" }));
  });
});

describe("ClinicOS", () => {
  const caps = (over: Record<string, boolean> = {}) => ({
    readPatients: true, register: false, manageConsent: false, managePractitioners: false, manageAppointments: false,
    writeNotes: false, signNotes: false, manageFollowUps: false, manageBilling: false, reports: false, ...over,
  });
  const base = (capabilities: ReturnType<typeof caps>, userId = "u-1") => ({
    "/api/core/identity/me": () => ({ status: 200, body: user({ userId, activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [{ moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false }] }),
    "/api/clinicos/me": () => ({ status: 200, body: capabilities }),
  });

  it("shows possible duplicates and asks for a reason before registering again", async () => {
    window.history.pushState({}, "", "/clinic/patients");
    const bodies: unknown[] = [];
    mockApi({
      ...base(caps({ register: true })),
      "/api/clinicos/patients": (init) => {
        bodies.push(JSON.parse(String(init?.body)));
        return { status: 409, body: { title: "This patient may already be registered.", code: "POSSIBLE_DUPLICATE",
          candidates: [{ id: "p-1", mrn: "P-000001", givenName: "Asha", familyName: "Synthetic", dateOfBirth: "1985-04-12", reasons: ["same name and date of birth"] }] } };
      },
    });
    const { container } = renderApp();

    expect(await screen.findByText("Synthetic data only")).toBeInTheDocument();
    fireEvent.click(await screen.findByRole("button", { name: "Register a patient" }));
    fireEvent.change(await screen.findByLabelText("Given name"), { target: { value: "Asha" } });
    fireEvent.change(screen.getByLabelText("Family name"), { target: { value: "Synthetic" } });
    fireEvent.change(screen.getByLabelText("Date of birth"), { target: { value: "1985-04-12" } });
    fireEvent.click(screen.getByRole("button", { name: "Register" }));

    expect(await screen.findByText("This patient may already be registered")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Synthetic, Asha (P-000001)" })).toHaveAttribute("href", "/clinic/patients/p-1");
    expect(screen.getByRole("button", { name: "Register anyway" })).toBeInTheDocument();
    expect(bodies[0]).toMatchObject({ duplicateOverrideReason: null });
    await expectNoAxeViolations(container);
  });

  it("records vital signs, marks readings outside the adult range and issues a certificate", async () => {
    window.history.pushState({}, "", "/clinic/general/patients/p-1");
    const posts: { url: string; body: Record<string, unknown> }[] = [];
    const vitals = {
      id: "v-1", takenAt: "2026-02-01T09:00:00Z", recordedAt: "2026-02-01T09:00:00Z", recordedByName: "Nurse Synthetic", encounterId: null,
      systolic: 150, diastolic: 96, pulse: 78, temperature: 98.6, temperatureUnit: "F", respiratoryRate: 16, spo2: 98, weightKg: 80, heightCm: 170, bmi: 27.7,
      bloodSugarMgDl: 132, sugarTiming: "fasting", note: null, correctsId: null, correctionReason: null, superseded: false, flags: ["bp-high", "sugar-high"],
    };
    const record = { patientId: "p-1", patientName: "Ravi Synthetic", mrn: "P-000001", ageYears: 57, sex: "male", vitals: [vitals], certificates: [], canRecordVitals: true, canSignCertificates: true };
    const capture = (url: string) => (init?: RequestInit) => {
      if (init?.method === "POST") posts.push({ url, body: JSON.parse(String(init.body)) as Record<string, unknown> });
      return { status: 200, body: url.endsWith("/certificates") ? { id: "c-1" } : record };
    };
    mockApi({
      ...base(caps()),
      "/api/specialty/general/patients/p-1/record": () => ({ status: 200, body: record }),
      "/api/specialty/general/patients/p-1/vitals": capture("/vitals"),
      "/api/specialty/general/patients/p-1/certificates": capture("/certificates"),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "Vitals & certificates · Ravi Synthetic" })).toBeInTheDocument();
    const history = screen.getByRole("table", { name: "Vital signs history" });
    expect(within(history).getByText("150/96").closest("span")).toHaveTextContent("outside the usual range");
    expect(within(history).getByText("78").closest("span")).not.toHaveTextContent("outside the usual range");

    fireEvent.change(screen.getByLabelText("BP upper (mmHg)"), { target: { value: "120" } });
    fireEvent.change(screen.getByLabelText("BP lower (mmHg)"), { target: { value: "80" } });
    fireEvent.change(screen.getByLabelText("Weight (kg)"), { target: { value: "79,5" } });
    fireEvent.click(screen.getByRole("button", { name: "Save readings" }));
    await waitFor(() => expect(posts).toHaveLength(1));
    expect(posts[0]!.body).toMatchObject({ systolic: 120, diastolic: 80, weightKg: 79.5, temperature: null, temperatureUnit: null, sugarTiming: null });

    fireEvent.click(screen.getByRole("button", { name: "Issue a certificate" }));
    fireEvent.change(screen.getByLabelText("Condition (optional)"), { target: { value: "viral fever" } });
    fireEvent.click(screen.getByRole("button", { name: "Sign certificate" }));
    await waitFor(() => expect(posts).toHaveLength(2));
    expect(posts[1]!.body).toMatchObject({ kind: "sick-leave", condition: "viral fever", purpose: null, body: null, signatureMeaning: "Certified" });
    await expectNoAxeViolations(container);
  });

  it("lists every patient with status, filters with counts and pages through the register", async () => {
    window.history.pushState({}, "", "/clinic/patients");
    const calls: string[] = [];
    const row = (i: number, over: Record<string, unknown> = {}) => ({
      id: `p-${i}`, mrn: `P-00000${i}`, givenName: `Asha${i}`, familyName: "Synthetic", dateOfBirth: "1985-04-12", sex: "female", phone: "+91 90000 0000" + i,
      registeredAt: "2026-01-01T09:00:00Z", lastVisitAt: "2026-02-01T09:00:00Z", nextAppointmentAt: null, openFollowUps: 0, overdueFollowUps: 0,
      balanceMinor: 0, treatmentConsent: true, activeAllergies: 0, hasPhoto: false, ...over,
    });
    mockApi({
      ...base(caps()),
      "/api/clinicos/preferences": () => ({ status: 200, body: { currency: "INR", paperSize: "A4", estimateValidDays: 30, appointmentMinutes: 15, taxMode: "none" } }),
      "/api/clinicos/patient-register": (_init, url) => {
        calls.push(String(url));
        const page = Number(new URL(String(url), "http://x").searchParams.get("page"));
        return { status: 200, body: { total: 30, page, pageSize: 25,
          counts: { all: 30, due: 1, "follow-ups": 1, upcoming: 0, lapsed: 0, new: 2 },
          items: page === 1
            ? [row(1, { balanceMinor: 150000, overdueFollowUps: 1, openFollowUps: 2, activeAllergies: 1 }), row(2, { treatmentConsent: false, phone: null })]
            : [row(9)] } };
      },
    });
    const { container } = renderApp();

    const table = await screen.findByRole("table", { name: "Patient register" });
    expect(within(table).getByRole("link", { name: /Asha1 Synthetic/ })).toHaveAttribute("href", "/clinic/patients/p-1");
    expect(within(table).getByText("1 overdue · 1 open")).toBeInTheDocument();
    expect(within(table).getByText("No consent")).toBeInTheDocument();
    expect(within(table).getByText("Allergies")).toBeInTheDocument();
    expect(screen.getByText("Showing 1–25 of 30")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Balance due/ })).toHaveTextContent("1");
    expect(screen.queryByRole("button", { name: "Register a patient" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Next" }));
    expect(await within(await screen.findByRole("table", { name: "Patient register" })).findByText(/Asha9/)).toBeInTheDocument();
    expect(window.location.search).toContain("page=2");

    fireEvent.click(screen.getByRole("button", { name: /Balance due/ }));
    await waitFor(() => expect(calls.at(-1)).toContain("filter=due"));
    expect(calls.at(-1)).toContain("page=1");
    await expectNoAxeViolations(container);
  });

  const encounter = (status: "draft" | "signed") => ({
    id: "e-1", patientId: "p-1", patientName: "Asha Synthetic", mrn: "P-000001", appointmentId: null, practitionerId: "pr-1", practitionerName: "Dr Synthetic",
    practitionerUserId: "u-doc", startedAt: "2026-01-01T09:00:00Z", status: "open", closedAt: null, followUps: [], prescriptions: [], allergies: [],
    notes: [{ id: "n-1", version: 1, amendsNoteId: null, amendmentReason: null, subjective: "Sore throat", objective: "Afebrile", assessment: "Viral", plan: "Fluids",
      status, authorUserId: "u-doc", authorName: "Dr Synthetic", updatedAt: "2026-01-01T09:10:00Z", signedAt: status === "signed" ? "2026-01-01T09:15:00Z" : null,
      signedBy: status === "signed" ? "u-doc" : null, signedByName: status === "signed" ? "Dr Synthetic" : null, signatureMeaning: status === "signed" ? "Reviewed" : null,
      contentSha256: null, signatureSha256: status === "signed" ? "c".repeat(64) : null, superseded: false }],
  });

  it("keeps an unsaved note in the tab after a reload and lets the clinician discard it", async () => {
    window.history.pushState({}, "", "/clinic/encounters/e-1");
    const api = () => mockApi({ ...base(caps({ writeNotes: true, signNotes: true }), "u-doc"), "/api/clinicos/encounters/e-1": () => ({ status: 200, body: encounter("draft") }) });
    api();
    const first = renderApp();
    fireEvent.change(await screen.findByLabelText("Subjective"), { target: { value: "Sore throat for three days" } });
    expect(screen.getByText("Unsaved changes · kept in this tab")).toBeInTheDocument();
    first.unmount();

    api();
    renderApp();
    expect(await screen.findByText("We kept what you typed before. Review it and save.")).toBeInTheDocument();
    expect(screen.getByLabelText("Subjective")).toHaveValue("Sore throat for three days");
    fireEvent.click(screen.getByRole("button", { name: "Discard" }));
    expect(screen.getByLabelText("Subjective")).toHaveValue("Sore throat");
  });

  it("asks to sign in again when the session ends mid-work, returning to the same page", async () => {
    window.history.pushState({}, "", "/clinic/encounters/e-1");
    mockApi({ ...base(caps({ writeNotes: true })), "/api/clinicos/encounters/e-1": () => ({ status: 401 }) });
    renderApp();
    expect(await screen.findByRole("heading", { name: "Your sign-in has ended" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Sign in again" }).getAttribute("href")).toBe(`/bff/login?returnUrl=${encodeURIComponent("/clinic/encounters/e-1")}`);
  });

  it("welcomes a first-time visitor with a short tour that is shown only once", async () => {
    window.localStorage.removeItem("healthos.tour.v1");
    mockApi(base(caps()));
    const first = renderApp();
    expect(await screen.findByRole("heading", { name: "Welcome to HealthOS, Synthetic Admin" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Next" }));
    expect(screen.getByRole("heading", { name: "Start from Today" })).toBeInTheDocument();
    for (let i = 0; i < 3; i++) fireEvent.click(screen.getByRole("button", { name: "Next" }));
    fireEvent.click(screen.getByRole("button", { name: "Get started" }));
    expect(screen.queryByRole("heading", { name: "Help is always nearby" })).not.toBeInTheDocument();
    first.unmount();

    mockApi(base(caps()));
    renderApp();
    await screen.findByRole("link", { name: "Organization" });
    expect(screen.queryByRole("heading", { name: /Welcome to HealthOS/ })).not.toBeInTheDocument();
  });

  it("lists keyboard shortcuts on ? and opens pages with g then a letter", async () => {
    window.history.pushState({}, "", "/clinic/no-such-page");
    mockApi({ ...base(caps()), "/api/clinicos/patients": () => ({ status: 200, body: [] }) });
    renderApp();
    await screen.findByRole("heading", { name: "We couldn't find that page" });
    fireEvent.keyDown(window, { key: "?" });
    expect(await screen.findByRole("heading", { name: "Keyboard shortcuts" })).toBeInTheDocument();
    expect(screen.getByText("Go to Patients")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Close" }));

    fireEvent.keyDown(window, { key: "g" });
    fireEvent.keyDown(window, { key: "p" });
    await waitFor(() => expect(window.location.pathname).toBe("/clinic/patients"));
    fireEvent.keyDown(window, { key: "/" });
    expect(document.activeElement).toHaveAttribute("data-shortcut", "patient-search");
  });

  it("lets the owner download all of the clinic's data, explaining what is inside", async () => {
    window.history.pushState({}, "", "/organization/export");
    mockApi({ ...base(caps()), "/api/core/identity/me/permissions": () => ({ status: 200, body: [...ALL_PERMISSIONS, "core.tenancy.data.export"] }) });
    const { container } = renderApp();
    expect(await screen.findByRole("heading", { name: "Export all my data" })).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: "Export all my data" })).toHaveAttribute("aria-current", "page");
    expect(screen.getByText("Contains health information")).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("shows a friendly page for an unknown address", async () => {
    window.history.pushState({}, "", "/clinic/no-such-page");
    mockApi(base(caps()));
    const { container } = renderApp();
    expect(await screen.findByRole("heading", { name: "We couldn't find that page" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("lets only the encounter's practitioner sign the note", async () => {
    window.history.pushState({}, "", "/clinic/encounters/e-1");
    mockApi({ ...base(caps({ writeNotes: true, signNotes: true }), "u-other"), "/api/clinicos/encounters/e-1": () => ({ status: 200, body: encounter("draft") }) });
    renderApp();
    expect(await screen.findByText("Waiting for Dr Synthetic to sign")).toBeInTheDocument();
    expect(screen.queryByRole("group", { name: "Electronic signature" })).not.toBeInTheDocument();
  });

  it("shows the sign panel to the practitioner and signed notes as final", async () => {
    window.history.pushState({}, "", "/clinic/encounters/e-1");
    mockApi({ ...base(caps({ writeNotes: true, signNotes: true }), "u-doc"), "/api/clinicos/encounters/e-1": () => ({ status: 200, body: encounter("draft") }) });
    const { container, unmount } = renderApp();
    expect(await screen.findByRole("group", { name: "Electronic signature" })).toBeInTheDocument();
    expect(screen.getByText("Draft · not signed")).toBeInTheDocument();
    await expectNoAxeViolations(container);
    unmount();

    mockApi({ ...base(caps({ writeNotes: true, signNotes: true }), "u-doc"), "/api/clinicos/encounters/e-1": () => ({ status: 200, body: encounter("signed") }) });
    renderApp();
    expect(await screen.findByText("Signed")).toBeInTheDocument();
    expect(screen.queryByLabelText("Subjective")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Start amendment" })).toBeInTheDocument();
  });

  it("prints a receipt with amounts in the clinic's currency", async () => {
    window.history.pushState({}, "", "/clinic/billing/i-1/receipts/pay-1");
    mockApi({
      ...base(caps({ manageBilling: true })),
      "/api/clinicos/invoices/i-1/payments/pay-1/receipt": () => ({ status: 200, body: {
        paymentId: "pay-1", receiptNumber: "RCT-000001", invoiceNumber: "INV-000001", patientName: "Asha Synthetic", mrn: "P-000001", currency: "INR",
        amountMinor: 50000, method: "upi", reference: null, receivedAt: "2026-01-01T10:00:00Z", receivedByName: "Front Desk", invoiceTotalMinor: 75000,
        balanceAfterMinor: 25000, lines: [{ id: "l-1", description: "Consultation", quantity: 1, unitPriceMinor: 75000, amountMinor: 75000 }],
      } }),
    });
    const { container } = renderApp();
    expect(await screen.findByText("RCT-000001")).toBeInTheDocument();
    expect(screen.getByText(new Intl.NumberFormat(undefined, { style: "currency", currency: "INR" }).format(500))).toBeInTheDocument();
    expect(screen.getByText("Synthetic data — not a valid receipt.")).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });
});

describe("money input", () => {
  it("converts typed amounts to minor units and rejects anything else", async () => {
    const { toMinor } = await import("./pages/Clinic");
    expect(toMinor("120.5")).toBe(12050);
    expect(toMinor("120,05")).toBe(12005);
    expect(toMinor("7")).toBe(700);
    expect(toMinor("-1")).toBeNull();
    expect(toMinor("1.234")).toBeNull();
  });
});

describe("Specialty packs", () => {
  const base = (moduleId: string) => ({
    "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [
      { moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false },
      { moduleId, moduleName: moduleId, kind: "pack", app: "admin-web", path: "/clinic/x", readOnly: false },
    ] }),
    "/api/clinicos/me": () => ({ status: 200, body: {} }),
  });

  it("shows the odontogram with recorded conditions and records a finding for the selected tooth", async () => {
    window.history.pushState({}, "", "/clinic/dental/patients/p-1");
    let sent: unknown = null;
    const chart = {
      patientId: "p-1", patientName: "Ravi Synthetic", mrn: "P-000001", teeth: [{ tooth: 36, condition: "caries", surfaces: "O", recordedAt: "2026-01-01T00:00:00Z" }],
      findings: [], plan: [], recalls: [], form: { source: "published", version: 1, conditions: ["caries", "fracture", "other"], surfaces: ["mesial", "occlusal"], hasRecall: true },
    };
    mockApi({
      ...base("specialty.dental"),
      "/api/specialty/dental/patients/p-1/chart": () => ({ status: 200, body: chart }),
      "/api/specialty/dental/patients/p-1/findings": (init) => { sent = JSON.parse(String(init?.body)); return { status: 200, body: chart }; },
      "/api/specialty/dental/patients/p-1/perio": () => ({ status: 200, body: [] }),
      "/api/specialty/dental/patients/p-1/lab-orders": () => ({ status: 200, body: [] }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("button", { name: "Tooth 36: caries (O)" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Dental recalls" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Record" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Tooth 46" }));
    fireEvent.click(screen.getByLabelText("occlusal"));
    fireEvent.click(screen.getByRole("button", { name: "Record" }));
    await waitFor(() => expect(sent).toEqual({ values: { tooth: 46, finding: "caries", surface: ["occlusal"] } }));
    await expectNoAxeViolations(container);
  });

  it("records a periodontal chart for the teeth filled in and shows the latest with its counts", async () => {
    window.history.pushState({}, "", "/clinic/dental/patients/p-1");
    let sent: { teeth: unknown[] } | null = null;
    const site = (depth: number | null, bleeding = false) => ({ depth, recession: 0, bleeding });
    const exam = { id: "pe-1", recordedAt: "2026-01-01T00:00:00Z", recordedByName: "Dr Synthetic", note: null, correctsExamId: null, correctionReason: null, superseded: false,
      teeth: [{ tooth: 16, missing: false, sites: [site(6, true), site(3), site(4), site(3), site(2), site(3)], mobility: 1, furcation: 1 }, { tooth: 18, missing: true, sites: [], mobility: null, furcation: null }],
      summary: { teethPresent: 1, sitesMeasured: 6, bleedingSites: 1, bleedingPercent: 16.7, sitesDepth4To5: 1, sitesDepth6Plus: 1, meanDepth: 3.5 } };
    mockApi({
      ...base("specialty.dental"),
      "/api/specialty/dental/patients/p-1/chart": () => ({ status: 200, body: {
        patientId: "p-1", patientName: "Ravi Synthetic", mrn: "P-000001", teeth: [], findings: [], plan: [], recalls: [], images: [], canWrite: true,
        form: { source: "published", version: 1, conditions: ["caries"], surfaces: ["occlusal"], hasRecall: false } } }),
      "/api/specialty/dental/patients/p-1/perio": (init) => {
        if (init?.method === "POST") { sent = JSON.parse(String(init.body)); }
        return { status: 200, body: [exam] };
      },
      "/api/specialty/dental/patients/p-1/lab-orders": () => ({ status: 200, body: [] }),
    });
    const { container } = renderApp();

    expect(await screen.findByText("Bleeding 16.7%")).toBeInTheDocument();
    expect(screen.getByText("1 sites ≥ 6 mm")).toBeInTheDocument();
    expect(screen.getByRole("table", { name: "Upper teeth" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "New periodontal chart" }));
    const form = screen.getByRole("form", { name: "New periodontal chart" });
    expect(within(form).getByRole("button", { name: "Save periodontal chart" })).toBeDisabled();
    fireEvent.change(within(form).getByLabelText("Tooth 16 DB depth"), { target: { value: "5" } });
    fireEvent.click(within(form).getByLabelText("Tooth 16 DB bleeding"));
    fireEvent.click(within(form).getByLabelText("Tooth 17 missing"));
    expect(within(form).getByText("2 teeth charted. Only teeth you fill in are saved.")).toBeInTheDocument();
    fireEvent.click(within(form).getByRole("button", { name: "Save periodontal chart" }));
    await waitFor(() => expect(sent).not.toBeNull());
    expect(sent!.teeth).toEqual([
      { tooth: 16, missing: false, mobility: null, furcation: null, sites: [
        { depth: 5, recession: null, bleeding: true }, { depth: null, recession: null, bleeding: false }, { depth: null, recession: null, bleeding: false },
        { depth: null, recession: null, bleeding: false }, { depth: null, recession: null, bleeding: false }, { depth: null, recession: null, bleeding: false }] },
      { tooth: 17, missing: true, sites: [], mobility: null, furcation: null },
    ]);
    await expectNoAxeViolations(container);
  });

  it("orders lab work and moves it to the lab", async () => {
    window.history.pushState({}, "", "/clinic/dental/patients/p-1");
    const calls: { url: string; body: unknown }[] = [];
    const order = { id: "lo-1", number: "LAB-000001", patientId: "p-1", patientName: null, mrn: null, treatmentItemId: null, labName: "Synthetic Dental Lab", workType: "Crown", teeth: [46],
      shade: "A2", material: "Zirconia", instructions: null, dueOn: "2026-02-01", overdue: false, status: "ordered", createdAt: "2026-01-01T00:00:00Z", createdByName: "Dr Synthetic",
      sentAt: null, receivedAt: null, fittedAt: null, cancelledAt: null, cancelReason: null, actions: ["send", "cancel"] };
    const record = (body: unknown) => (init?: RequestInit) => { if (init?.method === "POST") { calls.push({ url: "", body: JSON.parse(String(init.body)) }); } return { status: 200, body }; };
    mockApi({
      ...base("specialty.dental"),
      "/api/specialty/dental/patients/p-1/chart": () => ({ status: 200, body: {
        patientId: "p-1", patientName: "Ravi Synthetic", mrn: "P-000001", teeth: [], findings: [], recalls: [], images: [], canWrite: true,
        plan: [{ id: "pi-1", tooth: 46, surfaces: "", procedure: "Zirconia crown", note: null, stage: "accepted", stageLabel: "Accepted", finished: false, available: [], createdAt: "2026-01-01T00:00:00Z" }],
        form: { source: "published", version: 1, conditions: ["caries"], surfaces: ["occlusal"], hasRecall: false } } }),
      "/api/specialty/dental/patients/p-1/perio": () => ({ status: 200, body: [] }),
      "/api/specialty/dental/patients/p-1/lab-orders": record([order]),
      "/api/specialty/dental/patients/p-1/lab-orders/lo-1/send": record({ ...order, status: "sent", actions: ["receive", "cancel"] }),
      "/api/specialty/dental/lab-orders/options": () => ({ status: 200, body: { labs: ["Synthetic Dental Lab"], workTypes: ["Crown", "Bridge"] } }),
    });
    const { container } = renderApp();

    expect(await screen.findByText(/LAB-000001 · Crown · teeth 46/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Mark sent to lab" }));
    await waitFor(() => expect(calls).toHaveLength(1));

    fireEvent.click(screen.getByRole("button", { name: "Order lab work" }));
    const form = await screen.findByRole("form", { name: "Order lab work" });
    fireEvent.change(within(form).getByLabelText("Laboratory"), { target: { value: "Synthetic Dental Lab" } });
    fireEvent.change(within(form).getByLabelText("Teeth (FDI, e.g. 36, 37)"), { target: { value: "46" } });
    fireEvent.change(within(form).getByLabelText("Shade (optional)"), { target: { value: "A2" } });
    fireEvent.change(within(form).getByLabelText("For planned treatment (optional)"), { target: { value: "pi-1" } });
    fireEvent.click(within(form).getByRole("button", { name: "Order lab work" }));
    await waitFor(() => expect(calls).toHaveLength(2));
    expect(calls[1]!.body).toEqual({ labName: "Synthetic Dental Lab", workType: "Crown", teeth: [46], shade: "A2", material: null, instructions: null, dueOn: null, treatmentItemId: "pi-1" });
    await expectNoAxeViolations(container);
  });

  it("shows each eye separately and flags IOP above the reference", async () => {
    window.history.pushState({}, "", "/clinic/vision/patients/p-1");
    mockApi({
      ...base("specialty.vision"),
      "/api/specialty/vision/patients/p-1/record": () => ({ status: 200, body: {
        patientId: "p-1", patientName: "Ravi Synthetic", mrn: "P-000001", iopUpperReference: 21, formSource: "published v1", procedures: [],
        exams: [{ id: "x-1", examinedAt: "2026-01-01T00:00:00Z", examinedByName: "Dr Synthetic", correctsExamId: null, correctionReason: null, superseded: false,
          right: { eye: "right", visualAcuity: "6/9", iopMmHg: 24, iopAboveReference: true, sphere: -1.25, cylinder: -0.5, axis: 90, add: null, details: {} },
          left: { eye: "left", visualAcuity: "6/6", iopMmHg: 16, iopAboveReference: false, sphere: -1, cylinder: null, axis: null, add: null, details: {} } }],
      } }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("columnheader", { name: "Right eye (OD)" })).toBeInTheDocument();
    expect(screen.getByRole("columnheader", { name: "Left eye (OS)" })).toBeInTheDocument();
    expect(screen.getAllByText("above 21")).toHaveLength(1);
    expect(screen.getByText((_, el) => el?.tagName === "DIV" && el.textContent === "Rx -1.25 / -0.50 × 90°")).toBeInTheDocument();
    expect(screen.getByRole("group", { name: "Right eye (OD)" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("writes a spectacle prescription from an examination and asks to sign in again when the sign-in is too old", async () => {
    window.history.pushState({}, "", "/clinic/vision/patients/p-1");
    const sent: unknown[] = [];
    const exam = { id: "x-1", examinedAt: "2026-01-01T00:00:00Z", examinedByName: "Dr Synthetic", correctsExamId: null, correctionReason: null, superseded: false,
      right: { eye: "right", visualAcuity: "6/9", iopMmHg: 16, iopAboveReference: false, sphere: -1.25, cylinder: -0.5, axis: 90, add: null, details: {} },
      left: { eye: "left", visualAcuity: "6/6", iopMmHg: 15, iopAboveReference: false, sphere: -1, cylinder: null, axis: null, add: null, details: {} } };
    const signed = { id: "sp-1", number: "SP-2026-0001", examId: "x-1", lensType: "single-vision", usage: "distance", pupillaryDistanceMm: 63, notes: null,
      right: { sphere: -1.25, cylinder: -0.5, axis: 90, add: null, visualAcuity: "6/9" }, left: { sphere: -1, cylinder: null, axis: null, add: null, visualAcuity: "6/6" },
      validUntil: "2027-01-01", signedAt: "2026-01-01T00:00:00Z", signedByName: "Dr Synthetic", signatureMeaning: "Prescribed", status: "signed", voidReason: null, voidedAt: null };
    mockApi({
      ...base("specialty.vision"),
      "/api/specialty/vision/patients/p-1/record": () => ({ status: 200, body: {
        patientId: "p-1", patientName: "Ravi Synthetic", mrn: "P-000001", iopUpperReference: 21, formSource: "published v1", procedures: [], exams: [exam],
        spectacles: [signed], canPrescribeSpectacles: true,
      } }),
      "/api/specialty/vision/patients/p-1/spectacles": (init) => { sent.push(JSON.parse(String(init?.body))); return { status: 401, body: { title: "Signing requires you to sign in again.", code: "REAUTH_REQUIRED" } }; },
    });
    const { container } = renderApp();

    expect(await screen.findByRole("table", { name: "Lens powers for SP-2026-0001" })).toBeInTheDocument();
    expect(screen.getByText(/SP-2026-0001 · Single vision, Distance/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Download PDF" })).toBeInTheDocument();
    const form = screen.getByRole("group", { name: "Write a spectacle prescription" });
    fireEvent.change(within(form).getByLabelText("Lens type"), { target: { value: "progressive" } });
    expect(within(form).getByText("Near addition missing")).toBeInTheDocument();
    expect(within(form).getByRole("button", { name: "Sign prescription" })).toBeDisabled();
    fireEvent.change(within(form).getByLabelText("Lens type"), { target: { value: "single-vision" } });
    fireEvent.change(within(form).getByLabelText("Pupillary distance (mm, optional)"), { target: { value: "63" } });
    fireEvent.click(within(form).getByRole("button", { name: "Sign prescription" }));

    expect(await within(form).findByText("Sign in again to sign")).toBeInTheDocument();
    expect(sent).toEqual([{ examId: "x-1", lensType: "single-vision", usage: "distance", pupillaryDistanceMm: 63, notes: null, signatureMeaning: "Prescribed" }]);

    // Contact lenses: powers start from the examination and are the prescriber's to change; base curve and diameter are added.
    fireEvent.change(within(form).getByLabelText("Prescription for"), { target: { value: "contact-lenses" } });
    const right = within(form).getByRole("group", { name: "Right eye (OD)" });
    expect(within(right).getByLabelText("Sphere (D)")).toHaveValue("-1.25");
    fireEvent.change(within(right).getByLabelText("Sphere (D)"), { target: { value: "-1.00" } });
    fireEvent.change(within(form).getByLabelText("Replacement"), { target: { value: "daily" } });
    fireEvent.click(within(form).getByRole("button", { name: "Sign prescription" }));
    await waitFor(() => expect(sent).toHaveLength(2));
    expect(sent[1]).toEqual({
      kind: "contact-lenses", examId: "x-1", lensType: "soft", usage: "daily-wear", replacement: "daily", lensBrand: null,
      right: { sphere: -1, cylinder: -0.5, axis: 90, add: null, baseCurve: 8.6, diameter: 14.2 },
      left: { sphere: -1, cylinder: null, axis: null, add: null, baseCurve: 8.6, diameter: 14.2 },
      notes: null, signatureMeaning: "Prescribed",
    });
    await expectNoAxeViolations(container);
  });
});

describe("Branding & documents", () => {
  it("validates the profile on the server and previews the letterhead live", async () => {
    window.history.pushState({}, "", "/organization/branding");
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/core/tenancy/profile": (init) => init?.method === "PUT"
        ? { status: 400, body: { title: "One or more validation errors occurred.", errors: { taxId: ["A GSTIN has 15 characters, e.g. 27AAAAA0000A1Z5."] } } }
        : { status: 200, body: { displayName: "Sunrise Clinic", legalName: null, addressLine1: null, addressLine2: null, city: null, state: null, postalCode: null,
            countryCode: "IN", phone: null, email: null, website: null, taxId: null, taxIdLabel: "GSTIN", registrationNumber: null, brandColor: null,
            documentFooter: null, timeZone: "Asia/Kolkata", hasLogo: false, saved: false, updatedAt: null } },
    });
    const { container } = renderApp();

    expect(await screen.findByText("Not saved yet")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Name on documents"), { target: { value: "Synthetic Smile Dental" } });
    expect(screen.getByLabelText("Letterhead preview")).toHaveTextContent("Synthetic Smile Dental");
    expect(screen.getByLabelText("State / union territory")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("GSTIN (optional)"), { target: { value: "12345" } });
    fireEvent.click(screen.getByRole("button", { name: "Save profile" }));
    expect(await screen.findByText("A GSTIN has 15 characters, e.g. 27AAAAA0000A1Z5.")).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });
});

describe("Prescriptions", () => {
  it("requires the practitioner to confirm the allergy review before signing", async () => {
    window.history.pushState({}, "", "/clinic/encounters/e-1");
    const allergy = { id: "a-1", substance: "Penicillin", reaction: "Rash", severity: "moderate", status: "active", recordedAt: "2026-01-01T00:00:00Z", recordedByName: "Dr Synthetic", errorReason: null };
    let signed: unknown = null;
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ userId: "u-doc", activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true, writeNotes: true, signNotes: true, prescribe: true } }),
      "/api/clinicos/prescription-templates": () => ({ status: 200, body: [] }),
      "/api/clinicos/encounters/e-1/prescription/sign": (init) => { signed = JSON.parse(String(init?.body)); return { status: 200, body: {} }; },
      "/api/clinicos/encounters/e-1": () => ({ status: 200, body: {
        id: "e-1", patientId: "p-1", patientName: "Asha Synthetic", mrn: "P-000001", appointmentId: null, practitionerId: "pr-1", practitionerName: "Dr Synthetic",
        practitionerUserId: "u-doc", startedAt: "2026-01-01T09:00:00Z", status: "open", closedAt: null, notes: [], followUps: [], allergies: [allergy],
        prescriptions: [{ id: "rx-1", number: "RX-000001", encounterId: "e-1", patientId: "p-1", status: "draft", advice: null, updatedAt: "2026-01-01T09:00:00Z",
          items: [{ medicine: "Amoxicillin 500 mg capsule", dose: "1 capsule", frequency: "1-1-1", timing: "After food", duration: "5 days", quantity: "15", instructions: null }],
          signedAt: null, signedByName: null, signatureMeaning: null, allergiesReviewed: false, signatureSha256: null, voidedAt: null, voidReason: null }],
      } }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("list", { name: "Active allergies" })).toHaveTextContent("Penicillin");
    expect(screen.getByLabelText("Medicine 1 with strength")).toHaveValue("Amoxicillin 500 mg capsule");
    const sign = within(screen.getByRole("group", { name: "Sign prescription" })).getByRole("button", { name: "Sign" });
    expect(sign).toBeDisabled();
    fireEvent.click(screen.getByLabelText(/I have reviewed the patient's allergies/));
    expect(sign).toBeEnabled();
    await expectNoAxeViolations(container);
    fireEvent.click(sign);
    await waitFor(() => expect(signed).toEqual({ signatureMeaning: "Prescribed", allergiesReviewed: true }));
  });
});

describe("Treatment estimates", () => {
  const base = {
    "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [{ moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false }] }),
    "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true, manageBilling: true } }),
    "/api/clinicos/preferences": () => ({ status: 200, body: { currency: "INR", paperSize: "A4", estimateValidDays: 30, appointmentMinutes: 15 } }),
    "/api/clinicos/price-list": () => ({ status: 200, body: [{ id: "pi-1", code: "REST-COMP", name: "Composite filling", category: "Restorative", priceMinor: 150000, active: true }] }),
  };
  const draft = {
    id: "es-1", number: "EST-000001", patientId: "p-1", patientName: "Asha Synthetic", mrn: "P-000001", encounterId: null, currency: "INR", status: "draft", expired: false,
    validUntil: "2026-02-01", notes: null, totalMinor: 0, createdAt: "2026-01-01T00:00:00Z", issuedAt: null, decidedAt: null, decidedByName: null, decisionMethod: null,
    decisionNote: null, invoiceId: null, invoiceNumber: null, lines: [],
  };

  it("fills a line from the price list and totals it live", async () => {
    window.history.pushState({}, "", "/clinic/estimates/es-1");
    mockApi({ ...base, "/api/clinicos/estimates/es-1": () => ({ status: 200, body: draft }) });
    const { container } = renderApp();

    const select = await screen.findByLabelText("Treatment 1");
    await screen.findByRole("option", { name: "Composite filling" });
    fireEvent.change(select, { target: { value: "pi-1" } });
    fireEvent.change(screen.getByLabelText("Qty"), { target: { value: "2" } });
    expect(screen.getByLabelText("Description")).toHaveValue("Composite filling");
    expect(screen.getByText(`Estimated total ${new Intl.NumberFormat(undefined, { style: "currency", currency: "INR" }).format(3000)}`)).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("records the patient's decision on an issued estimate", async () => {
    window.history.pushState({}, "", "/clinic/estimates/es-1");
    let decided: unknown = null;
    mockApi({
      ...base,
      "/api/clinicos/estimates/es-1": () => ({ status: 200, body: { ...draft, status: "issued", issuedAt: "2026-01-01T00:00:00Z", totalMinor: 150000,
        lines: [{ id: "l-1", priceItemId: "pi-1", description: "Composite filling", tooth: 46, quantity: 1, unitPriceMinor: 150000, amountMinor: 150000 }] } }),
      "/api/clinicos/estimates/es-1/decision": (init) => { decided = JSON.parse(String(init?.body)); return { status: 200, body: draft }; },
    });
    renderApp();

    expect(await screen.findByText("Awaiting decision")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("How"), { target: { value: "phone" } });
    fireEvent.click(screen.getByRole("button", { name: "Patient accepts" }));
    await waitFor(() => expect(decided).toEqual({ accepted: true, method: "phone", note: null }));
  });
});

describe("Billing", () => {
  const base = {
    "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [] }),
    "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true, manageBilling: true, discount: true, reports: true } }),
    "/api/clinicos/price-list": () => ({ status: 200, body: [] }),
  };
  const line = { id: "l-1", description: "Zirconia crown", quantity: 1, unitPriceMinor: 150000, amountMinor: 150000, discountMinor: 10000, discountReason: "Loyalty",
    taxRateBp: 1800, taxMinor: 25200, sacCode: "999312", taxableMinor: 140000, totalMinor: 165200, creditedTaxableMinor: 0 };
  const invoice = { id: "i-1", number: "INV-000001", patientId: "p-1", patientName: "Asha Synthetic", mrn: "P-000001", encounterId: null, currency: "INR", status: "issued",
    totalMinor: 165200, paidMinor: 0, balanceMinor: 165200, createdAt: "2026-01-01T00:00:00Z", issuedAt: "2026-01-01T00:00:00Z", voidedAt: null, voidReason: null,
    lines: [line], payments: [], taxMode: "gst", interState: false, grossMinor: 150000, discountMinor: 10000, taxableMinor: 140000, taxMinor: 25200,
    creditedMinor: 0, refundedMinor: 0, creditNotes: [] };
  const inr = (minor: number) => new Intl.NumberFormat(undefined, { style: "currency", currency: "INR" }).format(minor / 100);

  it("shows a GST tax invoice with CGST and SGST halves and offers a credit note", async () => {
    window.history.pushState({}, "", "/clinic/billing/i-1");
    mockApi({ ...base, "/api/clinicos/invoices/i-1": () => ({ status: 200, body: invoice }) });
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "Tax invoice INV-000001" })).toBeInTheDocument();
    expect(screen.getByText("CGST").nextSibling).toHaveTextContent(inr(12600));
    expect(screen.getByText("SGST").nextSibling).toHaveTextContent(inr(12600));
    expect(screen.getByText("Discount: Loyalty")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Issue a credit note…" }));
    expect(screen.getByLabelText(`Zirconia crown (up to ${inr(140000)} before GST)`)).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("shows a UPI QR for the balance and shares the invoice on WhatsApp", async () => {
    window.history.pushState({}, "", "/clinic/billing/i-1");
    const tab = { opener: {} as unknown, location: { href: "about:blank" }, close: vi.fn() };
    const open = vi.spyOn(window, "open").mockReturnValue(tab as unknown as Window);
    let shared: unknown = null;
    mockApi({
      ...base,
      "/api/clinicos/invoices/i-1": () => ({ status: 200, body: invoice }),
      "/api/clinicos/invoices/i-1/upi": () => ({ status: 200, body: {
        link: "upi://pay?pa=synthetic%40okaxis&am=1652.00", qrPngBase64: "iVBORw0KGgo=", amountMinor: 165200, currency: "INR", payeeUpiId: "synthetic@okaxis", payeeName: "Synthetic Dental", note: "INV-000001",
      } }),
      "/api/clinicos/patients/p-1/share/whatsapp": (init) => {
        shared = JSON.parse(String(init?.body));
        return { status: 200, body: { channel: "whatsapp", url: "https://wa.me/919876543210?text=Hello", text: "Hello", phoneMasked: "••••••••3210" } };
      },
    });
    const { container } = renderApp();

    expect(await screen.findByRole("img", { name: "UPI QR code for 1652.00" })).toBeInTheDocument();
    expect(screen.getByText(/synthetic@okaxis · INV-000001/)).toBeInTheDocument();
    await expectNoAxeViolations(container);
    fireEvent.click(screen.getByRole("button", { name: "WhatsApp" }));
    await waitFor(() => expect(tab.location.href).toBe("https://wa.me/919876543210?text=Hello"));
    expect(shared).toEqual({ kind: "invoice", id: "i-1" });
    expect(tab.opener).toBeNull();
    open.mockRestore();
  });

  it("shows the day close and closes the day with the cash counted", async () => {
    window.history.pushState({}, "", "/clinic/billing");
    let closed: unknown = null;
    const sheet = {
      day: "2026-01-01", currency: "INR", expensesMinor: 320000, cashExpensesMinor: 20000, expectedCashMinor: 80000, closing: null,
      collections: { timeZone: "Asia/Kolkata", receivedMinor: 168000, refundedMinor: 20000, netMinor: 148000, receipts: 2, creditNotes: 1,
        methods: [{ method: "cash", receivedMinor: 100000, refundedMinor: 0, count: 1 }, { method: "upi", receivedMinor: 68000, refundedMinor: 20000, count: 1 }] },
      expenses: [],
    };
    mockApi({
      ...base,
      "/api/clinicos/invoices": () => ({ status: 200, body: [] }),
      "/api/clinicos/day-close": (init) => {
        if (init?.method === "POST") { closed = JSON.parse(String(init.body)); return { status: 200, body: sheet }; }
        return { status: 200, body: sheet };
      },
    });
    const { container } = renderApp();

    expect(await screen.findByText(inr(148000))).toBeInTheDocument();
    expect(screen.getByText(inr(80000))).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Download CSV" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
    fireEvent.change(screen.getByLabelText("Cash counted"), { target: { value: "790" } });
    expect(await screen.findByText(`Difference: −${inr(1000).replace("-", "")}`.replace("−", "-"))).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Note on the difference (required)"), { target: { value: "Change given short" } });
    fireEvent.click(screen.getByRole("button", { name: "Close the day" }));
    await waitFor(() => expect(closed).toEqual({ day: "2026-01-01", countedCashMinor: 79000, note: "Change given short" }));
  });
});

describe("Patient reminders", () => {
  it("says plainly that nothing is sent without a provider and previews template wording", async () => {
    window.history.pushState({}, "", "/clinic/messages");
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/clinicos/me": () => ({ status: 200, body: { manageMessages: true } }),
      "/api/clinicos/messages/status": () => ({ status: 200, body: { enabled: true, channel: "sms", language: "en", provider: "development-outbox", providerConfigured: false, appointmentHoursBefore: 24, recallDaysBefore: 3 } }),
      "/api/clinicos/messages": () => ({ status: 200, body: [{ id: "m-1", patientId: "p-1", patientName: "Meera Synthetic", kind: "appointment-reminder", subjectId: "a-1",
        scheduledFor: "2026-01-01T00:00:00Z", eventAt: "2026-01-02T05:00:00Z", status: "not-sent", statusReason: "No messaging provider is configured; the message was not sent.",
        channel: "sms", recipient: "••••••••1311", body: "Hello Meera, this is a reminder…", provider: "development-outbox", attempts: 1, createdAt: "2026-01-01T00:00:00Z", processedAt: "2026-01-01T00:00:00Z" }] }),
      "/api/clinicos/message-templates": () => ({ status: 200, body: [
        { kind: "appointment-reminder", language: "en", body: "Hello {firstName}", custom: false, placeholders: ["firstName", "clinicName"] },
        { kind: "appointment-reminder", language: "hi", body: "नमस्ते {firstName}", custom: false, placeholders: ["firstName", "clinicName"] },
      ] }),
      "/api/clinicos/message-templates/preview": () => ({ status: 200, body: "Hello Asha" }),
    });
    const { container } = renderApp();

    expect(await screen.findByText("No messaging provider is configured — reminders are not sent")).toBeInTheDocument();
    expect(await screen.findByText("not sent")).toBeInTheDocument();
    expect(await screen.findByText("Hello Asha")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "{clinicName}" }));
    expect(screen.getByLabelText("Message")).toHaveValue("Hello {firstName}{clinicName}");
    await expectNoAxeViolations(container);
  });
});

describe("Dental images", () => {
  it("opens an X-ray in a viewer with zoom and contrast, and keeps DICOM as a download", async () => {
    window.history.pushState({}, "", "/clinic/dental/patients/p-1");
    vi.stubGlobal("URL", Object.assign(URL, { createObjectURL: () => "blob:synthetic", revokeObjectURL: () => undefined }));
    const image = (id: string, kind: string, viewable: boolean) => ({ id, kind, tooth: 46, takenOn: "2026-01-01", note: null, fileName: `${id}.png`,
      contentType: viewable ? "image/png" : "application/dicom", sizeBytes: 100, viewable, uploadedAt: "2026-01-01T00:00:00Z", uploadedByName: "Dr Synthetic", enteredInError: false, errorReason: null });
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/clinicos/price-list": () => ({ status: 200, body: [] }),
      "/api/specialty/dental/patients/p-1/images/x-1/content": () => ({ status: 200, body: "png" }),
      "/api/specialty/dental/patients/p-1/chart": () => ({ status: 200, body: {
        patientId: "p-1", patientName: "Ravi Synthetic", mrn: "P-000001", teeth: [], findings: [], plan: [], recalls: [],
        form: { source: "published", version: 1, conditions: ["caries"], surfaces: [], hasRecall: false },
        images: [image("x-1", "xray-iopa", true), image("d-1", "xray-cbct", false)],
      } }),
    });
    const { container } = renderApp();

    expect(await screen.findByText("DICOM")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /X-ray: IOPA, tooth 46/ }));
    const dialog = await screen.findByRole("dialog", { name: "X-ray: IOPA viewer" });
    fireEvent.click(within(dialog).getByRole("button", { name: "Zoom in" }));
    expect(within(dialog).getByText("125%")).toBeInTheDocument();
    expect(within(dialog).getByLabelText("Contrast")).toBeInTheDocument();
    await expectNoAxeViolations(container);
    fireEvent.click(within(dialog).getByRole("button", { name: "Close" }));
    fireEvent.click(screen.getByRole("button", { name: /CBCT, tooth 46/ }));
    expect(await screen.findByText("This is a DICOM file. Download it and open it in your imaging software.")).toBeInTheDocument();
  });
});

describe("Patient import", () => {
  it("checks a spreadsheet first and imports only after confirmation", async () => {
    window.history.pushState({}, "", "/clinic/patients/import");
    const row = (line: number, status: string, extra: Record<string, unknown> = {}) => ({ line, givenName: "Asha", familyName: "Example", dateOfBirth: "1985-04-12", sex: "female",
      phone: null, email: null, status, problems: [], duplicates: [], mrn: null, ...extra });
    const calls: string[] = [];
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/clinicos/patients/import": (init) => {
        const commit = (init?.body as FormData).get("commit") === "true";
        calls.push(commit ? "commit" : "preview");
        return commit
          ? { status: 200, body: { committed: true, total: 3, ready: 0, errors: 1, possibleDuplicates: 1, imported: 1, unrecognisedColumns: [], rows: [row(2, "imported", { mrn: "P-000009" }), row(3, "error", { problems: ["date of birth not recognised"] }), row(4, "possible-duplicate", { duplicates: ["P-000001 Asha Example"] })] } }
          : { status: 200, body: { committed: false, total: 3, ready: 1, errors: 1, possibleDuplicates: 1, imported: 0, unrecognisedColumns: ["Blood group"], rows: [row(2, "ready"), row(3, "error", { problems: ["date of birth not recognised"] }), row(4, "possible-duplicate", { duplicates: ["P-000001 Asha Example"] })] } };
      },
    });
    const { container } = renderApp();

    const input = await screen.findByLabelText(/CSV file/);
    fireEvent.change(input, { target: { files: [new File(["given name,family name,dob\n"], "patients.csv", { type: "text/csv" })] } });
    fireEvent.click(screen.getByRole("button", { name: "Check file" }));
    expect(await screen.findByText("date of birth not recognised")).toBeInTheDocument();
    expect(screen.getByText("Columns not imported: Blood group")).toBeInTheDocument();
    expect(screen.getByText("Looks like P-000001 Asha Example")).toBeInTheDocument();
    await expectNoAxeViolations(container);
    expect(calls).toEqual(["preview"]);

    fireEvent.click(screen.getByRole("checkbox", { name: /possible duplicate/ }));
    expect(screen.getByRole("button", { name: "Import 2 patients" })).toBeDisabled();
    fireEvent.click(screen.getByRole("checkbox", { name: /possible duplicate/ }));
    fireEvent.click(screen.getByRole("button", { name: "Import 1 patients" }));
    expect(await screen.findByText("Import finished")).toBeInTheDocument();
    expect(calls).toEqual(["preview", "commit"]);
  });
});

describe("Calendar", () => {
  const week = {
    weekStart: "2026-12-07", timeZone: "Asia/Kolkata",
    days: ["2026-12-07", "2026-12-08", "2026-12-09", "2026-12-10", "2026-12-11", "2026-12-12", "2026-12-13"],
    practitioners: [{ id: "pr-1", displayName: "Dr Synthetic", specialty: "Dentistry",
      sessions: [{ weekday: 1, starts: "09:00:00", ends: "13:00:00" }, { weekday: 1, starts: "14:00:00", ends: "18:00:00" }],
      timeOff: [{ id: "o-1", startsOn: "2026-12-08", endsOn: "2026-12-08", reason: "Conference" }] }],
    appointments: [{ id: "a-1", patientId: "p-1", patientName: "Meera Synthetic", mrn: "P-000001", practitionerId: "pr-1", practitionerName: "Dr Synthetic",
      startsAt: "2026-12-07T04:30:00Z", endsAt: "2026-12-07T05:00:00Z", reason: "Scaling", status: "booked", statusReason: null, encounterId: null }],
  };

  it("shows the week in clinic time with working hours, time off and a booking that needs a reason outside hours", async () => {
    window.history.pushState({}, "", "/clinic/calendar");
    const booked: unknown[] = [];
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/clinicos/me": () => ({ status: 200, body: { manageAppointments: true } }),
      "/api/clinicos/calendar": () => ({ status: 200, body: week }),
      "/api/clinicos/patients": () => ({ status: 200, body: [{ id: "p-2", mrn: "P-000002", givenName: "Ravi", familyName: "Synthetic", dateOfBirth: "1990-01-01", sex: "male" }] }),
      "/api/clinicos/appointments": (init) => {
        const body = JSON.parse(String(init?.body)) as { outsideHoursReason: string | null };
        booked.push(body);
        return body.outsideHoursReason ? { status: 201, body: {} } : { status: 409, body: { title: "Outside the practitioner's hours on Monday (09:00–13:00, 14:00–18:00).", code: "OUTSIDE_HOURS" } };
      },
    });
    const { container } = renderApp();

    expect(await screen.findByText("10:00 Meera Synthetic")).toBeInTheDocument();
    expect(screen.getByText("Time off: Conference")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /^Mon.* 13:00, outside working hours$/ })).toBeInTheDocument();
    await expectNoAxeViolations(container);

    fireEvent.click(screen.getByRole("button", { name: /^Mon.* 13:00, outside working hours$/ }));
    fireEvent.change(await screen.findByLabelText("Patient"), { target: { value: "Ravi" } });
    fireEvent.click(await screen.findByRole("button", { name: /Ravi Synthetic/ }));
    fireEvent.click(screen.getByRole("button", { name: "Book" }));
    expect(await screen.findByText("Outside working hours")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Why book anyway?"), { target: { value: "Synthetic: emergency" } });
    fireEvent.click(screen.getByRole("button", { name: "Book anyway" }));
    await waitFor(() => expect(booked).toHaveLength(2));
    expect(booked[1]).toMatchObject({ startsAt: "2026-12-07T07:30:00.000Z", outsideHoursReason: "Synthetic: emergency", practitionerId: "pr-1", patientId: "p-2" });
  });
});

describe("Patient merge", () => {
  const patient = (id: string, mrn: string, over: Record<string, unknown> = {}) => ({ id, mrn, givenName: "Kavya", familyName: "Synthetic", dateOfBirth: "1979-09-09", sex: "female",
    phone: null, email: null, createdAt: "2026-01-01T00:00:00Z", consents: [], allergies: [], mergedIntoId: null, mergedIntoMrn: null, mergedRecords: [], ...over });
  const chart = (p: ReturnType<typeof patient>) => ({ patient: p, appointments: [], encounters: [], followUps: [], invoices: [], estimates: [] });
  const routes = () => ({
    "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [] }),
    "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true, mergePatients: true, manageAppointments: true } }),
  });

  it("hands the screen to the patient to sign a recorded consent", async () => {
    window.history.pushState({}, "", "/clinic/patients/p-1");
    const consent = { id: "c-1", kind: "treatment", status: "granted", grantedAt: "2026-01-01T00:00:00Z", grantedByName: "Desk", withdrawnAt: null, note: null };
    mockApi({
      ...routes(),
      "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true, manageConsent: true } }),
      "/api/clinicos/practitioners": () => ({ status: 200, body: [] }),
      "/api/clinicos/patients/p-1": () => ({ status: 200, body: chart(patient("p-1", "P-000001", { consents: [consent] })) }),
      "/api/clinicos/patients/p-1/signatures": () => ({ status: 200, body: [] }),
      "/api/core/tenancy/brand": () => ({ status: 200, body: { displayName: "Sunrise Dental", brandColor: null, hasLogo: false, updatedAt: null } }),
    });
    const { container } = renderApp();

    fireEvent.click(await screen.findByRole("button", { name: "Patient signs" }));
    const dialog = await screen.findByRole("dialog", { name: "Sign on screen" });
    expect(within(dialog).getByText(/I agree to be examined and treated by the dentists and staff of Sunrise Dental/)).toBeInTheDocument();
    expect(within(dialog).getByLabelText("Name of the person signing")).toHaveValue("Kavya Synthetic");
    expect(within(dialog).getByRole("button", { name: "Save signature" })).toBeDisabled();
    await expectNoAxeViolations(container);
    fireEvent.click(within(dialog).getByRole("button", { name: "Close" }));
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("compares the duplicate side by side and merges only with a reason", async () => {
    window.history.pushState({}, "", "/clinic/patients/p-1");
    const merged: unknown[] = [];
    mockApi({
      ...routes(),
      "/api/clinicos/practitioners": () => ({ status: 200, body: [] }),
      "/api/clinicos/patients/p-1": () => ({ status: 200, body: chart(patient("p-1", "P-000001")) }),
      "/api/clinicos/patients": () => ({ status: 200, body: [patient("p-1", "P-000001"), patient("p-2", "P-000002", { dateOfBirth: "1979-09-08" })] }),
      "/api/clinicos/patients/p-1/merge-preview": () => ({ status: 200, body: {
        survivor: patient("p-1", "P-000001"), merged: patient("p-2", "P-000002", { dateOfBirth: "1979-09-08" }), differences: ["date of birth"],
        mergedRecordCounts: { appointments: 2, invoices: 1 }, problems: [] } }),
      "/api/clinicos/patients/p-1/merge": (init) => { merged.push(JSON.parse(String(init?.body))); return { status: 200, body: {} }; },
    });
    const { container } = renderApp();

    fireEvent.click(await screen.findByRole("button", { name: "Merge a duplicate" }));
    const dialog = await screen.findByRole("dialog", { name: "Merge a duplicate record" });
    fireEvent.click(await within(dialog).findByRole("button", { name: /P-000002/ }));
    expect(within(dialog).queryByRole("button", { name: /P-000001 · born/ })).not.toBeInTheDocument();
    expect(await within(dialog).findByText(/Different: date of birth/)).toBeInTheDocument();
    expect(within(dialog).getByText("2 appointments")).toBeInTheDocument();
    const submit = within(dialog).getByRole("button", { name: "Merge P-000002 into P-000001" });
    expect(submit).toBeDisabled();
    await expectNoAxeViolations(container);
    fireEvent.change(within(dialog).getByLabelText("Reason for the merge"), { target: { value: "Synthetic: registered twice" } });
    fireEvent.click(submit);
    await waitFor(() => expect(merged).toEqual([{ mergedId: "p-2", reason: "Synthetic: registered twice" }]));
  });

  it("marks a merged record read-only and links to the surviving record", async () => {
    window.history.pushState({}, "", "/clinic/patients/p-2");
    mockApi({
      ...routes(),
      "/api/clinicos/patients/p-2": () => ({ status: 200, body: chart(patient("p-2", "P-000002", { mergedIntoId: "p-1", mergedIntoMrn: "P-000001" })) }),
    });
    renderApp();

    expect(await screen.findByText("This record was merged into P-000001")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Open P-000001" })).toHaveAttribute("href", "/clinic/patients/p-1");
    expect(screen.queryByText("Book an appointment")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Merge a duplicate" })).not.toBeInTheDocument();
  });
});

describe("Language", () => {
  it("switches the menus and the patients page to Hindi and remembers the choice", async () => {
    window.history.pushState({}, "", "/clinic/patients");
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [{ moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false }] }),
      "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true, register: true } }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "Patients" })).toBeInTheDocument();
    fireEvent.click(await screen.findByRole("button", { name: "Register a patient" }));
    fireEvent.change(screen.getByRole("combobox", { name: "Language" }), { target: { value: "hi" } });
    expect(await screen.findByRole("heading", { name: "मरीज़" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "कैलेंडर" })).toBeInTheDocument();
    expect(screen.getByLabelText("जन्मतिथि")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "पंजीकरण करें" })).toBeInTheDocument();
    expect(document.documentElement.lang).toBe("hi");
    expect(localStorage.getItem("hos-language")).toBe("hi");
    await expectNoAxeViolations(container);
  });
});

describe("Demo data", () => {
  it("offers demo data on an empty clinic and fills the dental chart too", async () => {
    window.history.pushState({}, "", "/clinic");
    const calls: { url: string; body: unknown }[] = [];
    const record = (url: string, body: unknown) => (init?: RequestInit) => { calls.push({ url, body: JSON.parse(String(init?.body)) }); return { status: 200, body }; };
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [
        { moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false },
        { moduleId: "specialty.dental", moduleName: "Dental", kind: "specialty", app: "admin-web", path: "/clinic/dental", readOnly: false }] }),
      "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true, demoData: true } }),
      "/api/clinicos/appointments": () => ({ status: 200, body: [] }),
      "/api/clinicos/demo-data": record("/api/clinicos/demo-data", { practitioners: 1, priceItems: 7, patients: 25, appointments: 30, encounters: 4, invoices: 3,
        estimates: 1, followUps: 3, patientIds: ["p-1", "p-2"], skipped: [] }),
      "/api/specialty/dental/demo-data": record("/api/specialty/dental/demo-data", { findings: 9, planItems: 6, recalls: 4, skipped: [] }),
    });
    const { container } = renderApp();

    expect(await screen.findByText("Try it with demo data")).toBeInTheDocument();
    await expectNoAxeViolations(container);
    await waitFor(() => expect(screen.getByRole("button", { name: "Fill with demo data" })).toBeEnabled());
    fireEvent.click(screen.getByRole("button", { name: "Fill with demo data" }));

    expect(await screen.findByText("Demo data added")).toBeInTheDocument();
    expect(screen.getByText(/25 invented patients, 30 appointments, 4 visits with draft notes and 3 invoices\./)).toBeInTheDocument();
    expect(screen.getByText(/Dental charts: 9 findings, 6 planned treatments, 4 recalls\./)).toBeInTheDocument();
    expect(calls).toEqual([
      { url: "/api/clinicos/demo-data", body: { profile: "dental" } },
      { url: "/api/specialty/dental/demo-data", body: { patientIds: ["p-1", "p-2"] } },
    ]);
  });
});

describe("App frame", () => {
  const clinicNav = [{ moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false }];

  it("shows the clinic's name and only the pages a dentist may use", async () => {
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/identity/me/permissions": () => ({ status: 200, body: ["clinicos.patients.read", "clinicos.notes.write", "specialty.dental.chart.read"] }),
      "/api/core/navigation": () => ({ status: 200, body: clinicNav }),
      "/api/core/tenancy/brand": () => ({ status: 200, body: { displayName: "Sunrise Dental Care", brandColor: "#0F766E", hasLogo: false, updatedAt: null } }),
    });
    const { container } = renderApp();

    expect(await screen.findByText("Sunrise Dental Care")).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: "Patients" })).toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Billing" })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Members & roles" })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Configuration" })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Audit log" })).not.toBeInTheDocument();
    await waitFor(() => expect(document.documentElement.style.getPropertyValue("--color-brand-600")).toBe("#0F766E"));
    await expectNoAxeViolations(container);
  });

  it("shows the workspaces this administrator can open, with pictures and the day's flow", async () => {
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [...clinicNav, { moduleId: "specialty.dental", moduleName: "Dental", kind: "pack", app: "admin-web", path: "/clinic/dental", readOnly: false }] }),
    });
    const { container } = renderApp();

    const launchpad = await screen.findByRole("region", { name: "Your workspaces" });
    expect(within(launchpad).getByRole("link", { name: /^Patients/ })).toHaveAttribute("href", "/clinic/patients");
    expect(within(launchpad).getByRole("link", { name: /^Dental/ })).toHaveAttribute("href", "/clinic/dental");
    expect(within(launchpad).queryByRole("link", { name: /Eye care/ })).not.toBeInTheDocument();
    expect(screen.getByRole("region", { name: "How a day runs in HealthOS" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("opens the command box with Ctrl+K and jumps to a page", async () => {
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: clinicNav }),
      "/api/clinicos/me": () => ({ status: 200, body: {} }),
      "/api/clinicos/reports/analytics": () => ({ status: 404 }),
    });
    const { container } = renderApp();
    await screen.findByRole("link", { name: "Reports" });

    fireEvent.keyDown(window, { key: "k", ctrlKey: true });
    const dialog = await screen.findByRole("dialog", { name: "Search or jump" });
    fireEvent.change(within(dialog).getByRole("combobox"), { target: { value: "repo" } });
    expect(within(dialog).getByRole("option", { name: /Reports/ })).toHaveAttribute("aria-selected", "true");
    await expectNoAxeViolations(container);
    fireEvent.keyDown(within(dialog).getByRole("combobox"), { key: "Enter" });
    await waitFor(() => expect(window.location.pathname).toBe("/clinic/reports"));
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("finds a patient from the top bar and opens the record", async () => {
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: clinicNav }),
      "/api/clinicos/patients": () => ({ status: 200, body: [{ id: "p-9", mrn: "P-000009", givenName: "Meera", familyName: "Synthetic", dateOfBirth: "1980-01-01", sex: "female" }] }),
      "/api/clinicos/patients/p-9": () => ({ status: 404 }),
    });
    renderApp();

    const box = await screen.findByRole("combobox", { name: "Find a patient" });
    fireEvent.change(box, { target: { value: "Meera" } });
    const option = await screen.findByRole("option", { name: /Meera Synthetic/ });
    fireEvent.click(option);
    await waitFor(() => expect(window.location.pathname).toBe("/clinic/patients/p-9"));
  });
});

describe("Reports", () => {
  it("shows the period's figures with charts, tables and downloads", async () => {
    window.history.pushState({}, "", "/clinic/reports");
    const day = (d: string, collected: number, visits: number) => ({ day: d, invoicedMinor: collected, collectedMinor: collected, newPatients: 1, appointments: visits, visits });
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [{ moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false }] }),
      "/api/clinicos/reports/analytics": () => ({ status: 200, body: {
        from: "2026-01-01", to: "2026-01-02", timeZone: "Asia/Kolkata", currency: "INR", invoicedMinor: 250000, collectedMinor: 200000, discountMinor: 0, taxMinor: 0,
        newPatients: 2, appointments: 5, visits: 4, completed: 4, cancelled: 0, noShows: 1, noShowPercent: 20, outstandingMinor: 50000,
        days: [day("2026-01-01", 150000, 3), day("2026-01-02", 50000, 1)], methods: [{ method: "upi", collectedMinor: 200000, payments: 3 }],
        treatments: [{ treatment: "Composite filling", quantity: 2, amountMinor: 300000 }],
        practitioners: [{ practitionerId: "pr-1", name: "Dr Synthetic", visits: 4, appointments: 5, invoicedMinor: 250000 }],
        appointmentStatuses: { completed: 4, "no-show": 1 }, ageing: [{ bucket: "0-30", invoices: 1, outstandingMinor: 50000 }],
      } }),
    });
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "Reports" })).toBeInTheDocument();
    expect(await screen.findByText("20%")).toBeInTheDocument();
    expect(screen.getByRole("img", { name: /Collected per day/ })).toBeInTheDocument();
    expect(screen.getByRole("table", { name: "Top treatments" })).toBeInTheDocument();
    expect(screen.getByText("Dr Synthetic")).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "CSV" }).length).toBeGreaterThanOrEqual(4);
    expect(screen.getByRole("button", { name: "Accountant export (GST)" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Reports" })).toHaveAttribute("aria-current", "page");
    await expectNoAxeViolations(container);
  });
});

describe("Online booking", () => {
  it("lets a visitor request a free time on the clinic's public page without signing in", async () => {
    window.history.pushState({}, "", "/book/sunrise");
    let sent: Record<string, unknown> | null = null;
    mockApi({
      "/api/public/clinics/sunrise/booking": () => ({ status: 200, body: {
        clinicName: "Sunrise Dental", address: "1 Example Road, Pune", phone: "+91 20 0000 0000", hasLogo: false, timeZone: "Asia/Kolkata", slotMinutes: 15,
        practitioners: [{ id: "pr-1", name: "Dr Synthetic", specialty: "Dentist" }],
        days: [{ day: "2030-01-07", practitionerId: "pr-1", slots: ["2030-01-07T04:30:00Z", "2030-01-07T04:45:00Z"] }],
      } }),
      "/api/public/clinics/sunrise/booking/requests": (init) => {
        sent = JSON.parse(String(init?.body));
        return { status: 200, body: { reference: "B-ABC234", startsAt: "2030-01-07T04:45:00Z", practitionerName: "Dr Synthetic" } };
      },
    });
    const { container } = renderApp();

    expect(await screen.findByRole("heading", { name: "Sunrise Dental" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Choose a time/ })).toBeDisabled();
    fireEvent.click(screen.getAllByRole("button", { pressed: false }).find((b) => /10:15/.test(b.textContent ?? ""))!);
    fireEvent.change(screen.getByLabelText("Your name"), { target: { value: "Ravi Synthetic" } });
    fireEvent.change(screen.getByLabelText("Mobile number"), { target: { value: "98765 43210" } });
    fireEvent.click(screen.getByRole("checkbox"));
    await expectNoAxeViolations(container);
    fireEvent.click(screen.getByRole("button", { name: /Request/ }));

    expect(await screen.findByRole("heading", { name: "Request sent" })).toBeInTheDocument();
    expect(screen.getByText("B-ABC234")).toBeInTheDocument();
    expect(sent).toEqual({ practitionerId: "pr-1", startsAt: "2030-01-07T04:45:00Z", name: "Ravi Synthetic", phone: "98765 43210", reason: null, consent: true, website: "" });
  });
});

describe("Setup checklist", () => {
  const checklist = {
    required: 3, completed: 1, groups: [
      { moduleId: "core.tenancy", moduleName: "Tenancy", steps: [
        { key: "letterhead", title: "Letterhead and time zone", description: "Name and address on documents.", done: true, href: "/organization/branding", permission: null, detail: "Time zone Asia/Kolkata", optional: false }] },
      { moduleId: "clinicos.core", moduleName: "ClinicOS", steps: [
        { key: "practitioners", title: "Add your practitioners", description: "The dentists who see patients.", done: false, href: "/clinic/practitioners", permission: null, detail: null, optional: false },
        { key: "price-list", title: "Enter your prices", description: "Treatments and fees.", done: false, href: "/clinic/price-list", permission: null, detail: null, optional: false }] },
      { moduleId: "specialty.dental", moduleName: "Dental", steps: [
        { key: "dental-finding-form", title: "Tooth-finding form", description: "Findings on the chart.", done: false, href: "/configuration", permission: null, detail: "Using the built-in form", optional: true }] },
    ],
  };
  const base = {
    "/api/core/identity/me": () => ({ status: 200, body: user({ activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
    "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
    "/api/core/navigation": () => ({ status: 200, body: [{ moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false }] }),
    "/api/core/setup": () => ({ status: 200, body: checklist }),
  };

  it("lists the steps of each active module on the home page, with progress and links", async () => {
    mockApi(base);
    const { container } = renderApp();

    expect(await screen.findByText("Set up your organization")).toBeInTheDocument();
    expect(screen.getByText("1 of 3 steps done. Steps tick themselves off as the work is done.")).toBeInTheDocument();
    expect(screen.getByRole("progressbar", { name: "Setup progress" })).toHaveAttribute("aria-valuenow", "1");
    const clinic = screen.getByRole("region", { name: "ClinicOS" });
    expect(within(clinic).getByRole("link", { name: "Add your practitioners" })).toHaveAttribute("href", "/clinic/practitioners");
    expect(within(clinic).getByRole("link", { name: "Open: Enter your prices" })).toHaveAttribute("href", "/clinic/price-list");
    expect(within(screen.getByRole("region", { name: "Dental" })).getByText("Optional")).toBeInTheDocument();
    expect(screen.getByText("Time zone Asia/Kolkata")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /ClinicOS/ })).toHaveAttribute("href", "/clinic");
    await expectNoAxeViolations(container);
  });

  it("collapses when every required step is done", async () => {
    mockApi({ ...base, "/api/core/setup": () => ({ status: 200, body: { ...checklist, completed: 3 } }) });
    renderApp();

    expect(await screen.findByText("Setup complete")).toBeInTheDocument();
    expect(screen.queryByText("Add your practitioners")).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Show steps" }));
    expect(screen.getByText("Add your practitioners")).toBeInTheDocument();
  });

  it("reminds the clinic of the next step on the clinic overview", async () => {
    window.history.pushState({}, "", "/clinic");
    mockApi({
      ...base,
      "/api/clinicos/me": () => ({ status: 200, body: { readPatients: true } }),
      "/api/clinicos/appointments": () => ({ status: 200, body: [] }),
    });
    renderApp();

    expect(await screen.findByText("Finish setting up: 1 of 3 steps done")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Add your practitioners" })).toHaveAttribute("href", "/clinic/practitioners");
    expect(screen.getByRole("link", { name: "See all steps" })).toHaveAttribute("href", "/");
  });
});

describe("Members", () => {
  it("suspends a member after confirmation and takes a role away, but not from yourself", async () => {
    window.history.pushState({}, "", "/members");
    const calls: string[] = [];
    let staffStatus = "active";
    let staffRoles = ["front-desk"];
    mockApi({
      "/api/core/identity/me": () => ({ status: 200, body: user({ userId: "u-1", activeTenantId: "t-1", multiFactorAuthenticated: true }) }),
      "/api/core/identity/me/tenants": () => ({ status: 200, body: [tenant] }),
      "/api/core/navigation": () => ({ status: 200, body: [] }),
      "/api/core/identity/members": () => ({ status: 200, body: [
        { userId: "u-1", displayName: "Synthetic Admin", email: "admin@example.invalid", status: "active", roles: ["tenant-admin"] },
        { userId: "u-2", displayName: "Synthetic Reception", email: "desk@example.invalid", status: staffStatus, roles: staffRoles },
      ] }),
      "/api/core/identity/roles": () => ({ status: 200, body: [
        { id: "r-admin", code: "tenant-admin", name: "Tenant administrator", isSystem: true, permissions: [] },
        { id: "r-desk", code: "front-desk", name: "Front desk", isSystem: false, permissions: ["clinicos.patients.read"] },
      ] }),
      "/api/core/identity/permissions": () => ({ status: 200, body: [] }),
      "/api/core/identity/members/u-2/status": (init) => { calls.push(`status ${String(init?.body)}`); staffStatus = "suspended"; return { status: 204 }; },
      "/api/core/identity/members/u-2/roles/r-desk": (init) => { calls.push(`${init?.method} r-desk`); staffRoles = []; return { status: 204 }; },
    });
    const { container } = renderApp();

    expect(await screen.findByText("Synthetic Reception")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Remove Tenant administrator from Synthetic Admin" })).not.toBeInTheDocument();
    await expectNoAxeViolations(container);

    fireEvent.click(screen.getByRole("button", { name: "Suspend…" }));
    expect(screen.getByText(/Suspend Synthetic Reception\? They can no longer sign in/)).toBeInTheDocument();
    expect(calls).toEqual([]);
    fireEvent.click(screen.getByRole("button", { name: "Suspend" }));
    expect(await screen.findByRole("button", { name: "Reactivate" })).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Remove Front desk from Synthetic Reception" }));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Remove Front desk from Synthetic Reception" })).not.toBeInTheDocument());
    expect(calls).toEqual(['status {"status":"suspended"}', "DELETE r-desk"]);
  });
});
