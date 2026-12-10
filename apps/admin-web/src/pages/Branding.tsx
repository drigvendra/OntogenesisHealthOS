import { Alert, Badge, Button, Card, HelpPanel, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { Image as ImageIcon, ImageUp, Palette, Stamp, Trash2 } from "lucide-react";
import { useEffect, useState } from "react";
import { api, put } from "../api";
import { QueryState, shrinkPhoto, SubmitError, uploadImage, useApi, useSubmit } from "../common";

export interface BrandProfile {
  displayName: string; legalName: string | null; addressLine1: string | null; addressLine2: string | null; city: string | null; state: string | null;
  postalCode: string | null; countryCode: string; phone: string | null; email: string | null; website: string | null; taxId: string | null; taxIdLabel: string;
  registrationNumber: string | null; brandColor: string | null; documentFooter: string | null; timeZone: string; hasLogo: boolean; saved: boolean; updatedAt: string | null; hasCover?: boolean;
}

const PROFILE = "/api/core/tenancy/profile";
const LOGO = `${PROFILE}/logo`;

/** Indian states and union territories, for the address (GST place of supply uses the same names). */
const IN_STATES = [
  "Andaman and Nicobar Islands", "Andhra Pradesh", "Arunachal Pradesh", "Assam", "Bihar", "Chandigarh", "Chhattisgarh", "Dadra and Nagar Haveli and Daman and Diu",
  "Delhi", "Goa", "Gujarat", "Haryana", "Himachal Pradesh", "Jammu and Kashmir", "Jharkhand", "Karnataka", "Kerala", "Ladakh", "Lakshadweep", "Madhya Pradesh",
  "Maharashtra", "Manipur", "Meghalaya", "Mizoram", "Nagaland", "Odisha", "Puducherry", "Punjab", "Rajasthan", "Sikkim", "Tamil Nadu", "Telangana", "Tripura",
  "Uttar Pradesh", "Uttarakhand", "West Bengal",
];

type Form = Record<Exclude<keyof BrandProfile, "hasLogo" | "hasCover" | "saved" | "updatedAt" | "taxIdLabel">, string>;

const toForm = (p: BrandProfile): Form => ({
  displayName: p.displayName, legalName: p.legalName ?? "", addressLine1: p.addressLine1 ?? "", addressLine2: p.addressLine2 ?? "", city: p.city ?? "",
  state: p.state ?? "", postalCode: p.postalCode ?? "", countryCode: p.countryCode, phone: p.phone ?? "", email: p.email ?? "", website: p.website ?? "",
  taxId: p.taxId ?? "", registrationNumber: p.registrationNumber ?? "", brandColor: p.brandColor ?? "#1D4ED8", documentFooter: p.documentFooter ?? "", timeZone: p.timeZone,
});

/** Ready-made colour themes (each is strong enough for white text on buttons in both light and dark mode). */
const THEMES = [
  { name: "Teal", color: "#0F766E" }, { name: "Ocean", color: "#0369A1" }, { name: "Royal", color: "#4338CA" }, { name: "Plum", color: "#7E22CE" },
  { name: "Rose", color: "#BE123C" }, { name: "Saffron", color: "#C2410C" }, { name: "Forest", color: "#15803D" }, { name: "Charcoal", color: "#334155" },
];

export function BrandingPage() {
  const profile = useApi<BrandProfile>(PROFILE);
  const [form, setForm] = useState<Form | null>(null);
  const [logoVersion, setLogoVersion] = useState(0);
  useEffect(() => { if (profile.data && !form) setForm(toForm(profile.data)); }, [profile.data, form]);
  const s = useSubmit([PROFILE], "Organization profile saved");
  const p = profile.data;

  return (
    <div className="space-y-6">
      <PageHeader icon={<Stamp />} tone="rose" illustration="welcome" tips={["Your name, address and GSTIN on every document", "Upload your logo", "Pick a colour theme for the whole app"]} title="Branding & documents"
        description="How your organization appears on invoices, receipts, visit summaries and other printed documents." />
      <QueryState error={profile.error} isPending={profile.isPending} label="organization profile" />
      {p && form ? (
        <div className="grid gap-6 xl:grid-cols-[1fr_440px]">
          <Card title="Organization details" icon={<Stamp />} tone="rose" actions={p.saved ? <Badge tone="success">Saved</Badge> : <Badge tone="warning">Not saved yet</Badge>}>
            <form className="space-y-4" onSubmit={(e) => void s.run(e, () => put(PROFILE, {
              ...form, legalName: form.legalName || null, brandColor: form.brandColor || null,
            }))}>
              <div className="grid gap-3 sm:grid-cols-2">
                <TextField label="Name on documents" value={form.displayName} onChange={(e) => setForm({ ...form, displayName: e.target.value })} required error={s.field("displayName")} />
                <TextField label="Legal name (optional)" value={form.legalName} onChange={(e) => setForm({ ...form, legalName: e.target.value })} error={s.field("legalName")} />
                <TextField label="Address line 1" value={form.addressLine1} onChange={(e) => setForm({ ...form, addressLine1: e.target.value })} error={s.field("addressLine1")} />
                <TextField label="Address line 2" value={form.addressLine2} onChange={(e) => setForm({ ...form, addressLine2: e.target.value })} error={s.field("addressLine2")} />
                <TextField label="City" value={form.city} onChange={(e) => setForm({ ...form, city: e.target.value })} error={s.field("city")} />
                {form.countryCode === "IN" ? (
                  <SelectField label="State / union territory" value={form.state} onChange={(e) => setForm({ ...form, state: e.target.value })} error={s.field("state")}>
                    <option value="">Choose…</option>
                    {IN_STATES.map((st) => <option key={st}>{st}</option>)}
                  </SelectField>
                ) : <TextField label="State / region" value={form.state} onChange={(e) => setForm({ ...form, state: e.target.value })} error={s.field("state")} />}
                <TextField label={form.countryCode === "IN" ? "PIN code" : "Postal code"} value={form.postalCode} inputMode="numeric"
                  onChange={(e) => setForm({ ...form, postalCode: e.target.value })} error={s.field("postalCode")} />
                <SelectField label="Country" value={form.countryCode} onChange={(e) => setForm({ ...form, countryCode: e.target.value })}>
                  <option value="IN">India</option><option value="DE">Germany</option><option value="FR">France</option>
                </SelectField>
                <TextField label="Phone" value={form.phone} onChange={(e) => setForm({ ...form, phone: e.target.value })} error={s.field("phone")} />
                <TextField label="Email" type="email" value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} error={s.field("email")} />
                <TextField label="Website" value={form.website} placeholder="https://" onChange={(e) => setForm({ ...form, website: e.target.value })} error={s.field("website")} />
                <TextField label={form.countryCode === "IN" ? "GSTIN (optional)" : "VAT ID (optional)"} value={form.taxId} onChange={(e) => setForm({ ...form, taxId: e.target.value.toUpperCase() })}
                  error={s.field("taxId")} hint={form.countryCode === "IN" ? "15 characters, e.g. 27AAAAA0000A1Z5. Printed as entered; not verified with GSTN." : undefined} />
                <TextField label="Clinic registration number (optional)" value={form.registrationNumber} onChange={(e) => setForm({ ...form, registrationNumber: e.target.value })}
                  error={s.field("registrationNumber")} hint="E.g. establishment registration under your state's rules" />
                <TextField label="Time zone" value={form.timeZone} onChange={(e) => setForm({ ...form, timeZone: e.target.value })} error={s.field("timeZone")} hint="Times on documents use this zone" />
              </div>
              <div className="grid gap-3 sm:grid-cols-[160px_1fr]">
                <div>
                <label className="block text-sm font-medium">
                  Brand colour
                  <span className="mt-1.5 flex items-center gap-2">
                    <input type="color" aria-label="Brand colour picker" value={form.brandColor} onChange={(e) => setForm({ ...form, brandColor: e.target.value.toUpperCase() })}
                      className="h-9 w-12 cursor-pointer rounded border border-border bg-surface-raised" />
                    <code className="text-xs">{form.brandColor}</code>
                  </span>
                  {s.field("brandColor") ? <span className="mt-1 block text-xs text-danger-text">{s.field("brandColor")}</span> : null}
                </label>
                  <div className="mt-2 flex flex-wrap gap-2" role="group" aria-label="Colour themes">
                    {THEMES.map((th) => (
                      <button key={th.color} type="button" title={th.name} aria-label={`Theme: ${th.name}`} aria-pressed={form.brandColor.toUpperCase() === th.color}
                        onClick={() => setForm({ ...form, brandColor: th.color })}
                        className={`h-7 w-7 rounded-full border-2 ${form.brandColor.toUpperCase() === th.color ? "border-text" : "border-surface-raised"} shadow-sm outline-offset-2 focus-visible:outline-2 focus-visible:outline-brand-600`}
                        style={{ background: th.color }} />
                    ))}
                  </div>
                </div>
                <TextField label="Document footer (optional)" value={form.documentFooter} maxLength={300} onChange={(e) => setForm({ ...form, documentFooter: e.target.value })}
                  error={s.field("documentFooter")} hint="E.g. clinic hours or a thank-you line" />
              </div>
              <SubmitError error={s.error} />
              <Button type="submit" disabled={s.busy}>Save profile</Button>
            </form>
          </Card>
          <div className="space-y-6">
            <Card title="Preview" icon={<Palette />} tone="rose" description="How the top of an A4 document will look.">
              <Letterhead form={form} logoUrl={p.hasLogo ? `${LOGO}?v=${logoVersion}` : null} />
            </Card>
            <LogoCard profile={p} onChanged={() => setLogoVersion((v) => v + 1)} />
            <CoverCard profile={p} />
            <HelpPanel title="Languages on PDFs">
              PDF documents are printed in Latin script. Names or text in Devanagari and other scripts can't be printed as PDF yet; for those, use the
              browser print view of the document.
            </HelpPanel>
          </div>
        </div>
      ) : null}
    </div>
  );
}

