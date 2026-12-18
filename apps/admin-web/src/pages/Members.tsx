import { Alert, Avatar, Badge, Button, IconTile, PageHeader, StatCard, toneSolid, type Tone } from "@healthos/ui-kit";
import {
  Bell, Blocks, Bot, Building2, Check, CreditCard, FileText, GripVertical, KeyRound, Plus, ScrollText, Search, Settings, ShieldCheck, Sparkles,
  Stethoscope, UserCheck, UserMinus, UserPlus, Users, Workflow, Wrench, X,
} from "lucide-react";
import { useMemo, useState, type DragEvent, type ReactNode } from "react";
import { api, post, put, type CurrentUser, type Member, type Permission, type Role } from "../api";
import { QueryState, SubmitError, useApi, useSubmit } from "../common";
import { useT } from "../i18n";
import { usePermissions } from "../Shell";

const MEMBERS = "/api/core/identity/members";
const ROLES = "/api/core/identity/roles";
const PERMISSIONS = "/api/core/identity/permissions";
const ADMIN = "tenant-admin";

const ROLE_TONES: Tone[] = ["indigo", "teal", "amber", "violet", "rose", "blue", "green"];
const roleTone = (roles: Role[], code: string): Tone => (code === ADMIN ? "slate" : ROLE_TONES[Math.max(0, roles.filter((r) => r.code !== ADMIN).findIndex((r) => r.code === code)) % ROLE_TONES.length]!);
const CHIP: Record<Tone, string> = {
  teal: "border-teal-700/25 bg-teal-50 text-teal-700", blue: "border-blue-700/25 bg-blue-50 text-blue-700", green: "border-green-700/25 bg-green-50 text-green-700",
  violet: "border-violet-700/25 bg-violet-50 text-violet-700", amber: "border-amber-700/25 bg-amber-50 text-amber-700", indigo: "border-indigo-700/25 bg-indigo-50 text-indigo-700",
  rose: "border-rose-700/25 bg-rose-50 text-rose-700", slate: "border-slate-700/25 bg-slate-50 text-slate-700",
};

/** Permission areas, so a role reads as "Clinic · Documents" instead of a list of codes. */
const AREAS: Record<string, [string, ReactNode]> = {
  "core.identity": ["People & access", <Users key="i" />], "core.tenancy": ["Organization", <Building2 key="i" />],
  "core.audit": ["Audit log", <ScrollText key="i" />], "core.licensing": ["Licences", <KeyRound key="i" />], "core.modules": ["Modules", <Blocks key="i" />],
  "core.configuration": ["Configuration", <Settings key="i" />], "core.documents": ["Documents", <FileText key="i" />], "core.workflows": ["Workflows", <Workflow key="i" />],
  "core.notifications": ["Notifications", <Bell key="i" />], "core.subscriptions": ["Plan & billing", <CreditCard key="i" />], ai: ["AI assistant", <Bot key="i" />],
  clinicos: ["Clinic", <Stethoscope key="i" />], specialty: ["Specialty packs", <Sparkles key="i" />], careops: ["Quality", <ShieldCheck key="i" />],
  medtechos: ["Equipment", <Wrench key="i" />],
};
const areaOf = (code: string) => { const [a, b] = code.split("."); return a === "core" ? `${a}.${b}` : a!; };
const areaLabel = (key: string): [string, ReactNode] => AREAS[key] ?? [key, <Blocks key="i" />];

const who = (m: Member) => m.displayName ?? m.email ?? "member";

