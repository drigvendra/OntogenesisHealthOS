import { Button, Card, DataTable, EmptyState, HelpPanel, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { Building2, GitBranch, MapPin } from "lucide-react";
import { useState } from "react";
import { post, type Department, type Organization, type Site } from "../api";
import { QueryState, SubmitError, useApi, useSubmit } from "../common";

const ORGS = "/api/core/tenancy/organizations";
const SITES = "/api/core/tenancy/sites";

export function StructurePage() {
  const orgs = useApi<Organization[]>(ORGS);
  const sites = useApi<Site[]>(SITES);

  return (
    <div className="space-y-6">
      <PageHeader icon={<Building2 />} tone="slate" illustration="hospital" tips={["Your organisation and its sites", "Departments for larger clinics and hospitals"]} title="Organization structure"
        description="Organizations, sites and departments. Sites carry their own time zone; roles and data can later be limited to a site." />
      <HelpPanel title="How the structure is used">
        <p>An <strong>organization</strong> is a legal entity or group. A <strong>site</strong> is a physical location such as a clinic, lab or office. <strong>Departments</strong> sit within a site.</p>
      </HelpPanel>

      <Card title="Organizations" icon={<Building2 />} tone="slate">
        <QueryState error={orgs.error} isPending={orgs.isPending} label="organizations" />
        {orgs.data ? (
          <DataTable caption="Organizations" rows={orgs.data} rowKey={(o) => o.id} empty={<EmptyState illustration="clinic" icon={<Building2 />} title="No organizations yet" description="Add the legal entity or group your sites belong to." />}
            columns={[{ header: "Name", cell: (o) => o.name }]} />
        ) : null}
        <NewOrganization />
      </Card>

      <Card title="Sites" icon={<MapPin />} tone="rose">
        <QueryState error={sites.error} isPending={sites.isPending} label="sites" />
        {sites.data ? (
          <DataTable caption="Sites" rows={sites.data} rowKey={(s) => s.id} empty={<EmptyState illustration="clinic" icon={<MapPin />} title="No sites yet" description="Add a clinic, lab or office. Create an organization first." />}
            columns={[
              { header: "Code", cell: (s) => s.code },
              { header: "Name", cell: (s) => s.name },
              { header: "Organization", cell: (s) => orgs.data?.find((o) => o.id === s.organizationId)?.name ?? "—" },
              { header: "Time zone", cell: (s) => s.timeZone },
            ]} />
        ) : null}
        {orgs.data && orgs.data.length > 0 ? <NewSite organizations={orgs.data} /> : null}
      </Card>

      {sites.data?.map((s) => <SiteDepartments key={s.id} site={s} />)}
    </div>
  );
}

function NewOrganization() {
  const [name, setName] = useState("");
  const s = useSubmit([ORGS], "Organization added");
  return (
    <form className="mt-4 flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => post(ORGS, { name })).then((ok) => ok && setName(""))}>
      <TextField label="New organization name" value={name} onChange={(e) => setName(e.target.value)} error={s.field("name")} required />
      <Button type="submit" disabled={s.busy}>Add organization</Button>
      <SubmitError error={s.error} />
    </form>
  );
}

function NewSite({ organizations }: { organizations: Organization[] }) {
  const [form, setForm] = useState({ organizationId: organizations[0]!.id, code: "", name: "", timeZone: "Asia/Kolkata" });
  const s = useSubmit([SITES], "Site added");
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm({ ...form, [k]: e.target.value });
  return (
    <form className="mt-4 grid gap-3 sm:grid-cols-2 lg:grid-cols-5 lg:items-end"
      onSubmit={(e) => void s.run(e, () => post(SITES, form)).then((ok) => ok && setForm({ ...form, code: "", name: "" }))}>
      <SelectField label="Organization" value={form.organizationId} onChange={set("organizationId")} error={s.field("organizationId")}>
        {organizations.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
      </SelectField>
      <TextField label="Site code" value={form.code} onChange={set("code")} error={s.field("code")} hint="e.g. MUM-01" required />
      <TextField label="Site name" value={form.name} onChange={set("name")} error={s.field("name")} required />
      <TextField label="Time zone" value={form.timeZone} onChange={set("timeZone")} error={s.field("timeZone")} hint="IANA, e.g. Europe/Berlin" required />
      <Button type="submit" disabled={s.busy}>Add site</Button>
      <div className="lg:col-span-5"><SubmitError error={s.error} /></div>
    </form>
  );
}

function SiteDepartments({ site }: { site: Site }) {
  const path = `${SITES}/${site.id}/departments`;
  const depts = useApi<Department[]>(path);
  const [name, setName] = useState("");
  const s = useSubmit([path], "Department added");
  return (
    <Card title={`Departments — ${site.name}`} icon={<GitBranch />}>
      <QueryState error={depts.error} isPending={depts.isPending} label="departments" />
      {depts.data ? (
        <DataTable caption={`Departments of ${site.name}`} rows={depts.data} rowKey={(d) => d.id} empty="No departments yet."
          columns={[{ header: "Name", cell: (d) => d.name }]} />
      ) : null}
      <form className="mt-4 flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => post(path, { name })).then((ok) => ok && setName(""))}>
        <TextField label="New department name" value={name} onChange={(e) => setName(e.target.value)} error={s.field("name")} required />
        <Button type="submit" disabled={s.busy}>Add department</Button>
        <SubmitError error={s.error} />
      </form>
    </Card>
  );
}