/** Live preview of the document letterhead, mirroring the server's PDF layout. */
export function Letterhead({ form, logoUrl }: { form: Form; logoUrl: string | null }) {
  const color = /^#[0-9A-Fa-f]{6}$/.test(form.brandColor) ? form.brandColor : "#1D4ED8";
  const cityLine = [[form.city, form.state].filter(Boolean).join(", "), form.postalCode].filter(Boolean).join(" ");
  const contacts = [form.phone, form.email, form.website].filter(Boolean).join(" · ");
  return (
    <div className="rounded-lg border border-border bg-white p-5 text-[11px] text-gray-900 shadow-sm" aria-label="Letterhead preview">
      <div className="flex items-start gap-3 border-b-2 pb-3" style={{ borderColor: color }}>
        {logoUrl ? <LogoImage url={logoUrl} /> : null}
        <div className="flex-1">
          <p className="text-base font-bold" style={{ color }}>{form.displayName || "Your clinic name"}</p>
          {[form.addressLine1, form.addressLine2, cityLine].filter(Boolean).map((l) => <p key={l} className="text-gray-600">{l}</p>)}
          {contacts ? <p className="text-gray-600">{contacts}</p> : null}
          {form.taxId || form.registrationNumber ? (
            <p className="text-gray-600">{[form.taxId ? `${form.countryCode === "IN" ? "GSTIN" : "VAT ID"}: ${form.taxId}` : null, form.registrationNumber ? `Reg. no.: ${form.registrationNumber}` : null].filter(Boolean).join(" · ")}</p>
          ) : null}
        </div>
        <div className="text-right">
          <p className="text-sm font-bold">INVOICE</p>
          <p className="text-gray-600">INV-000123</p>
        </div>
      </div>
      <div className="mt-3 space-y-1.5" aria-hidden="true">
        <div className="h-2 w-2/3 rounded bg-gray-200" />
        <div className="h-2 w-1/2 rounded bg-gray-200" />
        <div className="h-2 w-3/4 rounded bg-gray-100" />
      </div>
      {form.documentFooter ? <p className="mt-4 border-t border-gray-200 pt-2 text-[10px] text-gray-500">{form.documentFooter} · Page 1 of 1</p> : null}
    </div>
  );
}

