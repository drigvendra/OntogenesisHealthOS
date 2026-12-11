# Pricing and packaging (draft for the owner)

> **Every price here is a placeholder for building and testing.** The owner sets the real prices before any
> customer sees them. The live catalog is `modules/core-subscriptions/src/HealthOS.Core.Subscriptions/catalog.json`
> (amounts in paise); this page explains it. Payments are **simulated**. No payment gateway is connected (ADR-0009).

## How a bill is worked out
Every product is a module. An organization picks **one plan**, adds the **modules** it wants, and pays:

```
plan price × locations
+ each added module × locations
+ extra users × extra-user price      (users above "included per location" × locations)
= subtotal, + GST 18 % = total        (yearly: 10 months charged for 12)
```

- **Locations** are the organization's sites (at least 1). **Users** are active members.
- **Adding** a module or moving to a dearer plan takes effect **at once**. An invoice covers the rest of the
  current period, prorated by the day. The module is switched on when that invoice is paid.
- **Removing** a module, moving to a cheaper plan or changing monthly/yearly takes effect **at the next renewal**.
  Nothing is refunded part-way through a period.
- **After a period ends unpaid** the licence has 7 grace days and then 30 read-only days. Records are never
  deleted for non-payment, and the organization can always export its data.
- **Cancelling** keeps everything working to the end of the paid period. After that the licences lapse to
  read-only.

## Draft plans
| Plan | Per location / month | Users included per location | Extra user / month | Includes |
|---|---|---|---|---|
| Clinic Starter | ₹999 | 3 | ₹199 | ClinicOS |
| Clinic Professional | ₹2,499 | 10 | ₹149 | ClinicOS + AI assistant |
| CareOps Quality | ₹4,999 | 15 | ₹249 | SOPs and controlled documents, CAPA, training |

## Draft modules (add-ons)
| Module | Per location / month | Needs |
|---|---|---|
| General practice pack | ₹499 | ClinicOS |
| Dental pack | ₹799 | ClinicOS |
| Eye clinic pack | ₹799 | ClinicOS |
| AI assistant | ₹1,499 | — |
| CareOps Quality | ₹2,999 | — |
| ClinicOS (on a non-clinic plan) | ₹1,999 | — |
| MedTechOS (equipment) | ₹1,999 | — |

The "Needs" column is not typed by hand. It is read from each module's manifest dependencies, so a pack cannot be
sold without the product it extends.

## Decisions for the owner
1. Real prices, and whether they are per location, per bed (hospitals) or per user.
2. Whether the AI tiers below are included in a plan or always charged separately.
3. Whether yearly billing should give 2 free months (as drafted) or a different discount.
4. The payment gateway and merchant account (e.g. Razorpay, Cashfree or Stripe India), and who issues GST invoices.
   Invoices produced today are simulations, **not tax invoices**.
5. Pricing for hospitals (HospitalOS, spec M10). The likely form is a per-bed base price plus departments as
   modules.

## AI-first roadmap (premium features)
What exists today: the AI gateway with budgets, metering and audit, and the knowledge assistant. The assistant
answers from the organization's own documents, gives sources and produces **drafts a person approves**. It runs on
the deterministic **fake provider only**. Connecting a real model is an owner and legal decision (ADR-0005,
`docs/ai/`). Everything below is **planned**, not built.

Every feature keeps the hard rule **AI drafts, a person signs**. Nothing AI-generated becomes final, gets sent to
a patient, prescribes or changes configuration without an authorised human approving it.

| Tier (draft) | Feature | What it does | Where |
|---|---|---|---|
| AI assistant | Visit note drafting | Turns the doctor's short notes or dictation into a structured visit note for review | ClinicOS |
| AI assistant | Patient-friendly summaries | Plain-language visit summary and aftercare in English or Hindi, for the doctor to approve before sending | ClinicOS |
| AI assistant | Letters and certificates | Drafts referral letters and fitness or medical certificates from the record | ClinicOS packs |
| AI assistant | Ask your documents | Answers staff questions from the clinic's own SOPs and price lists, with sources (exists, fake provider) | Core |
| AI Pro | Front-desk copilot | Suggests the next slots, recall lists and follow-up messages; staff send them | ClinicOS |
| AI Pro | Revenue insights | Explains changes in collections, no-shows and dues in plain language from the reports | ClinicOS |
| AI Pro | Inventory forecasting | Predicts stock-outs from usage and suggests reorder quantities | ClinicOS |
| AI Pro | SOP generator | Drafts SOPs, work instructions and checklists from a template and the site's context. Released only through document control | CareOps |
| AI Pro | CAPA assistant | Suggests root-cause questions and corrective actions for a deviation; a quality reviewer decides | CareOps |
| AI Hospital | Discharge summary drafting | Builds a discharge summary from the stay's notes, results and medicines for the treating doctor | HospitalOS |
| AI Hospital | Shift handover | Summarises each ward patient's last shift for the incoming nurse | HospitalOS |
| AI Hospital | Coding and claims helper | Suggests diagnosis and procedure codes and checks a claim pack for gaps; a coder confirms | HospitalOS |
| AI Hospital | Audit readiness | Checks documents and records against the organization's own checklist and lists gaps (no compliance claims) | CareOps |

**Metering.** Each AI tier has a monthly allowance of AI requests per location. The gateway already meters and
budgets requests. Use above the allowance would be priced per 1,000 requests once a real provider's cost is
known.
