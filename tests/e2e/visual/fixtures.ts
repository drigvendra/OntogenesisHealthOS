// Invented, synthetic data for the visual tour. Names are obviously fictional; nothing here is a real person.
const now = new Date();
const day = (offset: number) => { const d = new Date(now); d.setDate(d.getDate() + offset); return d; };
const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
const at = (offsetDays: number, h: number, m = 0) => { const d = day(offsetDays); d.setHours(h, m, 0, 0); return d.toISOString(); };

const TENANT = { id: "t-1", code: "sunrise", name: "Sunrise Dental & Eye Care", regionCell: "IN-1", status: "active" };
const PERMISSIONS = [
  "core.tenancy.structure.read", "core.tenancy.structure.manage", "core.subscriptions.read", "core.tenancy.data.export", "core.identity.users.read", "core.identity.users.manage", "core.identity.roles.manage",
  "core.modules.status.read", "core.configuration.settings.read", "core.configuration.drafts.edit", "core.configuration.drafts.approve", "core.configuration.snapshots.publish", "core.licensing.entitlements.read", "core.audit.events.read", "core.documents.files.read",
  "core.workflows.instances.read", "clinicos.patients.read", "clinicos.patients.register", "clinicos.appointments.manage", "clinicos.billing.manage",
  "clinicos.notes.write", "clinicos.notes.sign", "clinicos.reports.read", "clinicos.stock.manage", "clinicos.followups.manage", "clinicos.practitioners.manage",
  "specialty.dental.chart.read", "specialty.dental.chart.write",
  "specialty.general.records.read", "specialty.general.vitals.write", "specialty.general.certificates.sign", "specialty.general.conditions.write",
  "clinicos.prescriptions.write",
];

const people = [
  ["Aarav", "Testwala"], ["Diya", "Sampleton"], ["Kabir", "Fictional"], ["Meera", "Placeholder"], ["Rohan", "Demo"], ["Ananya", "Mockery"],
  ["Ishaan", "Example"], ["Saanvi", "Synthetic"], ["Vihaan", "Dummy"], ["Kiara", "Imaginary"],
] as const;
const patients = people.map(([g, f], i) => ({
  id: `p-${i + 1}`, mrn: `P-${String(1001 + i).padStart(6, "0")}`, givenName: g, familyName: f,
  dateOfBirth: `${1960 + i * 4}-0${(i % 9) + 1}-1${i % 9}`, sex: i % 2 ? "female" : "male",
}));
const practitioners = [
  { id: "pr-1", userId: "u-1", displayName: "Dr. Nisha Inventa", specialty: "Dentist", registrationNumber: "SYN-1001", active: true },
  { id: "pr-2", userId: "u-2", displayName: "Dr. Arjun Madeup", specialty: "Optometrist", registrationNumber: "SYN-1002", active: true },
];
const reasons = ["Check-up", "Tooth pain", "Cleaning", "Eye test", "Follow-up", "Root canal (stage 2)", "Spectacles fitting", "Filling"];
const appointments = Array.from({ length: 9 }, (_, i) => {
  const p = patients[i]!; const pr = practitioners[i % 2]!;
  const status = i < 3 ? "completed" : i === 3 ? "checked-in" : i === 8 ? "no-show" : "booked";
  return {
    id: `a-${i + 1}`, patientId: p.id, patientName: `${p.givenName} ${p.familyName}`, mrn: p.mrn, practitionerId: pr.id, practitionerName: pr.displayName,
    startsAt: at(0, 9 + i, i % 2 ? 30 : 0), endsAt: at(0, 9 + i, i % 2 ? 45 : 15), reason: reasons[i % reasons.length]!, status, statusReason: null,
    encounterId: i < 4 ? `e-${i + 1}` : null,
  };
});
const days = Array.from({ length: 30 }, (_, i) => {
  const d = day(i - 29);
  const weekend = d.getDay() === 0;
  return { day: iso(d), invoicedMinor: weekend ? 0 : 1_200_000 + ((i * 7919) % 900_000), collectedMinor: weekend ? 0 : 1_000_000 + ((i * 6151) % 800_000),
    newPatients: weekend ? 0 : 2 + (i % 4), appointments: weekend ? 0 : 14 + (i % 6), visits: weekend ? 0 : 12 + (i % 5) };
});
const analytics = (from: string, to: string) => {
  const ds = days.filter((d) => d.day >= from && d.day <= to);
  const sum = (k: keyof typeof ds[number]) => ds.reduce((a, d) => a + (d[k] as number), 0);
  return {
    from, to, timeZone: "Asia/Kolkata", currency: "INR", invoicedMinor: sum("invoicedMinor"), collectedMinor: sum("collectedMinor"), discountMinor: 120_000, taxMinor: 0,
    newPatients: sum("newPatients"), appointments: sum("appointments"), visits: sum("visits"), completed: sum("visits"), cancelled: 6, noShows: 4, noShowPercent: 3,
    outstandingMinor: 4_350_000, days: ds,
    methods: [{ method: "upi", collectedMinor: 9_800_000, payments: 140 }, { method: "cash", collectedMinor: 5_200_000, payments: 96 }, { method: "card", collectedMinor: 2_100_000, payments: 22 }],
    treatments: [{ treatment: "Root canal treatment", quantity: 9, amountMinor: 5_400_000 }, { treatment: "Scaling & polishing", quantity: 31, amountMinor: 3_100_000 },
      { treatment: "Composite filling", quantity: 18, amountMinor: 2_700_000 }, { treatment: "Spectacles", quantity: 12, amountMinor: 2_400_000 }],
    practitioners: practitioners.map((p, i) => ({ practitionerId: p.id, name: p.displayName, visits: 120 - i * 40, appointments: 140 - i * 45, invoicedMinor: 11_000_000 - i * 4_000_000 })),
    appointmentStatuses: { completed: 240, cancelled: 6, "no-show": 4, booked: 22 },
    ageing: [{ bucket: "0-30", invoices: 8, outstandingMinor: 2_100_000 }, { bucket: "31-60", invoices: 4, outstandingMinor: 1_250_000 }, { bucket: "61-90", invoices: 2, outstandingMinor: 600_000 }, { bucket: "90+", invoices: 1, outstandingMinor: 400_000 }],
  };
};
const invoices = patients.slice(0, 6).map((p, i) => ({
  id: `i-${i + 1}`, number: `INV-2026-${String(301 + i)}`, patientId: p.id, patientName: `${p.givenName} ${p.familyName}`, mrn: p.mrn, currency: "INR",
  status: i === 5 ? "draft" : "issued", totalMinor: 250_000 + i * 75_000, paidMinor: i < 2 || i === 5 ? 0 : 250_000 + i * 75_000 - (i < 4 ? 50_000 : 0),
  balanceMinor: i < 2 || i === 5 ? 250_000 + i * 75_000 : i < 4 ? 50_000 : 0, createdAt: at(-i, 11),
}));
const followUps = patients.slice(0, 4).map((p, i) => ({
  id: `f-${i + 1}`, patientId: p.id, patientName: `${p.givenName} ${p.familyName}`, encounterId: null, description: ["Review after RCT", "Suture removal", "Recheck vision", "Crown fitting"][i]!,
  dueOn: iso(day(i - 1)), assignedTo: null, assignedToName: null, status: "open", overdue: i === 0, completedAt: null, outcome: null,
}));

