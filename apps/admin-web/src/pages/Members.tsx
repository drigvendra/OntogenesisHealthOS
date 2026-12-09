import { Badge, Button, Card, DataTable, EmptyState, PageHeader, SelectField, TextField } from "@healthos/ui-kit";
import { ShieldCheck, UserPlus, Users, X } from "lucide-react";
import { useState } from "react";
import { api, post, put, type CurrentUser, type Member, type Permission, type Role } from "../api";
import { QueryState, SubmitError, useApi, useSubmit } from "../common";

const MEMBERS = "/api/core/identity/members";
const ROLES = "/api/core/identity/roles";
const PERMISSIONS = "/api/core/identity/permissions";

export function MembersPage() {
  const members = useApi<Member[]>(MEMBERS);
  const roles = useApi<Role[]>(ROLES);
  const me = useApi<CurrentUser>("/api/core/identity/me");

  return (
    <div className="space-y-6">
      <PageHeader icon={<Users />} tone="blue" illustration="team" tips={["Add colleagues by email", "Give each person a role", "Suspend someone who has left"]} title="Members & roles"
        description="Who can access this organization and what they may do. Permissions come only from roles; sensitive permissions also require multi-factor sign-in." />

      <Card title="Members" icon={<Users />} tone="blue">
        <QueryState error={members.error} isPending={members.isPending} label="members" />
        {members.data ? (
          <DataTable caption="Members" rows={members.data} rowKey={(m) => m.userId} empty={<EmptyState illustration="patients" icon={<UserPlus />} title="No members yet" description="Add colleagues by email once they have signed in." />}
            columns={[
              { header: "Name", cell: (m) => m.displayName ?? "—" },
              { header: "Email", cell: (m) => m.email ?? "—" },
              { header: "Status", cell: (m) => <MemberStatus member={m} self={m.userId === me.data?.userId} /> },
              { header: "Roles", cell: (m) => (m.roles.length ? <MemberRoles member={m} roles={roles.data ?? []} self={m.userId === me.data?.userId} /> : "—") },
              { header: "Assign role", cell: (m) => (roles.data ? <AssignRole member={m} roles={roles.data} /> : null) },
            ]} />
        ) : null}
        <AddMember />
      </Card>

      <Card title="Roles" icon={<ShieldCheck />} tone="green" description="Roles bundle permissions. The tenant-admin role is managed by the platform.">
        <QueryState error={roles.error} isPending={roles.isPending} label="roles" />
        {roles.data ? (
          <DataTable caption="Roles" rows={roles.data} rowKey={(r) => r.id} empty="No roles yet."
            columns={[
              { header: "Code", cell: (r) => <>{r.code} {r.isSystem ? <Badge>system</Badge> : null}</> },
              { header: "Name", cell: (r) => r.name },
              { header: "Permissions", cell: (r) => <span className="text-xs">{r.permissions.join(", ")}</span> },
            ]} />
        ) : null}
        <NewRole />
      </Card>
    </div>
  );
}

const who = (m: Member) => m.displayName ?? m.email ?? "member";

/** Suspending ends the member's access at their next request; their records and history stay. Not offered for yourself. */
function MemberStatus({ member, self }: { member: Member; self: boolean }) {
  const [confirming, setConfirming] = useState(false);
  const s = useSubmit([MEMBERS], member.status === "active" ? "Member suspended" : "Member reactivated");
  const set = (status: string) => void s.run(null, () => put(`${MEMBERS}/${member.userId}/status`, { status })).then(() => setConfirming(false));
  return (
    <div className="space-y-1">
      <Badge tone={member.status === "active" ? "success" : "warning"}>{member.status}</Badge>
      {self ? null : member.status === "active" ? (
        confirming ? (
          <div className="flex flex-wrap items-center gap-2 text-xs">
            <span>Suspend {who(member)}? They can no longer sign in to this organization.</span>
            <Button variant="danger" onClick={() => set("suspended")} disabled={s.busy}>Suspend</Button>
            <Button variant="secondary" onClick={() => setConfirming(false)}>Cancel</Button>
          </div>
        ) : <button type="button" className="block text-xs text-link hover:underline" onClick={() => setConfirming(true)}>Suspend…</button>
      ) : <button type="button" className="block text-xs text-link hover:underline" onClick={() => set("active")} disabled={s.busy}>Reactivate</button>}
      <SubmitError error={s.error} />
    </div>
  );
}

