"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { updateAdminSetting } from "@/lib/api/admin";
import { ApiError } from "@/lib/api/client";

/** AD9 409 — another admin saved the setting meanwhile (07 §9.9); nothing was written. */
export function isSettingConflict(error: unknown): boolean {
  return error instanceof ApiError && error.code === "SETTING_CHANGED_CONCURRENTLY";
}

/**
 * AD9 — update a single setting ("Kaydet", 04 §8.6). On success the whole
 * `["admin","settings"]` cache is invalidated so the row reflects the persisted
 * value (and `updatedAt`) the backend returned. After a conflict it is read again
 * too: the admin is asked to look at the other admin's value.
 */
export function useUpdateSetting() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: ({ key, value }: { key: string; value: string }) => updateAdminSetting(key, value),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["admin", "settings"] });
    },
    onError: (error) => {
      if (isSettingConflict(error)) {
        queryClient.invalidateQueries({ queryKey: ["admin", "settings"] });
      }
    },
  });
}