/** People in the organization and the roles that decide what they may do: cards, drag a person onto a role to give it. */
export function MembersPage() {
  const t = useT();
  const { can } = usePermissions(true);
  const manageUsers = can("core.identity.users.manage");
  const manageRoles = can("core.identity.roles.manage");
  const members = useApi<Member[]>(MEMBERS);
  const roles = useApi<Role[]>(ROLES);
  const me = useApi<CurrentUser>("/api/core/identity/me");
  const [query, setQuery] = useState("");
  const [adding, setAdding] = useState(false);
  const [dragging, setDragging] = useState<string | null>(null);
  const list = members.data ?? [];
  const shown = list.filter((m) => `${m.displayName ?? ""} ${m.email ?? ""} ${m.roles.join(" ")}`.toLowerCase().includes(query.trim().toLowerCase()));

  return (
    <div className="space-y-6">
      <PageHeader icon={<Users />} tone="blue" illustration="team" title={t("Members & roles")}
        description={t("Who can use this organization and what each person may do. Permissions come only from roles; drag a person onto a role to give it to them.")}
        actions={manageUsers ? <Button icon={<UserPlus />} onClick={() => setAdding(true)}>{t("Add member")}</Button> : undefined} />

      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
        <StatCard icon={<Users />} tone="blue" label={t("Members")} value={list.length} />
        <StatCard icon={<UserCheck />} tone="green" label={t("Active")} value={list.filter((m) => m.status === "active").length} />
        <StatCard icon={<UserMinus />} tone="amber" label={t("Suspended")} value={list.filter((m) => m.status !== "active").length} />
        <StatCard icon={<ShieldCheck />} tone="violet" label={t("Roles")} value={roles.data?.length ?? 0} />
      </div>

      {adding ? <AddMember onDone={() => setAdding(false)} /> : null}

      <section aria-labelledby="team-h" className="space-y-3">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 id="team-h" className="flex items-center gap-2 text-lg font-semibold"><IconTile tone="blue" size="sm"><Users /></IconTile>{t("Team")}</h2>
          <label className="relative block w-full sm:w-72">
            <span className="sr-only">{t("Search members")}</span>
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-text-muted" aria-hidden="true" />
            <input value={query} onChange={(e) => setQuery(e.target.value)} placeholder={t("Search by name, email or role")}
              className="w-full rounded-lg border border-border bg-surface-raised py-2 pl-9 pr-3 text-sm focus:border-brand-600 focus:outline-none focus:ring-2 focus:ring-brand-600/30" />
          </label>
        </div>
        <QueryState error={members.error} isPending={members.isPending} label={t("members")} />
        {members.data && list.length === 0 ? (
          <div className="rounded-2xl border-2 border-dashed border-border p-10 text-center">
            <IconTile tone="blue" size="lg"><UserPlus /></IconTile>
            <p className="mt-3 font-semibold">{t("No members yet")}</p>
            <p className="text-sm text-text-muted">{t("Add colleagues by email once they have signed in.")}</p>
          </div>
        ) : null}
        <ul className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
          {shown.map((m) => (
            <MemberCard key={m.userId} member={m} roles={roles.data ?? []} self={m.userId === me.data?.userId}
              manageUsers={manageUsers} manageRoles={manageRoles} dragging={dragging === m.userId} setDragging={setDragging} />
          ))}
        </ul>
        {members.data && list.length > 0 && shown.length === 0 ? <p className="text-sm text-text-muted">{t("Nobody matches “{q}”.", { q: query })}</p> : null}
      </section>

      <section aria-labelledby="roles-h" className="space-y-3">
        <h2 id="roles-h" className="flex items-center gap-2 text-lg font-semibold"><IconTile tone="violet" size="sm"><ShieldCheck /></IconTile>{t("Roles")}</h2>
        <p className="text-sm text-text-muted">{t("Roles bundle permissions. The administrator role is managed by the platform.")}</p>
        <QueryState error={roles.error} isPending={roles.isPending} label={t("roles")} />
        <ul className="grid gap-4 md:grid-cols-2 xl:grid-cols-3">
          {[...(roles.data ?? [])].sort((a, b) => Number(b.code === ADMIN) - Number(a.code === ADMIN)).map((r) => (
            <RoleCard key={r.id} role={r} tone={roleTone(roles.data!, r.code)} holders={list.filter((m) => m.roles.includes(r.code))}
              dragged={dragging ? list.find((m) => m.userId === dragging) : undefined} manageRoles={manageRoles} />
          ))}
          {manageRoles ? <NewRole /> : null}
        </ul>
      </section>
    </div>
  );
}

