import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { useNavigate } from "react-router";
import { api } from "../api/client";
import { dateTime } from "../lib/format";
import { cx } from "./ui";

export interface Notification {
  id: string;
  companyId: string | null;
  category: string;
  title: string;
  body: string | null;
  link: string | null;
  createdAt: string;
  isRead: boolean;
}

interface NotificationList {
  items: Notification[];
  unread: number;
}

/** Links are relative to the company (for example /journals/{id}). */
export function notificationHref(n: Notification, fallbackCompanyId: string): string | null {
  if (!n.link) return null;
  return `/c/${n.companyId ?? fallbackCompanyId}${n.link.startsWith("/") ? n.link : `/${n.link}`}`;
}

export function NotificationBell({ companyId }: { companyId: string }) {
  const [open, setOpen] = useState(false);
  const panel = useRef<HTMLDivElement>(null);
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const list = useQuery({
    queryKey: ["notifications", companyId],
    queryFn: () => api.get<NotificationList>("/api/v1/notifications", { companyId }),
    refetchInterval: 60_000,
  });
  const refresh = () => void queryClient.invalidateQueries({ queryKey: ["notifications"] });

  useEffect(() => {
    if (!open) return;
    const close = (e: MouseEvent) => {
      if (panel.current && !panel.current.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener("mousedown", close);
    return () => document.removeEventListener("mousedown", close);
  }, [open]);

  const unread = list.data?.unread ?? 0;
  return (
    <div className="relative" ref={panel}>
      <button
        type="button"
        onClick={() => setOpen(!open)}
        className="relative rounded-md p-1.5 text-slate-600 hover:bg-slate-100"
        aria-label={unread ? `Notifications, ${unread} unread` : "Notifications"}
        aria-expanded={open}
      >
        <svg viewBox="0 0 20 20" fill="currentColor" className="size-5" aria-hidden>
          <path d="M10 2a6 6 0 0 0-6 6v3.6l-1.7 2.6A.75.75 0 0 0 3 15.4h14a.75.75 0 0 0 .7-1.2L16 11.6V8a6 6 0 0 0-6-6Zm0 16a2.5 2.5 0 0 1-2.45-2h4.9A2.5 2.5 0 0 1 10 18Z" />
        </svg>
        {unread > 0 && (
          <span className="absolute -top-0.5 -right-0.5 min-w-4 rounded-full bg-red-600 px-1 text-center text-[10px] leading-4 font-semibold text-white">
            {unread > 99 ? "99+" : unread}
          </span>
        )}
      </button>
      {open && (
        <div className="absolute top-9 left-0 z-20 w-80 rounded-lg bg-white shadow-lg ring-1 ring-slate-200">
          <div className="flex items-center justify-between border-b border-slate-200 px-3 py-2">
            <p className="text-sm font-semibold">Notifications</p>
            {unread > 0 && (
              <button
                type="button"
                className="text-xs font-medium text-brand-700 hover:underline"
                onClick={() => void api.post("/api/v1/notifications/read-all", undefined, { companyId }).then(refresh)}
              >
                Mark all read
              </button>
            )}
          </div>
          <ul className="max-h-96 divide-y divide-slate-100 overflow-y-auto">
            {(list.data?.items ?? []).length === 0 && <li className="px-3 py-6 text-center text-sm text-slate-500">Nothing new.</li>}
            {(list.data?.items ?? []).slice(0, 30).map((n) => (
              <li key={n.id}>
                <button
                  type="button"
                  className={cx("block w-full px-3 py-2 text-left hover:bg-slate-50", !n.isRead && "bg-brand-50/50")}
                  onClick={() => {
                    if (!n.isRead) void api.post("/api/v1/notifications/read", { ids: [n.id] }).then(refresh);
                    const href = notificationHref(n, companyId);
                    setOpen(false);
                    if (href) navigate(href);
                  }}
                >
                  <p className={cx("text-sm", !n.isRead && "font-semibold")}>{n.title}</p>
                  {n.body && <p className="line-clamp-2 text-xs text-slate-600">{n.body}</p>}
                  <p className="mt-0.5 text-xs text-slate-400">
                    {n.category} · {dateTime(n.createdAt)}
                  </p>
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </div>
  );
}