const patientChart = (id: string) => {
  const p = patients.find((x) => x.id === id) ?? patients[0]!;
  return {
    patient: { ...p, phone: "+91 90000 00001", email: null, createdAt: at(-200, 10), consents: [{ id: "c-1", kind: "treatment", status: "granted", grantedAt: at(-200, 10), grantedByName: "Front desk", withdrawnAt: null, note: null }],
      allergies: [{ id: "al-1", substance: "Penicillin", reaction: "Rash", severity: "moderate", status: "active", recordedAt: at(-100, 10), recordedByName: "Dr. Nisha Inventa" }], mergedIntoId: null, photoUpdatedAt: null },
    appointments: appointments.filter((a) => a.patientId === p.id),
    encounters: [{ id: "e-1", startedAt: at(-14, 10), practitionerName: "Dr. Nisha Inventa", status: "closed", noteStatus: "signed" }, { id: "e-2", startedAt: at(-1, 10), practitionerName: "Dr. Nisha Inventa", status: "open", noteStatus: "draft" }],
    followUps: followUps.filter((f) => f.patientId === p.id), invoices: invoices.filter((i) => i.patientId === p.id), estimates: [],
  };
};

type Json = unknown;
/** Answers for GET requests by path (query string ignored unless a function needs it). */
const expense = { id: "x-1", spentOn: iso(now), category: "Supplies", description: "Gloves and masks", amountMinor: 185_000, currency: "INR", method: "cash", paidTo: "Medi Supplies (synthetic)", createdAt: at(0, 12), createdByName: "Front desk", voided: false, voidReason: null };