function MemberCard({ member, roles, self, manageUsers, manageRoles, dragging, setDragging }: {
  member: Member; roles: Role[]; self: boolean; manageUsers: boolean; manageRoles: boolean; dragging: boolean; setDragging: (id: string | null) => void;
}) {
  const t = useT();
  const active = member.status === "active";
  return (
    <li draggable={manageRoles && active} aria-label={who(member)}
      onDragStart={(e) => { e.dataTransfer.effectAllowed = "copy"; e.dataTransfer.setData("text/plain", member.userId); setDragging(member.userId); }}
      onDragEnd={() => setDragging(null)}
      className={`group flex flex-col rounded-xl border border-border bg-surface-raised p-4 shadow-sm transition hover:shadow-md ${active ? "" : "opacity-75"} ${dragging ? "opacity-40" : ""} ${manageRoles && active ? "cursor-grab active:cursor-grabbing" : ""}`}>
      <div className="flex items-start gap-3">
        <span className="relative">
          <Avatar name={who(member)} />
          <span className={`absolute -bottom-0.5 -right-0.5 h-3 w-3 rounded-full border-2 border-surface-raised ${active ? "bg-green-600" : "bg-amber-600"}`} aria-hidden="true" />
        </span>
        <div className="min-w-0 flex-1">
          <p className="truncate font-semibold">
            {member.displayName ?? "—"}
            {self ? <span className="ml-2 rounded bg-surface-sunken px-1.5 py-0.5 text-xs font-medium text-text-muted">{t("you")}</span> : null}
          </p>
          <p className="truncate text-sm text-text-muted">{member.email ?? "—"}</p>
        </div>
        {manageRoles && active ? <GripVertical className="h-4 w-4 shrink-0 text-text-muted opacity-0 transition group-hover:opacity-100" aria-hidden="true" /> : null}
      </div>
      <MemberRoles member={member} roles={roles} self={self} manage={manageRoles} />
      <div className="mt-auto flex flex-wrap items-end justify-between gap-2 pt-3">
        <MemberStatus member={member} self={self} manage={manageUsers} />
        {manageRoles && active ? <AssignRole member={member} roles={roles} /> : null}
      </div>
    </li>
  );
}

/** Suspending ends the member's access at their next request; their records and history stay. Not offered for yourself. */
function MemberStatus({ member, self, manage }: { member: Member; self: boolean; manage: boolean }) {
  const t = useT();
  const [confirming, setConfirming] = useState(false);
  const s = useSubmit([MEMBERS], member.status === "active" ? t("Member suspended") : t("Member reactivated"));
  const set = (status: string) => void s.run(null, () => put(`${MEMBERS}/${member.userId}/status`, { status })).then(() => setConfirming(false));
  return (
    <div className="space-y-1">
      <Badge tone={member.status === "active" ? "success" : "warning"}>{member.status === "active" ? t("Active") : t("Suspended")}</Badge>
      {self || !manage ? null : member.status === "active" ? (
        confirming ? (
          <div className="flex flex-wrap items-center gap-2 rounded-lg bg-warning-50 p-2 text-xs">
            <span>{t("Suspend {name}? They can no longer sign in to this organization.", { name: who(member) })}</span>
            <Button variant="danger" onClick={() => set("suspended")} disabled={s.busy}>{t("Suspend")}</Button>
            <Button variant="secondary" onClick={() => setConfirming(false)}>{t("Cancel")}</Button>
          </div>
        ) : <button type="button" className="block text-xs text-link hover:underline" onClick={() => setConfirming(true)}>{t("Suspend…")}</button>
      ) : <button type="button" className="block text-xs text-link hover:underline" onClick={() => set("active")} disabled={s.busy}>{t("Reactivate")}</button>}
      <SubmitError error={s.error} />
    </div>
  );
}

