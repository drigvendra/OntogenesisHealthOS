import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Alert, Badge, Button, Card, EmptyState, PageHeader } from "@healthos/ui-kit";
import { AlarmClock, Bell, BellOff, CheckCheck, CheckCircle2, Workflow } from "lucide-react";
import { Link, useNavigate } from "react-router";
import { api, post, type NotificationChannels, type NotificationItem } from "../api";
import { formatDate, QueryState, useApi } from "../common";

const LIST = "/api/core/notifications/";
const UNREAD = "/api/core/notifications/unread-count";

function icon(category: string) {
  if (category === "workflow.overdue") return <AlarmClock className="size-5 text-danger-text" aria-hidden="true" />;
  if (category === "workflow.completed") return <CheckCircle2 className="size-5 text-success-text" aria-hidden="true" />;
  return <Workflow className="size-5 text-link" aria-hidden="true" />;
}

/** Bell with the unread count; refreshed every minute. */
export function NotificationBell() {
  const unread = useQuery({
    queryKey: [UNREAD],
    queryFn: () => api<{ count: number }>(UNREAD),
    refetchInterval: 60_000,
    retry: false,
  });
  const count = unread.data?.count ?? 0;
  return (
    <Link to="/notifications" aria-label={count > 0 ? `Notifications, ${count} unread` : "Notifications"}
      className="relative inline-flex size-9 items-center justify-center rounded-md text-text-muted hover:bg-surface-sunken hover:text-text">
      <Bell className="size-5" aria-hidden="true" />
      {count > 0 ? (
        <span className="absolute -right-0.5 -top-0.5 min-w-5 rounded-full bg-danger-600 px-1 text-center text-[11px] font-semibold leading-5 text-white">
          {count > 99 ? "99+" : count}
        </span>
      ) : null}
    </Link>
  );
}

export function NotificationsPage() {
  const list = useApi<NotificationItem[]>(LIST);
  const channels = useApi<NotificationChannels>("/api/core/notifications/channels");
  const qc = useQueryClient();
  const navigate = useNavigate();

  async function refresh() {
    await Promise.all([qc.invalidateQueries({ queryKey: [LIST] }), qc.invalidateQueries({ queryKey: [UNREAD] })]);
  }

  async function open(n: NotificationItem) {
    if (!n.readAt) {
      await post(`/api/core/notifications/${n.id}/read`, {}).catch(() => undefined);
      await refresh();
    }
    if (n.link) navigate(n.link);
  }

  const unread = list.data?.filter((n) => !n.readAt).length ?? 0;
  return (
    <div className="space-y-6">
      <PageHeader icon={<Bell />} tone="amber" title="Notifications"
        description="Things that need your attention in this organization. Only you can see your notifications."
        actions={unread > 0 ? <Button variant="secondary" icon={<CheckCheck />} onClick={() => void post("/api/core/notifications/read-all", {}).then(refresh)}>Mark all as read</Button> : null} />

      {channels.data && !channels.data.email ? (
        <Alert tone="info" title="Email delivery is not configured">
          Notifications appear here only. An administrator can configure an SMTP server to also send them by email.
        </Alert>
      ) : null}

      <Card title={unread > 0 ? `${unread} unread` : "All caught up"} icon={<Bell />}>
        <QueryState error={list.error} isPending={list.isPending} label="notifications" />
        {list.data && list.data.length === 0 ? (
          <EmptyState illustration="done" icon={<BellOff />} title="No notifications" description="When a workflow step is waiting for you or an item is overdue, you'll see it here." />
        ) : null}
        {list.data && list.data.length > 0 ? (
          <ul className="divide-y divide-border">
            {list.data.map((n) => (
              <li key={n.id}>
                <button type="button" onClick={() => void open(n)}
                  className={`flex w-full items-start gap-3 px-2 py-3 text-left hover:bg-surface-sunken ${n.readAt ? "text-text-muted" : ""}`}>
                  {icon(n.category)}
                  <span className="flex-1">
                    <span className={`block text-sm ${n.readAt ? "" : "font-semibold"}`}>{n.title}</span>
                    <span className="block text-xs text-text-muted">{formatDate(n.createdAt)}</span>
                  </span>
                  {n.readAt ? null : <Badge tone="info">new</Badge>}
                </button>
              </li>
            ))}
          </ul>
        ) : null}
      </Card>
    </div>
  );
}