export function respond(url: URL, method: string): { status: number; body?: Json } | null {
  const path = url.pathname;
  const general = /^\/api\/specialty\/general\/patients\/([^/]+)\/record$/.exec(path);
  if (general && method === "GET") return { status: 200, body: generalRecord(general[1]!) };
  const q = url.searchParams;
  if (path === "/api/core/subscriptions/quote" && method === "POST") return { status: 200, body: subscriptionQuote() };
  if (method !== "GET") return { status: 200, body: {} };
  const routes: Record<string, () => Json> = {
    "/api/core/identity/me": () => ({ userId: "u-1", subjectId: "synthetic-1", displayName: "Dr. Nisha Inventa", email: null, authenticationMethods: ["pwd", "otp"], multiFactorAuthenticated: true, activeTenantId: "t-1", isPlatformOperator: false }),
    "/api/core/identity/me/tenants": () => [TENANT],
    "/api/core/identity/me/permissions": () => PERMISSIONS,
    "/api/core/navigation": () => [
      { moduleId: "clinicos.core", moduleName: "ClinicOS", kind: "product", app: "admin-web", path: "/clinic", readOnly: false },
      { moduleId: "specialty.dental", moduleName: "Dental", kind: "specialty", app: "admin-web", path: "/clinic/dental", readOnly: false },
      { moduleId: "specialty.general", moduleName: "General practice", kind: "pack", app: "admin-web", path: "/clinic/general", readOnly: false },
    ],
    "/api/core/tenancy/brand": () => ({ displayName: TENANT.name, brandColor: null, hasLogo: false, updatedAt: null, hasCover: false }),
    "/api/core/notifications": () => [],
    "/api/core/subscriptions": () => billingView(),
    "/api/core/tenancy/structure": () => STRUCTURE,
    "/api/core/notifications/unread-count": () => ({ count: 2 }),
    "/api/clinicos/me": () => ({ readPatients: true, register: true, manageConsent: true, managePractitioners: true, manageAppointments: true, writeNotes: true, signNotes: true,
      manageFollowUps: true, manageBilling: true, reports: true, prescribe: true, discount: true, manageMessages: true }),
    "/api/clinicos/reports/summary": () => ({ from: iso(day(-29)), to: iso(now), newPatients: 64, appointments: 310, completed: 288, cancelled: 12, noShows: 10, encounters: 288,
      unsignedNotesOlderThan24Hours: 2, openFollowUps: 9, overdueFollowUps: 3, currency: "INR", invoicedMinor: 41_250_000, collectedMinor: 36_900_000, outstandingMinor: 4_350_000 }),
    "/api/clinicos/reports/analytics": () => analytics(q.get("from") ?? iso(day(-29)), q.get("to") ?? iso(now)),
    "/api/clinicos/appointments": () => appointments,
    "/api/clinicos/practitioners": () => practitioners,
    "/api/clinicos/practitioner-profiles": () => practitioners.map((p, i) => ({ practitionerId: p.id, qualification: ["BDS, MDS (Endodontics)", "B.Optom"][i], bio: "Synthetic profile for the visual tour.", hasPhoto: false, hasSignature: i === 0, updatedAt: null })),
    "/api/clinicos/patients": () => patients,
    "/api/specialty/general/certificates": () => certificates.map((c, i) => ({ ...c, patientId: patients[i]!.id, patientName: `${patients[i]!.givenName} ${patients[i]!.familyName}`, mrn: patients[i]!.mrn })),
    "/api/specialty/general/conditions": () => [{ name: "Hypertension", patients: 38 }, { name: "Type 2 diabetes", patients: 27 }, { name: "Hypothyroidism", patients: 11 }, { name: "Asthma", patients: 6 }],
    "/api/specialty/general/conditions/patients": () => patients.slice(0, 5).map((p, i) => ({ patientId: p.id, patientName: `${p.givenName} ${p.familyName}`, mrn: p.mrn,
      condition: q.get("name") ?? "Hypertension", since: ["2019", "2021", null, "2023", "2018"][i], recordedAt: at(-300 + i * 40, 11),
      lastVitalsAt: i === 4 ? null : at(-(120 - i * 25), 10), lastSystolic: i === 4 ? null : 150 - i * 5, lastDiastolic: i === 4 ? null : 96 - i * 3,
      lastSugarMgDl: i % 2 === 0 && i !== 4 ? 140 - i * 6 : null, lastSugarTiming: i % 2 === 0 && i !== 4 ? "fasting" : null, lastWeightKg: i === 4 ? null : 70 + i * 3 })),
    "/api/clinicos/prescription-templates": () => [
      { id: "rt-1", name: "Viral fever (adult)", advice: "Plenty of fluids and rest. Come back if the fever lasts beyond three days.", items: [
        { medicine: "Paracetamol 650 mg tablet", dose: "1 tablet", frequency: "1-1-1", timing: "After food", duration: "3 days", quantity: "9", instructions: "Only when the temperature is above 100 °F" }] },
      { id: "rt-2", name: "Post-extraction care", advice: "Soft, cold food today. No spitting or straws for 24 hours.", items: [
        { medicine: "Amoxicillin 500 mg capsule", dose: "1 capsule", frequency: "1-0-1", timing: "After food", duration: "5 days", quantity: "10", instructions: null },
        { medicine: "Ibuprofen 400 mg tablet", dose: "1 tablet", frequency: "1-0-1", timing: "After food", duration: "3 days", quantity: "6", instructions: null }] },
    ],
    "/api/clinicos/patient-register": () => ({ total: 412, page: 1, pageSize: 25,
      counts: { all: 412, due: 23, "follow-ups": 9, upcoming: 31, lapsed: 88, new: 64 },
      items: patients.map((p, i) => ({ ...p, phone: i % 4 === 3 ? null : `+91 90000 ${String(10001 + i * 7)}`, registeredAt: day(-200 + i * 9).toISOString(),
        lastVisitAt: i % 5 === 4 ? null : day(-(i * 11 + 3)).toISOString(), nextAppointmentAt: i % 3 === 0 ? day(i + 1).toISOString() : null,
        openFollowUps: i < 4 ? 1 + (i % 2) : 0, overdueFollowUps: i === 1 ? 1 : 0, balanceMinor: i < 6 && i % 2 === 0 ? 125_000 * (i + 1) : 0,
        treatmentConsent: i !== 3, activeAllergies: i === 2 ? 1 : 0, hasPhoto: false })) }),
    "/api/clinicos/follow-ups": () => followUps,
    "/api/clinicos/invoices": () => invoices,
    "/api/clinicos/booking-requests": () => [],
    "/api/clinicos/feedback": () => ({ requested: 42, answered: 31, average: 4.6, stars: { 5: 22, 4: 6, 3: 2, 2: 1, 1: 0 }, recent: [
      { id: "fb-1", patientId: "p-1", patientName: "Aarav Testwala", practitionerName: "Dr. Nisha Inventa", rating: 5, comment: "Painless root canal, very gentle and explained everything.", respondedAt: at(-1, 18) },
      { id: "fb-2", patientId: "p-2", patientName: "Diya Sampleton", practitionerName: "Dr. Arjun Madeup", rating: 4, comment: "Short wait, friendly staff.", respondedAt: at(-2, 19) },
    ] }),
    "/api/clinicos/recalls/lapsed": () => patients.slice(4, 8).map((p, i) => ({ patientId: p.id, name: `${p.givenName} ${p.familyName}`, mrn: p.mrn, lastVisit: iso(day(-200 - i * 30)), visits: 3 + i, hasMobile: i !== 2, mayContact: i !== 3 })),
    "/api/core/setup": () => ({ required: 6, completed: 4, groups: [{ moduleId: "clinicos.core", moduleName: "ClinicOS", steps: [
      { key: "brand", title: "Add your clinic's name and logo", description: "Shown on every printed document.", done: true, href: "/organization/branding", permission: null, detail: null, optional: false },
      { key: "doctors", title: "Add your doctors", description: "With working hours.", done: true, href: "/clinic/practitioners", permission: null, detail: null, optional: false },
      { key: "prices", title: "Set your price list", description: "Treatments and fees.", done: false, href: "/clinic/price-list", permission: null, detail: null, optional: false },
      { key: "booking", title: "Switch on online booking", description: "Patients ask for a time from their phone.", done: false, href: "/clinic/booking", permission: null, detail: null, optional: true },
    ] }] }),
    "/api/core/identity/members": () => MEMBERS,
    "/api/core/identity/roles": () => ROLES,
    "/api/core/identity/permissions": () => [],
    "/api/core/tenancy/sites": () => [{ id: "s-1", organizationId: "o-1", code: "MAIN", name: "Main clinic", timeZone: "Asia/Kolkata" }],
    "/api/core/modules": () => MODULES,
    "/api/core/licensing/entitlements": () => ENTITLEMENTS,
    "/api/core/configuration/effective": () => SETTINGS,
    "/api/core/configuration/definitions": () => DEFINITIONS,
    "/api/core/configuration/drafts": () => DRAFTS,
    "/api/core/configuration/snapshots": () => [{ version: 1, createdAt: at(-40, 10), createdBy: "u-1", draftId: "dr-0", rolledBackTo: null, entryCount: 3 }, { version: 2, createdAt: at(-6, 16), createdBy: "u-1", draftId: "dr-3", rolledBackTo: null, entryCount: 4 }],
    "/api/core/configuration/forms": () => [{ code: "dental-finding", title: "Tooth-finding form", version: 2, source: "template", createdAt: at(-40, 10) }],
    "/api/core/configuration/workflows": () => [{ code: "sop-approval", title: "SOP approval", version: 1, source: "template", createdAt: at(-40, 10) }],
    "/api/core/audit/events": () => AUDIT,
    "/api/core/documents/": () => [
      { id: "doc-1", title: "Sterilisation SOP", classification: "none", currentVersion: 3, createdAt: at(-30, 10) },
      { id: "doc-2", title: "Consent form template", classification: "pii", currentVersion: 1, createdAt: at(-12, 11) },
      { id: "doc-3", title: "Lab reference ranges", classification: "none", currentVersion: 2, createdAt: at(-8, 9) },
      { id: "doc-4", title: "Referral letter sample (synthetic)", classification: "phi", currentVersion: 1, createdAt: at(-2, 16) },
    ],
    "/api/core/workflows/instances": () => WORKFLOWS,
    "/api/core/workflows/overdue": () => WORKFLOWS.filter((w) => w.overdue),
    "/api/core/configuration/workflows/": () => [{ code: "sop-approval", title: "SOP approval", version: 1, source: "template", createdAt: at(-40, 10) }],
    "/api/clinicos/practitioners/candidates": () => [],
    "/api/clinicos/patients/p-1/signatures": () => [],
    "/api/clinicos/calendar": () => {
      const monday = day(-((now.getDay() + 6) % 7));
      return { weekStart: iso(monday), timeZone: "Asia/Kolkata", days: Array.from({ length: 7 }, (_, i) => iso(day(i - ((now.getDay() + 6) % 7)))),
        practitioners: practitioners.map((p) => ({ id: p.id, displayName: p.displayName, specialty: p.specialty, sessions: [1, 2, 3, 4, 5, 6].map((w) => ({ weekday: w, starts: "09:00", ends: "18:00" })), timeOff: [] })),
        appointments };
    },
    "/api/clinicos/stock/items": () => [
      { id: "s-1", name: "Composite resin A2", category: "consumable", unit: "syringe", sku: null, quantity: 3, reorderLevel: 5, costMinor: 85_000, active: true, low: true, updatedAt: at(-1, 10) },
      { id: "s-2", name: "Lignocaine 2% cartridges", category: "medicine", unit: "box", sku: null, quantity: 12, reorderLevel: 4, costMinor: 120_000, active: true, low: false, updatedAt: at(-3, 10) },
    ],
    "/api/clinicos/stock": () => [
      { id: "s-1", name: "Composite resin A2", category: "Consumable", unit: "syringe", quantity: 3, reorderLevel: 5, active: true, updatedAt: at(-1, 10) },
      { id: "s-2", name: "Lignocaine 2% cartridges", category: "Medicine", unit: "box", quantity: 12, reorderLevel: 4, active: true, updatedAt: at(-3, 10) },
    ],
    "/api/clinicos/expenses": () => [expense],
    "/api/clinicos/day-close": () => ({ day: iso(now), currency: "INR", expensesMinor: 185_000, cashExpensesMinor: 185_000, expectedCashMinor: 1_065_000, closing: null,
      collections: { timeZone: "Asia/Kolkata", receivedMinor: 2_150_000, refundedMinor: 0, netMinor: 2_150_000, receipts: 9, creditNotes: 0,
        methods: [{ method: "cash", receivedMinor: 1_250_000, refundedMinor: 0, count: 5 }, { method: "upi", receivedMinor: 650_000, refundedMinor: 0, count: 3 }, { method: "card", receivedMinor: 250_000, refundedMinor: 0, count: 1 }] },
      expenses: [expense] }),
    "/api/clinicos/instalments/due": () => [],
    "/api/clinicos/preferences": () => ({ currency: "INR", paperSize: "A4", estimateValidDays: 30, appointmentMinutes: 15 }),
    "/api/clinicos/estimates": () => [],
    "/api/clinicos/price-list": () => [{ id: "pi-1", code: "RCT", name: "Root canal treatment", category: "Endodontics", priceMinor: 600_000, active: true }],
  };
  const patientMatch = /^\/api\/clinicos\/patients\/(p-\d+)$/.exec(path);
  if (patientMatch) return { status: 200, body: patientChart(patientMatch[1]!) };
  if (/^\/api\/public\/clinics\/sunrise\/feedback\//.test(path)) return { status: 200, body: { clinicName: TENANT.name, hasLogo: false, brandColor: null, practitionerName: "Dr. Nisha Inventa", answered: false, expired: false } };
  if (path === "/api/public/clinics/sunrise/booking") {
    return { status: 200, body: { clinicName: TENANT.name, address: "12 Example Road, Pune", phone: "+91 20 0000 0000", hasLogo: false, timeZone: "Asia/Kolkata", slotMinutes: 15, hasCover: false, brandColor: null,
      practitioners: practitioners.map((p, i) => ({ id: p.id, name: p.displayName, specialty: p.specialty, qualification: ["BDS, MDS", "B.Optom"][i], bio: "Synthetic profile.", hasPhoto: false })),
      days: [0, 1, 2].flatMap((o) => practitioners.map((p) => ({ day: iso(day(o + 1)), practitionerId: p.id, slots: [at(o + 1, 10), at(o + 1, 10, 30), at(o + 1, 11, 15), at(o + 1, 16)] }))) } };
  }
  const hit = routes[path];
  return hit ? { status: 200, body: hit() } : null;
}

// ---------- general practice (synthetic readings) ----------
const vital = (i: number, daysAgo: number, sys: number, dia: number, pulse: number, temp: number, spo2: number, weight: number, sugar: number | null, flags: string[]) => ({
  id: `v-${i}`, takenAt: at(-daysAgo, 10, 15), recordedAt: at(-daysAgo, 10, 16), recordedByName: "Nurse Kavya Placeholder", encounterId: null,
  systolic: sys, diastolic: dia, pulse, temperature: temp, temperatureUnit: "F", respiratoryRate: 16, spo2, weightKg: weight, heightCm: 170, bmi: Math.round(weight / 2.89 * 10) / 10,
  bloodSugarMgDl: sugar, sugarTiming: sugar === null ? null : "fasting", note: null, correctsId: null, correctionReason: null, superseded: false, flags,
});
const certificates = [
  { id: "c-1", number: "MC-2026-0012", kind: "sick-leave", examinedOn: iso(day(-2)), fromDate: iso(day(-2)), toDate: iso(day(0)), days: 3, condition: "acute viral fever", purpose: null, body: null,
    remarks: null, signedAt: at(-2, 11), signedByName: "Dr. Nisha Inventa", signatureMeaning: "Certified", status: "signed", voidReason: null, voidedAt: null },
  { id: "c-2", number: "MC-2026-0011", kind: "fitness", examinedOn: iso(day(-6)), fromDate: iso(day(-5)), toDate: null, days: null, condition: null, purpose: "joining a new job", body: null,
    remarks: null, signedAt: at(-6, 12), signedByName: "Dr. Nisha Inventa", signatureMeaning: "Certified", status: "signed", voidReason: null, voidedAt: null },
];
function generalRecord(id: string) {
  const p = patients.find((x) => x.id === id) ?? patients[0]!;
  return {
    patientId: p.id, patientName: `${p.givenName} ${p.familyName}`, mrn: p.mrn, ageYears: 2026 - Number(p.dateOfBirth.slice(0, 4)), sex: p.sex,
    vitals: [vital(3, 3, 134, 86, 76, 101.2, 97, 79.8, 112, ["temperature"]), vital(2, 45, 142, 90, 78, 98.2, 98, 81.0, 124, ["bp-high"]), vital(1, 90, 148, 94, 82, 98.4, 98, 82.5, 132, ["bp-high", "sugar-high"])],
    certificates: [{ ...certificates[0]!, patientId: p.id }], canRecordVitals: true, canSignCertificates: true, canEditConditions: true,
    conditions: [
      { id: "cd-1", name: "Hypertension", since: "2021", note: "On treatment from the clinic", status: "active", recordedAt: at(-90, 10, 20), recordedByName: "Dr. Nisha Inventa", changedAt: null, changedByName: null, changeReason: null },
      { id: "cd-2", name: "Type 2 diabetes", since: null, note: null, status: "active", recordedAt: at(-90, 10, 21), recordedByName: "Dr. Nisha Inventa", changedAt: null, changedByName: null, changeReason: null },
      { id: "cd-3", name: "Acute bronchitis", since: null, note: null, status: "resolved", recordedAt: at(-200, 11), recordedByName: "Dr. Nisha Inventa", changedAt: at(-180, 11), changedByName: "Dr. Nisha Inventa", changeReason: null },
    ],
  };
}

// Plan & billing: draft catalog prices (paise), an active subscription with one paid and one open invoice.
const CATALOG = {
  currency: "INR", taxName: "GST", taxPercent: 18, yearlyMonthsCharged: 10, graceDays: 7, note: "Draft prices",
  plans: [
    { code: "clinic-starter", name: "Clinic Starter", description: "Patients, appointments, notes and billing for one clinic.", monthlyPerLocationMinor: 99_900, includedUsersPerLocation: 3, extraUserMonthlyMinor: 19_900, features: ["CLINICOS:core"] },
    { code: "clinic-professional", name: "Clinic Professional", description: "Everything in Starter plus the AI assistant (drafts for a human to approve).", monthlyPerLocationMinor: 249_900, includedUsersPerLocation: 10, extraUserMonthlyMinor: 14_900, features: ["CLINICOS:core", "AI:assistant"] },
    { code: "quality", name: "Quality & Compliance", description: "Documents, SOPs, audits and corrective actions.", monthlyPerLocationMinor: 499_900, includedUsersPerLocation: 15, extraUserMonthlyMinor: 24_900, features: ["CAREOPS:quality"] },
  ],
  addOns: [
    { feature: "GENERAL:pack", name: "General practice pack", description: "Vitals, growth, certificates.", monthlyPerLocationMinor: 49_900, requires: ["CLINICOS:core"] },
    { feature: "DENTAL:pack", name: "Dental pack", description: "Tooth chart and treatment plans.", monthlyPerLocationMinor: 79_900, requires: ["CLINICOS:core"] },
    { feature: "VISION:pack", name: "Vision pack", description: "Refraction and spectacle prescriptions.", monthlyPerLocationMinor: 79_900, requires: ["CLINICOS:core"] },
    { feature: "AI:assistant", name: "AI assistant", description: "Drafts notes, letters and summaries for review.", monthlyPerLocationMinor: 149_900, requires: [] },
    { feature: "CAREOPS:quality", name: "Quality & Compliance", description: "Documents, SOPs and audits.", monthlyPerLocationMinor: 299_900, requires: [] },
  ],
};
const quote = (period: string, lines: [string, string, string, number, number][]) => {
  const subtotal = lines.reduce((a, l) => a + l[3] * l[4], 0);
  const tax = Math.round(subtotal * 0.18);
  return { currency: "INR", period, lines: lines.map(([kind, code, description, quantity, unit]) => ({ kind, code, description, quantity, unitMinor: unit, amountMinor: quantity * unit })), subtotalMinor: subtotal, taxName: "GST", taxPercent: 18, taxMinor: tax, totalMinor: subtotal + tax };
};
const renewal = () => quote("monthly", [["plan", "clinic-professional", "Clinic Professional", 1, 249_900], ["add-on", "DENTAL:pack", "Dental pack", 1, 79_900]]);
function subscriptionQuote() {
  return { dueNow: null, nextRenewal: renewal(), added: [], removedAtRenewal: ["GENERAL:pack"], planAtRenewal: null, periodAtRenewal: null };
}
function billingView() {
  return {
    catalog: CATALOG,
    subscription: {
      id: "s-1", planCode: "clinic-professional", planName: "Clinic Professional", period: "monthly", status: "payment-due", currentPeriodStart: at(-12, 0), currentPeriodEnd: at(18, 0),
      cancelAtPeriodEnd: false, planAtRenewal: null, periodAtRenewal: null,
      addOns: [{ feature: "DENTAL:pack", name: "Dental pack", addedAt: at(-3, 10), removedAtRenewal: false }, { feature: "GENERAL:pack", name: "General practice pack", addedAt: at(-12, 10), removedAtRenewal: true }],
      nextRenewal: renewal(),
    },
    usage: { locations: 1, users: 6 },
    invoices: [
      { id: "si-2", number: "SUB-2026-0002", kind: "change", periodStart: at(-3, 10), periodEnd: at(18, 0), issuedAt: at(-3, 10), dueAt: at(4, 10), quote: quote("monthly", [["add-on", "DENTAL:pack", "Dental pack (rest of period)", 1, 55_930]]), status: "open", paidAt: null, paymentMethod: null, paymentReference: null },
      { id: "si-1", number: "SUB-2026-0001", kind: "new", periodStart: at(-12, 0), periodEnd: at(18, 0), issuedAt: at(-12, 9), dueAt: at(-5, 9), quote: quote("monthly", [["plan", "clinic-professional", "Clinic Professional", 1, 249_900], ["add-on", "GENERAL:pack", "General practice pack", 1, 49_900]]), status: "paid", paidAt: at(-12, 9, 5), paymentMethod: "simulated", paymentReference: "SIM-4F2A9C" },
    ],
    simulatedPayments: true, canManage: true,
  };
}

// Organization structure: two organizations, three sites, departments with recognisable names.
const STRUCTURE = {
  organizations: [{ id: "o-1", name: "Sunrise Dental & Eye Care" }, { id: "o-2", name: "Sunrise Diagnostics LLP" }],
  sites: [
    { id: "s-1", organizationId: "o-1", code: "MAIN", name: "Sunrise main clinic", timeZone: "Asia/Kolkata" },
    { id: "s-2", organizationId: "o-1", code: "EYE", name: "Sunrise eye centre", timeZone: "Asia/Kolkata" },
    { id: "s-3", organizationId: "o-2", code: "LAB-01", name: "Central lab", timeZone: "Asia/Dubai" },
  ],
  departments: [
    { id: "d-1", siteId: "s-1", name: "OPD" }, { id: "d-2", siteId: "s-1", name: "Dental surgery" }, { id: "d-3", siteId: "s-1", name: "Reception" },
    { id: "d-4", siteId: "s-1", name: "Pharmacy" }, { id: "d-5", siteId: "s-1", name: "Billing" },
    { id: "d-6", siteId: "s-2", name: "Optometry" }, { id: "d-7", siteId: "s-2", name: "Eye OT" },
    { id: "d-8", siteId: "s-3", name: "Laboratory" }, { id: "d-9", siteId: "s-3", name: "Radiology" }, { id: "d-10", siteId: "s-3", name: "Sample collection" },
  ],
};

// Members & roles: invented people (example.invalid addresses), one suspended.
const MEMBERS = [
  { userId: "u-1", displayName: "Dr. Nisha Inventa", email: "nisha@example.invalid", status: "active", roles: ["tenant-admin"] },
  { userId: "u-2", displayName: "Dr. Arjun Placeholder", email: "arjun@example.invalid", status: "active", roles: ["doctor"] },
  { userId: "u-3", displayName: "Front Desk Synthetic", email: "desk@example.invalid", status: "active", roles: ["front-desk"] },
  { userId: "u-4", displayName: "Meera Sampleton", email: "meera@example.invalid", status: "active", roles: ["front-desk", "accounts"] },
  { userId: "u-5", displayName: "Kabir Testwala", email: "kabir@example.invalid", status: "suspended", roles: ["doctor"] },
  { userId: "u-6", displayName: "Ritu Mockford", email: "ritu@example.invalid", status: "active", roles: [] },
];
const ROLES = [
  { id: "r-1", code: "accounts", name: "Accounts", isSystem: false, permissions: ["clinicos.billing.manage", "clinicos.reports.read", "core.subscriptions.read"] },
  { id: "r-2", code: "doctor", name: "Doctor", isSystem: false, permissions: ["clinicos.patients.read", "clinicos.notes.write", "clinicos.notes.sign", "specialty.dental.chart.read", "core.documents.files.read", "ai.assistant.use"] },
  { id: "r-3", code: "front-desk", name: "Front desk", isSystem: false, permissions: ["clinicos.patients.read", "clinicos.patients.register", "clinicos.appointments.manage", "clinicos.billing.manage"] },
  { id: "r-4", code: "tenant-admin", name: "Administrator", isSystem: true, permissions: [] },
];

// Modules, licences and configuration.
const MODULES = [
  { id: "core.identity", displayName: "Identity", kind: "platform", version: "0.2.0", enabled: true, state: "Active", reasons: [], licenseFeature: null },
  { id: "core.tenancy", displayName: "Tenancy", kind: "platform", version: "0.1.1", enabled: true, state: "Active", reasons: [], licenseFeature: null },
  { id: "core.audit", displayName: "Audit", kind: "platform", version: "0.1.0", enabled: true, state: "Active", reasons: [], licenseFeature: null },
  { id: "clinicos.core", displayName: "ClinicOS", kind: "product", version: "1.0.0", enabled: true, state: "Active", reasons: [], licenseFeature: "CLINICOS:core" },
  { id: "careops.quality", displayName: "CareOps Quality", kind: "product", version: "0.3.0", enabled: false, state: "Inactive", reasons: [{ code: "NO_LICENSE", message: "Not licensed: add it in Plan & billing." }], licenseFeature: "CAREOPS:quality" },
  { id: "specialty.dental", displayName: "Dental pack", kind: "pack", version: "0.4.0", enabled: true, state: "Active", reasons: [], licenseFeature: "DENTAL:pack" },
  { id: "specialty.vision", displayName: "Eye clinic pack", kind: "pack", version: "0.4.0", enabled: true, state: "ReadOnly", reasons: [{ code: "LICENSE_EXPIRED", message: "Licence ended: records stay readable." }], licenseFeature: "VISION:pack" },
  { id: "specialty.general", displayName: "General practice pack", kind: "pack", version: "0.2.0", enabled: false, state: "Inactive", reasons: [{ code: "NOT_ENABLED", message: "Licensed but switched off." }], licenseFeature: "GENERAL:pack" },
  { id: "ai.assistant", displayName: "AI assistant", kind: "ai", version: "0.2.0", enabled: true, state: "Active", reasons: [], licenseFeature: "AI:assistant" },
];
const ENTITLEMENTS = [
  { feature: "CLINICOS:core", state: "Active", validFrom: at(-12, 0), validTo: at(25, 0), graceDays: 7, source: "subscription" },
  { feature: "DENTAL:pack", state: "Active", validFrom: at(-12, 0), validTo: at(9, 0), graceDays: 7, source: "subscription" },
  { feature: "AI:assistant", state: "Active", validFrom: at(-60, 0), validTo: null, graceDays: 0, source: "trial" },
  { feature: "VISION:pack", state: "ReadOnly", validFrom: at(-80, 0), validTo: at(-10, 0), graceDays: 7, source: "subscription" },
  { feature: "GENERAL:pack", state: "Active", validFrom: at(-30, 0), validTo: at(150, 0), graceDays: 7, source: "manual" },
];
const trace = (value: string, steps: [string, string, string, string | null][]) => steps.map(([scope, scopeKey, effect, v]) => ({ scope, scopeKey, effect, value: v ?? value }));
const SETTINGS = [
  { key: "billing.currency", value: "INR", source: "Country", sourceKey: "IN", lockedAt: null, problems: [], trace: trace("INR", [["Default", "", "default", "USD"], ["Country", "IN", "set", "INR"]]) },
  { key: "billing.tax.percent", value: 18, source: "Country", sourceKey: "IN", lockedAt: "Country", problems: [], trace: trace("18", [["Default", "", "default", "0"], ["Country", "IN", "set and locked", "18"]]) },
  { key: "billing.invoice.prefix", value: "SUN", source: "Organization", sourceKey: "*", lockedAt: null, problems: [], trace: trace("SUN", [["Default", "", "default", "INV"], ["Organization", "*", "set", "SUN"]]) },
  { key: "booking.enabled", value: true, source: "Organization", sourceKey: "*", lockedAt: null, problems: [], trace: trace("true", [["Default", "", "default", "false"], ["Organization", "*", "set", "true"]]) },
  { key: "booking.slot.minutes", value: 15, source: "Site", sourceKey: "MAIN", lockedAt: null, problems: [], trace: trace("15", [["Default", "", "default", "20"], ["Industry", "dental", "set", "30"], ["Site", "MAIN", "set", "15"]]) },
  { key: "documents.paper.size", value: "A4", source: "Country", sourceKey: "IN", lockedAt: null, problems: [], trace: trace("A4", [["Default", "", "default", "Letter"], ["Country", "IN", "set", "A4"]]) },
  { key: "ai.assistant.enabled", value: true, source: "Organization", sourceKey: "*", lockedAt: null, problems: [], trace: trace("true", [["Default", "", "default", "false"], ["Organization", "*", "set", "true"]]) },
];
const DEFINITIONS = [
  { key: "billing.currency", type: "String", description: "Currency for prices and invoices", default: "USD", options: ["INR", "USD", "EUR", "AED"], allowedScopes: ["Country", "Organization"] },
  { key: "billing.tax.percent", type: "Decimal", description: "Tax rate on invoices", default: 0, allowedScopes: ["Country", "Organization"], unit: "%" },
  { key: "billing.invoice.prefix", type: "String", description: "Prefix of invoice numbers", default: "INV", allowedScopes: ["Organization", "Site"] },
  { key: "booking.enabled", type: "Boolean", description: "Online booking page is open", default: false, allowedScopes: ["Organization", "Site"] },
  { key: "booking.slot.minutes", type: "Integer", description: "Length of a bookable slot", default: 20, min: 5, max: 120, allowedScopes: ["Industry", "Organization", "Site"], unit: "min" },
  { key: "documents.paper.size", type: "String", description: "Paper size for printed documents", default: "Letter", options: ["A4", "A5", "Letter"], allowedScopes: ["Country", "Organization", "Site"] },
  { key: "ai.assistant.enabled", type: "Boolean", description: "AI assistant drafts are offered", default: false, allowedScopes: ["Organization", "Role"] },
];
const DRAFTS = [
  { id: "dr-5", baseVersion: 2, summary: "Shorter slots at the eye centre", status: "draft", entries: [{ key: "booking.slot.minutes", scope: "Site", scopeKey: "EYE", value: 10 }], createdAt: at(0, 9), createdBy: "u-1", approvedBy: null },
  { id: "dr-4", baseVersion: 2, summary: "Print prescriptions on A5", status: "approved", entries: [{ key: "documents.paper.size", scope: "Organization", scopeKey: "*", value: "A5" }], createdAt: at(-1, 15), createdBy: "u-1", approvedBy: "u-2" },
  { id: "dr-3", baseVersion: 1, summary: "Open online booking", status: "published", entries: [{ key: "booking.enabled", scope: "Organization", scopeKey: "*", value: true }, { key: "booking.slot.minutes", scope: "Site", scopeKey: "MAIN", value: 15 }], createdAt: at(-6, 15), createdBy: "u-1", approvedBy: "u-2" },
];

// Audit trail and workflow items.
const AUDIT = [
  { seq: 212, occurredAt: at(0, 11, 42), actorUserId: "u-3", action: "clinicos.patient.registered", resourceType: "patient", resourceId: "p-7f2a91c0", outcome: "success", details: "{}", hash: "h" },
  { seq: 211, occurredAt: at(0, 11, 5), actorUserId: "u-2", action: "clinicos.note.signed", resourceType: "note", resourceId: "n-55d1e2aa", outcome: "success", details: "{}", hash: "h" },
  { seq: 210, occurredAt: at(0, 10, 31), actorUserId: "u-6", action: "core.configuration.draft.approve", resourceType: "draft", resourceId: "dr-4", outcome: "denied", details: "{}", hash: "h" },
  { seq: 209, occurredAt: at(0, 9, 58), actorUserId: "u-1", action: "core.tenancy.site.created", resourceType: "site", resourceId: "s-3c8e2f10", outcome: "success", details: "{}", hash: "h" },
  { seq: 208, occurredAt: at(-1, 17, 20), actorUserId: "u-1", action: "core.identity.role.assigned", resourceType: "user", resourceId: "u-4", outcome: "success", details: "{}", hash: "h" },
  { seq: 207, occurredAt: at(-1, 16, 2), actorUserId: "u-4", action: "clinicos.invoice.issued", resourceType: "invoice", resourceId: "i-0912ab33", outcome: "success", details: "{}", hash: "h" },
  { seq: 206, occurredAt: at(-1, 12, 40), actorUserId: "u-1", action: "core.tenancy.data.exported", resourceType: "tenant", resourceId: "t-1", outcome: "success", details: "{}", hash: "h" },
  { seq: 205, occurredAt: at(-1, 9, 15), actorUserId: null, action: "core.subscriptions.renewal.issued", resourceType: "invoice", resourceId: "si-3", outcome: "success", details: "{}", hash: "h" },
];
const wf = (id: string, subjectId: string, state: string, dueDays: number | null, overdue = false, completed = false) => ({
  id, definitionCode: "sop-approval", definitionVersion: 1, subjectType: "sop", subjectId, state, completed, stateEnteredAt: at(-2, 9),
  dueAt: dueDays === null ? null : at(dueDays, 17), overdue, createdAt: at(-5, 9), managedBy: null, subjectLink: null,
});
const WORKFLOWS = [
  wf("w-1", "SOP-014 Sterilisation", "in-review", -1, true), wf("w-2", "SOP-021 Waste handling", "in-review", 2),
  wf("w-3", "SOP-022 Hand hygiene", "draft", 5), wf("w-4", "SOP-030 Emergency kit", "awaiting-signature", 1),
  wf("w-5", "SOP-002 Opening checks", "approved", null, false, true),
];