function MemberRoles({ member, roles, self }: { member: Member; roles: Role[]; self: boolean }) {
  const s = useSubmit([MEMBERS], "Role removed");
  return (
    <div>
      <ul className="flex flex-wrap gap-1">
        {member.roles.map((code) => {
          const role = roles.find((r) => r.code === code);
          return (
            <li key={code} className="inline-flex items-center gap-1 rounded-full border border-border px-2 py-0.5 text-xs">
              {role?.name ?? code}
              {role && !(self && code === "tenant-admin") ? (
                <button type="button" aria-label={`Remove ${role.name} from ${who(member)}`} className="text-text-muted hover:text-danger-text" disabled={s.busy}
                  onClick={() => void s.run(null, () => api(`${MEMBERS}/${member.userId}/roles/${role.id}`, { method: "DELETE" }))}>
                  <X className="size-3" aria-hidden="true" />
                </button>
              ) : null}
            </li>
          );
        })}
      </ul>
      <SubmitError error={s.error} />
    </div>
  );
}

function AddMember() {
  const [email, setEmail] = useState("");
  const s = useSubmit([MEMBERS], "Member added");
  return (
    <form className="mt-4 flex flex-wrap items-end gap-3" onSubmit={(e) => void s.run(e, () => post(MEMBERS, { email })).then((ok) => ok && setEmail(""))}>
      <TextField label="Add member by email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} error={s.field("email")}
        hint="The person must have signed in once." required />
      <Button type="submit" disabled={s.busy}>Add member</Button>
      <SubmitError error={s.error} />
    </form>
  );
}

function AssignRole({ member, roles }: { member: Member; roles: Role[] }) {
  const available = roles.filter((r) => !member.roles.includes(r.code));
  const [roleId, setRoleId] = useState(available[0]?.id ?? "");
  const s = useSubmit([MEMBERS]);
  if (available.length === 0) return <span className="text-xs text-text-muted">All roles assigned</span>;
  return (
    <form className="flex items-end gap-2" onSubmit={(e) => void s.run(e, () => post(`${MEMBERS}/${member.userId}/roles`, { roleId, siteId: null }))}>
      <SelectField label={`Role for ${member.displayName ?? member.email ?? "member"}`} value={roleId} onChange={(e) => setRoleId(e.target.value)}>
        {available.map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}
      </SelectField>
      <Button type="submit" variant="secondary" disabled={s.busy}>Assign</Button>
      <SubmitError error={s.error} />
    </form>
  );
}

function NewRole() {
  const permissions = useApi<Permission[]>(PERMISSIONS);
  const [code, setCode] = useState("");
  const [name, setName] = useState("");
  const [selected, setSelected] = useState<string[]>([]);
  const s = useSubmit([ROLES], "Role created");

  const toggle = (p: string) => setSelected((cur) => (cur.includes(p) ? cur.filter((x) => x !== p) : [...cur, p]));

  return (
    <form className="mt-6 space-y-3"
      onSubmit={(e) => void s.run(e, () => post(ROLES, { code, name, permissions: selected })).then((ok) => {
        if (ok) { setCode(""); setName(""); setSelected([]); }
      })}>
      <h3 className="font-medium">New role</h3>
      <div className="grid gap-3 sm:grid-cols-2">
        <TextField label="Role code" value={code} onChange={(e) => setCode(e.target.value)} error={s.field("code")} hint="e.g. front-desk" required />
        <TextField label="Role name" value={name} onChange={(e) => setName(e.target.value)} error={s.field("name")} required />
      </div>
      <fieldset>
        <legend className="text-sm font-medium">Permissions</legend>
        {s.field("permissions") ? <p className="text-xs text-danger-text">{s.field("permissions")}</p> : null}
        <div className="mt-2 grid gap-1 sm:grid-cols-2">
          {permissions.data?.map((p) => (
            <label key={p.code} className="flex items-start gap-2 text-sm">
              <input type="checkbox" checked={selected.includes(p.code)} onChange={() => toggle(p.code)} />
              <span>
                {p.description} <span className="text-xs text-text-muted">({p.code}{p.requiresMfa ? ", needs MFA" : ""})</span>
              </span>
            </label>
          ))}
        </div>
      </fieldset>
      <Button type="submit" disabled={s.busy}>Create role</Button>
      <SubmitError error={s.error} />
    </form>
  );
}