function LogoImage({ url }: { url: string }) {
  const [src, setSrc] = useState<string | null>(null);
  useEffect(() => {
    let revoked: string | null = null;
    void fetch(url, { headers: { "X-CSRF": "1" }, credentials: "same-origin" }).then(async (r) => {
      if (r.ok) { revoked = URL.createObjectURL(await r.blob()); setSrc(revoked); }
    }).catch(() => undefined);
    return () => { if (revoked) URL.revokeObjectURL(revoked); };
  }, [url]);
  return src ? <img src={src} alt="Organization logo" className="h-14 w-14 object-contain" /> : <div className="h-14 w-14 rounded bg-gray-100" aria-hidden="true" />;
}

function LogoCard({ profile, onChanged }: { profile: BrandProfile; onChanged: () => void }) {
  const s = useSubmit([PROFILE], "Logo updated");
  const remove = useSubmit([PROFILE], "Logo removed");
  return (
    <Card title="Logo" icon={<ImageUp />} description="PNG or JPEG, at most 256 KB. A square logo prints best.">
      {!profile.saved ? <Alert tone="info" title="Save the organization details first" /> : (
        <div className="space-y-3">
          <label className="block text-sm font-medium">
            Upload a logo
            <input type="file" accept="image/png,image/jpeg" className="mt-1.5 block w-full text-sm" disabled={s.busy}
              onChange={(e) => {
                const file = e.target.files?.[0];
                if (!file) return;
                const form = new FormData();
                form.append("file", file);
                void s.run(null, () => api(LOGO, { method: "PUT", body: form })).then((ok) => { if (ok) onChanged(); });
              }} />
          </label>
          <SubmitError error={s.error} />
          {profile.hasLogo ? (
            <Button variant="ghost" icon={<Trash2 />} disabled={remove.busy}
              onClick={() => void remove.run(null, () => api(LOGO, { method: "DELETE" })).then((ok) => { if (ok) onChanged(); })}>Remove logo</Button>
          ) : null}
        </div>
      )}
    </Card>
  );
}

