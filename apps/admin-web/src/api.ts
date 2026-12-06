// Typed client for core-api. Every call carries the anti-forgery header the BFF requires.

export interface CurrentUser {
  userId: string | null;
  subjectId: string;
  displayName: string | null;
  email: string | null;
  authenticationMethods: string[];
  multiFactorAuthenticated: boolean;
  activeTenantId: string | null;
  isPlatformOperator: boolean;
}

export interface TenantSummary { id: string; code: string; name: string; regionCell: string; status: string }
export interface Organization { id: string; name: string }
export interface Site { id: string; organizationId: string; code: string; name: string; timeZone: string }
export interface Department { id: string; siteId: string; name: string }
export interface Member { userId: string; displayName: string | null; email: string | null; status: string; roles: string[] }
export interface Role { id: string; code: string; name: string; isSystem: boolean; permissions: string[] }
export interface Permission { code: string; description: string; requiresMfa: boolean }
export interface Entitlement { feature: string; state: "None" | "Active" | "ReadOnly"; validFrom: string; validTo: string | null; graceDays: number; source: string }
export interface LicensableFeature { feature: string; moduleId: string; displayName: string }
export interface AuditEvent { seq: number; occurredAt: string; actorUserId: string | null; action: string; resourceType: string; resourceId: string | null; outcome: string; details: string; hash: string }
export interface AuditVerification { intact: boolean; firstInvalidSeq: number | null }
export interface NavigationItem { moduleId: string; moduleName: string; kind: string; app: string; path: string; readOnly: boolean }

export interface ActivationReason { code: string; message: string }
export interface ModuleStatus { id: string; displayName: string; kind: string; version: string; enabled: boolean; state: "Active" | "Inactive" | "ReadOnly"; reasons: ActivationReason[]; licenseFeature: string | null }
export interface ActivationProblem { title: string; reasons: ActivationReason[]; required: string[] }
export interface TraceStep { scope: string; scopeKey: string; effect: string; value: string | null }
export interface ResolvedSetting { key: string; value: unknown; source: string; sourceKey: string; lockedAt: string | null; trace: TraceStep[]; problems: string[] }
export interface SettingDefinition { key: string; type: string; description: string; default: unknown; min?: number; max?: number; options?: string[]; allowedScopes: string[]; unit?: string }
export interface SettingEntry { key: string; scope: string; scopeKey: string; value: unknown }
export interface Draft { id: string; baseVersion: number; summary: string; status: string; entries: SettingEntry[]; createdAt: string; createdBy: string; approvedBy: string | null }
export interface Snapshot { version: number; createdAt: string; createdBy: string; draftId: string | null; rolledBackTo: number | null; entryCount: number }
export interface DefinitionSummary { code: string; title: string; version: number; source: string; createdAt: string }
export interface OnboardingTemplate { code: string; displayName: string; description: string; industry: string; specialty: string | null; modules: string[]; roles: string[]; forms: number; workflows: number }
export interface OnboardingStep { kind: string; item: string; status: string; detail: string | null }
export interface OnboardingResult { template: string; succeeded: boolean; steps: OnboardingStep[]; problems: string[] }
export interface DocumentSummary { id: string; title: string; classification: string; currentVersion: number; createdAt: string }
export interface DocumentVersion { version: number; fileName: string; contentType: string; sizeBytes: number; sha256: string; scanStatus: string; createdAt: string; createdBy: string }
export interface DocumentInfo { id: string; title: string; classification: string; currentVersion: number; createdAt: string; createdBy: string; versions: DocumentVersion[] }
export interface WorkflowSummary { id: string; definitionCode: string; definitionVersion: number; subjectType: string; subjectId: string; state: string; completed: boolean; stateEnteredAt: string; dueAt: string | null; overdue: boolean; createdAt: string }
export interface WorkflowStep { seq: number; transitionId: string; fromState: string; toState: string; actorUserId: string; occurredAt: string; comment: string | null; signatureMeaning: string | null; signatureSha256: string | null }
export interface AvailableTransition { id: string; label: string; to: string; requiresESignature: boolean; requiresDifferentActor: boolean }
export interface WorkflowInstance extends WorkflowSummary { stateLabel: string; createdBy: string; history: WorkflowStep[]; available: AvailableTransition[] }
export interface NotificationItem { id: string; category: string; title: string; link: string | null; createdAt: string; readAt: string | null }
export interface NotificationChannels { inApp: boolean; email: boolean }
export interface AiCitation { number: number; documentId: string; documentVersion: number; title: string; excerpt: string; available: boolean; superseded: boolean }
export interface AiDraft {
  id: string; capability: string; promptId: string; promptVersion: string; provider: string; modelId: string; question: string; output: string;
  refused: boolean; citations: AiCitation[]; excludedSources: number; status: "draft" | "approved" | "rejected"; createdAt: string; createdBy: string;
  reviewedAt: string | null; reviewedBy: string | null; reviewNote: string | null;
}
export interface AskResult { mode: "draft" | "sources-only"; reason: string | null; draft: AiDraft | null; sources: AiCitation[] }
export interface IndexedDocument { documentId: string; documentVersion: number; title: string; chunks: number; flagged: number; indexedAt: string }
export interface AiUsage { monthStart: string; tokensUsed: number; monthlyBudget: number; requests: Record<string, number>; serviceConfigured: boolean }
export interface ConfigProfile { scope: string; key: string; displayName: string; note: string }

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    message: string,
    public readonly fieldErrors: Record<string, string[]> = {},
    public readonly body: unknown = undefined,
  ) {
    super(message);
  }
}

