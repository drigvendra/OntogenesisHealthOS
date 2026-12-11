// Typed client for core-api. Every call carries the anti-forgery header the BFF requires.
import { clearAllDrafts } from "./drafts";

export interface CurrentUser {
  userId: string | null;
  subjectId: string;
  displayName: string | null;
  email: string | null;
  authenticationMethods: string[];
  multiFactorAuthenticated: boolean;
  /** False only on a local development host that lets a password sign-in do everything. */
  secondFactorRequired?: boolean;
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
export interface WorkflowSummary { id: string; definitionCode: string; definitionVersion: number; subjectType: string; subjectId: string; state: string; completed: boolean; stateEnteredAt: string; dueAt: string | null; overdue: boolean; createdAt: string; managedBy: string | null; subjectLink: string | null }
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
// CareOps Quality
export interface PersonRef { userId: string; displayName: string | null }
export interface QWorkflowStep { seq: number; action: string; from: string; to: string; actorUserId: string; actorName: string | null; occurredAt: string; comment: string | null; signatureMeaning: string | null; signatureSha256: string | null }
export interface QWorkflowAction { id: string; label: string; to: string; requiresESignature: boolean }
export interface QWorkflow { instanceId: string; state: string; stateLabel: string; dueAt: string | null; overdue: boolean; history: QWorkflowStep[]; available: QWorkflowAction[] }
export interface ControlledDocument {
  id: string; number: string; type: string; title: string; ownerUserId: string; ownerName: string | null; status: "active" | "obsolete"; reviewIntervalMonths: number;
  effectiveRevision: number | null; effectiveFrom: string | null; nextReviewDue: string | null; reviewOverdue: boolean;
  latestRevision: number; latestStatus: string; coreDocumentId: string | null; createdAt: string; obsoletedAt: string | null; obsoleteReason: string | null;
}
export interface RevisionSummary {
  id: string; revision: number; title: string; status: string; effectiveness: string | null; changeSummary: string | null; createdAt: string; createdBy: string; createdByName: string | null;
  approvedAt: string | null; approvedBy: string | null; approvedByName: string | null; publishedAt: string | null; effectiveFrom: string | null;
}
export interface Revision { summary: RevisionSummary; content: string; contentSha256: string | null; approvalSignatureSha256: string | null; coreDocumentVersion: number | null; canEdit: boolean; workflow: QWorkflow | null }
export interface ControlledDocumentDetail { document: ControlledDocument; revisions: RevisionSummary[] }
export interface TrainingAssignment {
  id: string; documentId: string; documentNumber: string; documentTitle: string; revisionId: string; revision: number; userId: string; userName: string | null;
  assignedAt: string; dueAt: string; acknowledgedAt: string | null; acknowledgementSha256: string | null; status: "open" | "overdue" | "completed" | "superseded";
}
export interface CapaAction { id: string; kind: string; description: string; ownerUserId: string; ownerName: string | null; dueAt: string; completedAt: string | null; completedBy: string | null; completionNote: string | null; overdue: boolean }
export interface DeviationSummary { id: string; number: string; title: string; category: string; impact: string; state: string; stateLabel: string; closed: boolean; reportedAt: string; openActions: number; overdueActions: number }
export interface Deviation {
  id: string; number: string; title: string; category: string; impact: string; description: string; immediateAction: string | null; occurredAt: string; reportedAt: string;
  reportedBy: string; reportedByName: string | null; relatedDocumentId: string | null; relatedDocumentNumber: string | null; rootCause: string | null;
  state: string; stateLabel: string; closed: boolean; closedAt: string | null; actions: CapaAction[]; workflow: QWorkflow | null;
}
export interface QualitySummary {
  generatedAt: string;
  documents: { effective: number; drafting: number; inReview: number; awaitingPublication: number; obsolete: number; reviewOverdue: number };
  training: { assigned: number; completed: number; open: number; overdue: number; completionRate: number | null };
  deviations: { open: number; minor: number; major: number; critical: number; openActions: number; overdueActions: number; closedLast90Days: number };
}
// ClinicOS (synthetic data only)
export interface ClinicCapabilities {
  readPatients: boolean; register: boolean; manageConsent: boolean; managePractitioners: boolean; manageAppointments: boolean;
  writeNotes: boolean; signNotes: boolean; manageFollowUps: boolean; manageBilling: boolean; reports: boolean; prescribe: boolean; discount: boolean; manageMessages: boolean;
  importPatients?: boolean; mergePatients?: boolean; demoData?: boolean;
}
export interface PatientSummary { id: string; mrn: string; givenName: string; familyName: string; dateOfBirth: string; sex: string }
export interface DuplicateCandidate { id: string; mrn: string; givenName: string; familyName: string; dateOfBirth: string; reasons: string[] }
export interface Consent { id: string; kind: string; status: "granted" | "withdrawn"; grantedAt: string; grantedByName: string | null; withdrawnAt: string | null; note: string | null }
export interface Patient extends PatientSummary {
  phone: string | null; email: string | null; createdAt: string; consents: Consent[]; allergies: import("./pages/Prescriptions").Allergy[];
  mergedIntoId?: string | null; mergedIntoMrn?: string | null; mergedRecords?: import("./pages/Merge").MergedRecord[] | null;
  photoUpdatedAt?: string | null;
}
export interface EncounterSummary { id: string; startedAt: string; practitionerName: string; status: string; noteStatus: string | null }
export interface InvoiceSummary { id: string; number: string; patientId: string; patientName: string; mrn: string; currency: string; status: string; totalMinor: number; paidMinor: number; balanceMinor: number; createdAt: string }
export interface Practitioner { id: string; userId: string; displayName: string; specialty: string; registrationNumber: string | null; active: boolean }
export interface Appointment {
  id: string; patientId: string; patientName: string; mrn: string; practitionerId: string; practitionerName: string; startsAt: string; endsAt: string;
  reason: string | null; status: string; statusReason: string | null; encounterId: string | null;
}
export interface FollowUp {
  id: string; patientId: string; patientName: string; encounterId: string | null; description: string; dueOn: string; assignedTo: string | null;
  assignedToName: string | null; status: string; overdue: boolean; completedAt: string | null; outcome: string | null;
}
export interface PatientChart {
  patient: Patient; appointments: Appointment[]; encounters: EncounterSummary[]; followUps: FollowUp[]; invoices: InvoiceSummary[];
  estimates: import("./pages/Estimates").EstimateSummary[];
}
export interface ClinicalNote {
  id: string; version: number; amendsNoteId: string | null; amendmentReason: string | null; subjective: string; objective: string; assessment: string; plan: string;
  status: "draft" | "signed"; authorUserId: string; authorName: string | null; updatedAt: string; signedAt: string | null; signedBy: string | null; signedByName: string | null;
  signatureMeaning: string | null; contentSha256: string | null; signatureSha256: string | null; superseded: boolean;
}
export interface Encounter {
  id: string; patientId: string; patientName: string; mrn: string; appointmentId: string | null; practitionerId: string; practitionerName: string; practitionerUserId: string;
  startedAt: string; status: "open" | "closed"; closedAt: string | null; notes: ClinicalNote[]; followUps: FollowUp[];
  prescriptions: import("./pages/Prescriptions").Prescription[]; allergies: import("./pages/Prescriptions").Allergy[];
}
export interface InvoiceLine {
  id: string; description: string; quantity: number; unitPriceMinor: number; amountMinor: number; discountMinor: number; discountReason: string | null;
  taxRateBp: number; taxMinor: number; sacCode: string | null; taxableMinor: number; totalMinor: number; creditedTaxableMinor: number;
}
export interface CreditNote { id: string; number: string; reason: string; taxableMinor: number; taxMinor: number; totalMinor: number; refundMinor: number; refundMethod: string | null; createdAt: string; createdByName: string | null }
export interface Payment { id: string; receiptNumber: string; amountMinor: number; method: string; reference: string | null; receivedAt: string; receivedByName: string | null }
export interface Invoice extends InvoiceSummary {
  encounterId: string | null; issuedAt: string | null; voidedAt: string | null; voidReason: string | null; lines: InvoiceLine[]; payments: Payment[];
  taxMode: "none" | "gst"; interState: boolean; grossMinor: number; discountMinor: number; taxableMinor: number; taxMinor: number; creditedMinor: number; refundedMinor: number;
  creditNotes: CreditNote[] | null;
}
export interface Receipt {
  paymentId: string; receiptNumber: string; invoiceNumber: string; patientName: string; mrn: string; currency: string; amountMinor: number; method: string; reference: string | null;
  receivedAt: string; receivedByName: string | null; invoiceTotalMinor: number; balanceAfterMinor: number; lines: InvoiceLine[];
}
export interface ClinicSummary {
  from: string; to: string; newPatients: number; appointments: number; completed: number; cancelled: number; noShows: number; encounters: number;
  unsignedNotesOlderThan24Hours: number; openFollowUps: number; overdueFollowUps: number; currency: string; invoicedMinor: number; collectedMinor: number; outstandingMinor: number;
}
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

/** Raised on window when the server says the sign-in has ended in the middle of work (see SessionExpiredDialog). */
export const SESSION_EXPIRED_EVENT = "healthos:session-expired";

export async function api<T>(path: string, init: RequestInit = {}): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set("X-CSRF", "1");
  if (init.body !== undefined && !(init.body instanceof FormData)) headers.set("Content-Type", "application/json");
  const res = await fetch(path, { ...init, headers, credentials: "same-origin" });
  if (res.ok) {
    return (res.status === 204 ? undefined : await res.json()) as T;
  }
  // The session probe itself answers 401 for signed-out visitors; public pages have no session at all.
  if (res.status === 401 && path !== "/api/core/identity/me" && !path.startsWith("/api/public/") && !path.startsWith("/bff/")) {
    window.dispatchEvent(new Event(SESSION_EXPIRED_EVENT));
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
  if (!res.ok) {
    const body = await res.json().catch(() => null) as { title?: string } | null;
    throw new ApiError(res.status, body?.title ?? defaultMessage(res.status), {}, body);
  }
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
  clearAllDrafts();
  await api<void>("/bff/logout", { method: "POST" }).catch(() => undefined);
  window.location.assign("/");
}