/** The clinic's cover photo: reception, building or team. Shown on the home page and the public booking page. */
function CoverCard({ profile }: { profile: BrandProfile }) {
  const s = useSubmit([PROFILE, "/api/core/tenancy/brand"], "Cover photo updated");
  const remove = useSubmit([PROFILE, "/api/core/tenancy/brand"], "Cover photo removed");
  return (
    <Card title="Cover photo" icon={<ImageIcon />} tone="teal" description="A wide photo of your reception, building or team. It welcomes your staff on the home page and patients on your online booking page.">
      {!profile.saved ? <Alert tone="info" title="Save the organization details first" /> : (
        <div className="space-y-3">
          {profile.hasCover ? (
            <img src={`/api/core/tenancy/brand/cover?v=${encodeURIComponent(profile.updatedAt ?? "")}`} alt="Current cover photo" className="aspect-[3/1] w-full rounded-xl object-cover ring-1 ring-border" />
          ) : (
            <div className="flex aspect-[3/1] w-full items-center justify-center rounded-xl border-2 border-dashed border-border text-sm text-text-muted">No cover photo yet</div>
          )}
          <label className="inline-flex cursor-pointer items-center gap-2 rounded-lg border border-border bg-surface-raised px-4 py-2 text-sm font-medium hover:bg-surface-sunken">
            <ImageUp className="h-4 w-4" aria-hidden="true" />{profile.hasCover ? "Change cover photo" : "Upload a cover photo"}
            <input type="file" accept="image/png,image/jpeg" className="sr-only" disabled={s.busy}
              onChange={(e) => {
                const file = e.target.files?.[0];
                e.target.value = "";
                if (file) void (async () => { const img = await shrinkPhoto(file, 1600); await s.run(null, () => uploadImage(`${PROFILE}/cover`, img, "cover.jpg")); })();
              }} />
          </label>
          <p className="text-xs text-text-muted">Landscape, at least 1200 px wide. Large photos are made smaller automatically. Use photos you own; avoid patients' faces.</p>
          <SubmitError error={s.error ?? remove.error} />
          {profile.hasCover ? (
            <Button variant="ghost" icon={<Trash2 />} disabled={remove.busy} onClick={() => void remove.run(null, () => api(`${PROFILE}/cover`, { method: "DELETE" }))}>Remove cover photo</Button>
          ) : null}
        </div>
      )}
    </Card>
  );
}
