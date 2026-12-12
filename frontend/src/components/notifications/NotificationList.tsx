"use client";

import type { NotificationListItem } from "@/lib/api/notifications";
import { NotificationRow } from "./NotificationRow";

export interface NotificationListProps {
  items: readonly NotificationListItem[];
}

export function NotificationList({ items }: NotificationListProps) {
  return (
    <ul role="list" className="surface-card divide-y divide-line overflow-hidden">
      {items.map((notification) => (
        <li key={notification.id}>
          <NotificationRow notification={notification} />
        </li>
      ))}
    </ul>
  );
}
