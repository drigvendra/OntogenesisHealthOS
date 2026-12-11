# ADR-0009: Self-service subscriptions with simulated payments

- **Status:** Proposed
- **Date:** 2026-12-11

## Context
The owner wants every feature to be plug-and-play: an organization adds or removes modules and its price changes
to match. Licences (`core.licensing`) and module enablement (`core.modules`) already exist, but before this ADR
they were set by hand by the platform operator. A payment gateway needs a merchant account and the owner's
decision, so it comes only after the whole system has been tested.

## Decision
1. A platform module **`core.subscriptions`** owns plans, add-ons, subscriptions, items and invoices in its own
   schema `core_subscriptions`. It has RLS per tenant, and the platform scope can read. Paid and void invoices are
   final: a trigger blocks later changes and the app role cannot delete.
2. The **catalog** is a versioned file embedded in the module (`catalog.json`, draft prices, INR, GST 18 %). Prices
   are per location and month, plus extra users above an included number. A yearly period charges 10 months.
   Which add-ons need which licence is **derived from module manifests**, not maintained by hand.
3. **Clinic administrators manage their own plan** (`core.subscriptions.manage`, requires MFA when MFA is on).
   Other staff only read it. The platform operator sees an overview of every organization
   (`core.subscriptions.overview.read`).
4. Additions and upgrades apply now with a **prorated** invoice for the rest of the period, measured in whole
   days. Removals, downgrades and period changes apply **at renewal**. No partial refunds.
5. **Paying an invoice extends licences** to the period end plus 7 grace days, followed by 30 read-only days.
   Licences are never shortened by this path. Paying also enables the newly covered modules. A background worker
   (and every billing view) issues renewal invoices and ends cancelled subscriptions.
6. **Payments are simulated** behind `Subscriptions:SimulatedPayments`. The API refuses to start with it enabled
   in Production. A payment gateway will plug in at the same point (invoice → paid). It is a separate decision and
   needs the owner's approval.

## Consequences
- Organizations can try the full add/remove/upgrade/cancel cycle end to end without moving money.
- Simulated invoices are **not tax invoices**. GST invoicing, credit notes and refunds come with the gateway.
- Changing a price means changing the catalog file and deploying it. An editable price book is future work if
  the owner needs it.
- When a licence expires, data stays readable (licensing's read-only mode) and exportable. Non-payment never
  deletes data.