export async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set("X-CSRF", "1");
  if (init.body !== undefined && !(init.body instanceof FormData)) headers.set("Content-Type", "application/json");
  const res = await fetch(path, { ...init, headers, credentials: "same-origin" });
  if (res.ok) {
    return (res.status === 204 ? undefined : await res.json()) as T;
  }

  let title = defaultMessage(res.status);
  let errors: Record<string, string[]> = {};
  let body: unknown;
  try {
    body = await res.json();
    const b = body as { title?: string; errors?: Record<string, string[]>; problems?: unknown[] };
    title = b.title ?? title;
    errors = b.errors ?? {};
    if (Array.isArray(b.problems) && b.problems.length > 0) {
      title += " " + b.problems.map((p) => (typeof p === "string" ? p : (p as { problem?: string; key?: string }).key + ": " + (p as { problem?: string }).problem)).join("; ");
    }
  } catch {
    // empty or non-JSON body
  }
  throw new ApiError(res.status, title, errors, body);
}

function defaultMessage(status: number): string {
  switch (status) {
    case 401: return "Your session has ended. Sign in again.";
    case 403: return "You don't have permission for this action. Some actions also need a sign-in with multi-factor authentication.";
    case 404: return "Not found.";
    case 409: return "This conflicts with existing data.";
    default: return "Something went wrong. Try again.";
  }
}

export const post = <T>(path: string, body: unknown) => api<T>(path, { method: "POST", body: JSON.stringify(body) });
export const upload = <T>(path: string, form: FormData) => api<T>(path, { method: "POST", body: form });

/** Downloads a file through the API (the CSRF header rules out plain links). */
export async function download(path: string, fileName: string): Promise<void> {
  const res = await fetch(path, { headers: { "X-CSRF": "1" }, credentials: "same-origin" });
  if (!res.ok) throw new ApiError(res.status, defaultMessage(res.status));
  const url = URL.createObjectURL(await res.blob());
  const a = document.createElement("a");
  a.href = url;
  a.download = fileName;
  a.click();
  URL.revokeObjectURL(url);
}

export const put = <T>(path: string, body: unknown) => api<T>(path, { method: "PUT", body: JSON.stringify(body) });

export type SessionState =
  | { kind: "anonymous" }
  | { kind: "authenticated"; user: CurrentUser }
  | { kind: "error"; status: number };

export async function fetchSession(): Promise<SessionState> {
  try {
    return { kind: "authenticated", user: await api<CurrentUser>("/api/core/identity/me") };
  } catch (e) {
    if (e instanceof ApiError && e.status === 401) return { kind: "anonymous" };
    return { kind: "error", status: e instanceof ApiError ? e.status : 0 };
  }
}

export function loginUrl(returnUrl = "/", reauth = false): string {
  return `/bff/login?returnUrl=${encodeURIComponent(returnUrl)}${reauth ? "&reauth=true" : ""}`;
}

export async function logout(): Promise<void> {
  await api<void>("/bff/logout", { method: "POST" }).catch(() => undefined);
  window.location.assign("/");
}
