import { describe, it, expect } from "vitest";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";
import { categoryForType } from "@/lib/utils/notification-icons";
import { AuditAction, NotificationType, TransactionStatus } from "@/types/enums";
import { TIMELINE_STEPS } from "@/components/common/TransactionTimeline";

/**
 * T134 — i18n katalog bekçisi.
 *
 * `check-i18n.mjs` proves the four locales agree with EACH OTHER. It cannot see
 * whether they agree with the enum: before T134 all four carried
 * `status.ITEM_ESCROWED` and none carried `status.SELLER_CONFIRMED`, and parity
 * was green the whole time — every locale was wrong in the same way.
 *
 * This test measures the other axis: catalogue → i18n, over every i18n block
 * that is KEYED BY an enum this frontend copies:
 *
 *   • `status`            ↔ ExtendedStatus (TransactionStatus + EMERGENCY_HOLD)
 *   • `timeline.step`     ↔ TIMELINE_STEPS
 *   • `adminAuditLog.action` ↔ AuditAction
 *   • `notificationsInbox.category` ↔ the S11 category of every NotificationType (T183)
 *
 * The first two fail LOUDLY when a key is missing — `StatusBadge` renders
 * `t(status)` and `TransactionTimeline` renders `t("step." + step)`, so a gap is
 * a runtime next-intl error on a real screen. The third fails QUIETLY, which is
 * why it needs a guard the most: `AuditLogTable` renders
 * `tAction.has(row.action) ? tAction(row.action) : row.action`, so a missing
 * label degrades to the raw enum name in S21 instead of throwing. T134's
 * validation found exactly that — the turn moved `AuditAction` 32 → 29 and left
 * this catalogue at 26 (`SETTLEMENT_CLEARED_ADMIN` unlabelled, retired
 * `BOT_STATUS_CHANGED` orphaned, three WP7/WP16 actions never added).
 *
 * SCOPE — state it, do not assume it. Other SCREAMING_SNAKE i18n blocks are not
 * keyed by an enum in `types/enums.ts` and are deliberately out of scope:
 * `adminAuditLog.category`, `adminFlags.signalType` and
 * `adminTransactions.statusGroup` are API projections/vocabularies, not enum
 * copies. `adminRoles.permissions` mirrors the backend `PermissionCatalog`,
 * which is a static class rather than a C# enum — T136 gave it its own guard in
 * `lib/admin/permissionCatalog.parity.test.ts`. The `adminSteamAccounts.*`
 * blocks that used to sit in this list were deleted outright in T136.
 */

const LOCALES = ["en", "tr", "es", "zh"] as const;
const messagesDir = join(dirname(fileURLToPath(import.meta.url)), "messages");

function load(locale: string): Record<string, Record<string, unknown>> {
  return JSON.parse(readFileSync(join(messagesDir, `${locale}.json`), "utf8"));
}

// StatusBadge's ExtendedStatus = TransactionStatus | "EMERGENCY_HOLD". The
// overlay is not an enum value (04 §C01 note) but it IS rendered as a badge,
// so the label catalogue must carry it.
const EXPECTED_STATUS_KEYS = [...Object.values(TransactionStatus), "EMERGENCY_HOLD"].sort();
const EXPECTED_STEP_KEYS = [...TIMELINE_STEPS].sort();
const EXPECTED_ACTION_KEYS = [...Object.values(AuditAction)].sort();
// NotificationRow renders `category.${categoryForType(type)}` over the row text.
const EXPECTED_CATEGORY_KEYS = [
  ...new Set(Object.values(NotificationType).map(categoryForType)),
].sort();

describe("i18n ↔ catalogue parity", () => {
  it("expects a non-trivial key set (guard checks itself)", () => {
    expect(EXPECTED_STATUS_KEYS).toHaveLength(13);
    expect(EXPECTED_STEP_KEYS).toHaveLength(6);
    expect(EXPECTED_ACTION_KEYS).toHaveLength(48); // T182: + 7 marketplace actions; T179: + OUTBOUND_ROW_RETRY_* (4), OUTBOUND_ROW_SETTLED
  });

  it.each(LOCALES)("%s status labels cover exactly ExtendedStatus (04 §C01)", (locale) => {
    expect(Object.keys(load(locale).status).sort()).toEqual(EXPECTED_STATUS_KEYS);
  });

  it.each(LOCALES)("%s timeline labels cover exactly TIMELINE_STEPS (04 §C05)", (locale) => {
    const timeline = load(locale).timeline as { step: Record<string, string> };
    expect(Object.keys(timeline.step).sort()).toEqual(EXPECTED_STEP_KEYS);
  });

  it.each(LOCALES)("%s audit-log action labels cover exactly AuditAction (04 §8.10)", (locale) => {
    const auditLog = load(locale).adminAuditLog as { action: Record<string, string> };
    expect(Object.keys(auditLog.action).sort()).toEqual(EXPECTED_ACTION_KEYS);
  });

  it.each(LOCALES)(
    "%s notification labels cover exactly the S11 categories (04 §7.7)",
    (locale) => {
      const inbox = load(locale).notificationsInbox as { category: Record<string, string> };
      expect(EXPECTED_CATEGORY_KEYS).toHaveLength(7); // T183: + marketplace
      expect(Object.keys(inbox.category).sort()).toEqual(EXPECTED_CATEGORY_KEYS);
      for (const [key, value] of Object.entries(inbox.category)) {
        expect(value.trim().length > 0, `category.${key}`).toBe(true);
      }
    },
  );

  it.each(LOCALES)("%s has no empty status, timeline or action label", (locale) => {
    const data = load(locale);
    const timeline = data.timeline as { step: Record<string, string> };
    const auditLog = data.adminAuditLog as { action: Record<string, string> };
    for (const [key, value] of Object.entries(data.status)) {
      expect(typeof value === "string" && value.trim().length > 0, `status.${key}`).toBe(true);
    }
    for (const [key, value] of Object.entries(timeline.step)) {
      expect(typeof value === "string" && value.trim().length > 0, `step.${key}`).toBe(true);
    }
    for (const [key, value] of Object.entries(auditLog.action)) {
      expect(typeof value === "string" && value.trim().length > 0, `action.${key}`).toBe(true);
    }
  });
});