function MemberRoles({ member, roles, self, manage }: { member: Member; roles: Role[]; self: boolean; manage: boolean }) {
  const t = useT();
  const s = useSubmit([MEMBERS], t("Role removed"));
  if (member.roles.length === 0) return <p className="mt-3 text-xs text-text-muted">{t("No role yet: this person can sign in but do nothing.")}</p>;
  return (
    <div className="mt-3">
      <ul className="flex flex-wrap gap-1.5" aria-label={t("Roles of {name}", { name: who(member) })}>
        {member.roles.map((code) => {
          const role = roles.find((r) => r.code === code);
          return (
            <li key={code} className={`inline-flex items-center gap-1 rounded-full border px-2.5 py-0.5 text-xs font-medium ${CHIP[roleTone(roles, code)]}`}>
              <ShieldCheck className="h-3 w-3" aria-hidden="true" />
              {role?.name ?? code}
              {manage && role && !(self && code === ADMIN) ? (
                <button type="button" aria-label={t("Remove {role} from {name}", { role: role.name, name: who(member) })} className="rounded-full opacity-60 hover:opacity-100" disabled={s.busy}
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

function AssignRole({ member, roles }: { member: Member; roles: Role[] }) {
  const t = useT();
  const available = roles.filter((r) => !member.roles.includes(r.code));
  const [roleId, setRoleId] = useState("");
  const s = useSubmit([MEMBERS], t("Role given"));
  if (available.length === 0) return null;
  return (
    <form className="flex items-center gap-1" onSubmit={(e) => void s.run(e, () => post(`${MEMBERS}/${member.userId}/roles`, { roleId, siteId: null })).then((ok) => ok && setRoleId(""))}>
      <select value={roleId} onChange={(e) => setRoleId(e.target.value)} aria-label={t("Role for {name}", { name: who(member) })}
        className="max-w-36 rounded-lg border border-border bg-surface px-2 py-1 text-xs">
        <option value="">{t("+ Give a role…")}</option>
        {available.map((r) => <option key={r.id} value={r.id}>{r.name}</option>)}
      </select>
      {roleId ? <Button type="submit" variant="secondary" disabled={s.busy} aria-label={t("Give role")}><Check className="h-3.5 w-3.5" /></Button> : null}
      <SubmitError error={s.error} />
    </form>
  );
}

function RoleCard({ role, tone, holders, dragged, manageRoles }: { role: Role; tone: Tone; holders: Member[]; dragged?: Member; manageRoles: boolean }) {
  const t = useT();
  const [over, setOver] = useState(false);
  const s = useSubmit([MEMBERS], t("Role given"));
  const accepts = manageRoles && dragged !== undefined && !dragged.roles.includes(role.code);
  const areas = useMemo(() => {
    const m = new Map<string, number>();
    for (const p of role.permissions) m.set(areaOf(p), (m.get(areaOf(p)) ?? 0) + 1);
    return [...m.entries()];
  }, [role.permissions]);
  const onDrop = (e: DragEvent) => {
    e.preventDefault();
    setOver(false);
    if (dragged && accepts) void s.run(null, () => post(`${MEMBERS}/${dragged.userId}/roles`, { roleId: role.id, siteId: null }));
  };
  return (
    <li aria-label={role.name} onDragOver={(e) => { if (accepts) { e.preventDefault(); setOver(true); } }} onDragLeave={() => setOver(false)} onDrop={onDrop}
      className={`relative flex flex-col overflow-hidden rounded-xl border bg-surface-raised shadow-sm transition ${over ? "border-brand-600 ring-4 ring-brand-600/20" : accepts ? "border-dashed border-brand-600/60" : "border-border"}`}>
      <div className={`h-1.5 ${toneSolid[tone]}`} aria-hidden="true" />
      <div className="flex items-start gap-3 p-4">
        <IconTile tone={tone}><ShieldCheck /></IconTile>
        <div className="min-w-0 flex-1">
          <p className="font-semibold">{role.name} {role.isSystem ? <Badge>{t("system")}</Badge> : null}</p>
          <p className="font-mono text-xs text-text-muted">{role.code}</p>
        </div>
        <span className="flex -space-x-2" title={holders.map(who).join(", ")}>
          {holders.slice(0, 4).map((m) => <span key={m.userId} className="rounded-full ring-2 ring-surface-raised"><Avatar name={who(m)} /></span>)}
          {holders.length > 4 ? <span className="flex h-9 w-9 items-center justify-center rounded-full bg-surface-sunken text-xs font-semibold ring-2 ring-surface-raised">+{holders.length - 4}</span> : null}
        </span>
      </div>
      <div className="flex-1 border-t border-border px-4 py-3">
        <p className="mb-2 text-xs font-semibold uppercase tracking-wide text-text-muted">
          {role.code === ADMIN ? t("Everything in this organization") : t("{n} permission(s) · {p} people", { n: role.permissions.length, p: holders.length })}
        </p>
        {role.code === ADMIN ? null : (
          <ul className="flex flex-wrap gap-1.5">
            {areas.map(([area, n]) => {
              const [label, icon] = areaLabel(area);
              return (
                <li key={area} className="inline-flex items-center gap-1 rounded-md bg-surface-sunken px-2 py-0.5 text-xs [&>svg]:h-3 [&>svg]:w-3">
                  {icon}{t(label)}<span className="text-text-muted">· {n}</span>
                </li>
              );
            })}
          </ul>
        )}
        {over ? <p className="mt-2 text-sm font-medium text-link">{t("Drop to give {name} this role", { name: dragged ? who(dragged) : "" })}</p> : null}
      </div>
      {s.error ? <div className="px-4 pb-3"><SubmitError error={s.error} /></div> : null}
    </li>
  );
}

function AddMember({ onDone }: { onDone: () => void }) {
  const t = useT();
  const [email, setEmail] = useState("");
  const s = useSubmit([MEMBERS], t("Member added"));
  return (
    <form className="flex flex-wrap items-end gap-3 rounded-2xl border-2 border-brand-600/40 bg-surface-raised p-4 shadow-sm"
      onSubmit={(e) => void s.run(e, () => post(MEMBERS, { email })).then((ok) => { if (ok) { setEmail(""); onDone(); } })}>
      <IconTile tone="blue" solid size="lg"><UserPlus /></IconTile>
      <label className="block min-w-64 flex-1 text-sm">
        <span className="mb-1 block font-medium">{t("Add member by email")}</span>
        <input autoFocus type="email" required value={email} onChange={(e) => setEmail(e.target.value)} placeholder="name@example.invalid"
          aria-invalid={s.field("email") ? true : undefined}
          className="w-full rounded-lg border border-border bg-surface px-3 py-2 text-sm focus:border-brand-600 focus:outline-none focus:ring-2 focus:ring-brand-600/30" />
        <span className={`mt-1 block text-xs ${s.field("email") ? "text-danger-text" : "text-text-muted"}`}>{s.field("email") ?? t("The person must have signed in once.")}</span>
      </label>
      <Button type="submit" icon={<Check />} disabled={s.busy}>{t("Add member")}</Button>
      <Button variant="ghost" onClick={onDone}>{t("Cancel")}</Button>
      <div className="basis-full"><SubmitError error={s.error} /></div>
    </form>
  );
}

/** A new role: name it, then tick permissions grouped by area (or a whole area at once). */
function NewRole() {
  const t = useT();
  const [open, setOpen] = useState(false);
  const permissions = useApi<Permission[]>(open ? PERMISSIONS : null);
  const [name, setName] = useState("");
  const [code, setCode] = useState("");
  const [codeTouched, setCodeTouched] = useState(false);
  const [selected, setSelected] = useState<string[]>([]);
  const s = useSubmit([ROLES], t("Role created"));
  const roleCode = codeTouched ? code : name.toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 32);
  const groups = useMemo(() => {
    const m = new Map<string, Permission[]>();
    for (const p of permissions.data ?? []) m.set(areaOf(p.code), [...(m.get(areaOf(p.code)) ?? []), p]);
    return [...m.entries()];
  }, [permissions.data]);
  const toggle = (p: string) => setSelected((cur) => (cur.includes(p) ? cur.filter((x) => x !== p) : [...cur, p]));
  const toggleGroup = (codes: string[], on: boolean) => setSelected((cur) => (on ? [...new Set([...cur, ...codes])] : cur.filter((c) => !codes.includes(c))));

  if (!open) {
    return (
      <li>
        <button type="button" onClick={() => setOpen(true)}
          className="flex h-full min-h-40 w-full flex-col items-center justify-center gap-2 rounded-xl border-2 border-dashed border-border text-text-muted transition hover:border-brand-600 hover:bg-brand-50/40 hover:text-link">
          <Plus className="h-6 w-6" aria-hidden="true" />
          <span className="font-medium">{t("New role")}</span>
          <span className="text-xs">{t("e.g. Front desk, Nurse, Accountant")}</span>
        </button>
      </li>
    );
  }

  return (
    <li className="md:col-span-2 xl:col-span-3">
      <form className="space-y-4 rounded-xl border-2 border-brand-600/40 bg-surface-raised p-4 shadow-sm"
        onSubmit={(e) => void s.run(e, () => post(ROLES, { code: roleCode, name, permissions: selected })).then((ok) => {
          if (ok) { setName(""); setCode(""); setCodeTouched(false); setSelected([]); setOpen(false); }
        })}>
        <p className="flex items-center gap-2 font-semibold"><ShieldCheck className="h-4 w-4 text-link" aria-hidden="true" />{t("New role")}</p>
        <div className="grid gap-3 sm:grid-cols-2">
          <label className="block text-sm"><span className="mb-1 block font-medium">{t("Role name")}</span>
            <input required value={name} onChange={(e) => setName(e.target.value)} placeholder={t("e.g. Front desk")} className="w-full rounded-lg border border-border bg-surface px-3 py-2 text-sm" />
            {s.field("name") ? <span className="mt-1 block text-xs text-danger-text">{s.field("name")}</span> : null}
          </label>
          <label className="block text-sm"><span className="mb-1 block font-medium">{t("Role code")}</span>
            <input required value={roleCode} onChange={(e) => { setCodeTouched(true); setCode(e.target.value); }} className="w-full rounded-lg border border-border bg-surface px-3 py-2 font-mono text-sm" />
            <span className={`mt-1 block text-xs ${s.field("code") ? "text-danger-text" : "text-text-muted"}`}>{s.field("code") ?? t("Lowercase letters, digits, hyphens")}</span>
          </label>
        </div>
        <fieldset>
          <legend className="text-sm font-medium">{t("Permissions")} <span className="text-text-muted">· {t("{n} selected", { n: selected.length })}</span></legend>
          {s.field("permissions") ? <p className="text-xs text-danger-text">{s.field("permissions")}</p> : null}
          <QueryState error={permissions.error} isPending={permissions.isPending} label={t("permissions")} />
          <div className="mt-2 grid gap-3 md:grid-cols-2">
            {groups.map(([area, perms]) => {
              const [label, icon] = areaLabel(area);
              const codes = perms.map((p) => p.code);
              const all = codes.every((c) => selected.includes(c));
              return (
                <div key={area} className="rounded-lg border border-border p-3">
                  <label className="flex items-center gap-2 text-sm font-semibold">
                    <input type="checkbox" checked={all} onChange={() => toggleGroup(codes, !all)} />
                    <span className="text-link [&>svg]:h-4 [&>svg]:w-4" aria-hidden="true">{icon}</span>{t(label)}
                    <span className="font-normal text-text-muted">· {codes.filter((c) => selected.includes(c)).length}/{codes.length}</span>
                  </label>
                  <div className="mt-2 space-y-1 pl-6">
                    {perms.map((p) => (
                      <label key={p.code} className="flex items-start gap-2 text-sm">
                        <input type="checkbox" className="mt-0.5" checked={selected.includes(p.code)} onChange={() => toggle(p.code)} />
                        <span>{p.description}{p.requiresMfa ? <span className="ml-1 text-xs text-warning-text">({t("needs MFA")})</span> : null}</span>
                      </label>
                    ))}
                  </div>
                </div>
              );
            })}
          </div>
        </fieldset>
        <div className="flex gap-2">
          <Button type="submit" icon={<Check />} disabled={s.busy || !name.trim() || !roleCode}>{t("Create role")}</Button>
          <Button variant="ghost" onClick={() => setOpen(false)}>{t("Cancel")}</Button>
        </div>
        {s.error && Object.keys(s.error.fieldErrors).length === 0 ? <Alert tone="danger" title={s.error.message} /> : null}
      </form>
    </li>
  );
}
