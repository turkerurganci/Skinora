import { describe, expect, it } from "vitest";
import en from "./messages/en.json";
import tr from "./messages/tr.json";
import es from "./messages/es.json";
import zh from "./messages/zh.json";
import {
  ACTIVITY_TYPES,
  ATTENTION_KEYS,
  COMPONENT_KEYS,
  FUNNEL_STAGES,
  HELP_KEYS,
  KPI_GROUPS,
  KPI_KEYS,
  KPI_POLARITY,
  LOGIN_REJECTION_REASONS,
  MONITORING_TABS,
  NOTIFICATION_ERROR_KINDS,
  ROUTE_LABEL_IDS,
  TRANSACTION_TRIGGERS,
  VISITOR_ERROR_CODES,
  VISIT_END_REASONS,
} from "@/lib/monitoring/catalog";
import { ACTION_KEYS } from "@/lib/telemetry/actionKeys";
import {
  BlockchainTransactionStatus,
  BlockchainTransactionType,
  DisputeStatus,
  DisputeType,
  FraudFlagType,
  ReviewStatus,
} from "@/types/enums";

/**
 * T172s — every key the monitoring API can send has a readable text in every
 * language. `check-i18n` only proves that the languages agree with each other.
 */
const LOCALES = { en, tr, es, zh } as const;

const LISTS: Record<string, readonly string[]> = {
  tabs: MONITORING_TABS,
  kpis: KPI_KEYS,
  activityTypes: ACTIVITY_TYPES,
  reasons: LOGIN_REJECTION_REASONS,
  endReasons: VISIT_END_REASONS,
  components: COMPONENT_KEYS,
  triggers: TRANSACTION_TRIGGERS,
  errors: VISITOR_ERROR_CODES,
  actions: ACTION_KEYS,
  routes: Object.values(ROUTE_LABEL_IDS),
  "funnel.stages": FUNNEL_STAGES,
  "activity.notificationErrors": NOTIFICATION_ERROR_KINDS,
  movements: Object.values(BlockchainTransactionType),
  movementStatus: Object.values(BlockchainTransactionStatus),
  disputeTypes: Object.values(DisputeType),
  disputeStatus: Object.values(DisputeStatus),
  flagTypes: Object.values(FraudFlagType),
  flagStatus: Object.values(ReviewStatus),
  "attention.items": ATTENTION_KEYS,
  helpTopics: [...KPI_KEYS, ...HELP_KEYS],
};

type Tree = { [key: string]: string | Tree };

const at = (root: Tree, path: string) =>
  path
    .split(".")
    .reduce<
      string | Tree | undefined
    >((node, key) => (typeof node === "object" ? node[key] : undefined), root);

const texts = (node: string | Tree): string[] =>
  typeof node === "string" ? [node] : Object.values(node).flatMap(texts);

describe.each(Object.entries(LOCALES))("adminMonitoring texts — %s", (_locale, messages) => {
  const block = messages.adminMonitoring as unknown as Tree;

  it.each(Object.entries(LISTS))("%s: one text for every key", (path, keys) => {
    expect(keys.length).toBeGreaterThan(0);
    const missing = keys.filter((key) => {
      const value = at(block, `${path}.${key}`);
      return value === undefined || texts(value).some((text) => text.trim() === "");
    });
    expect(missing).toEqual([]);
  });

  it("every explanation answers all three questions", () => {
    for (const key of LISTS.helpTopics) {
      expect(Object.keys(at(block, `helpTopics.${key}`) as Tree), key).toEqual([
        "what",
        "how",
        "action",
      ]);
    }
  });

  it("every attention row says what is wrong and what to do", () => {
    for (const key of ATTENTION_KEYS) {
      expect(at(block, `attention.items.${key}.title`), key).toContain("{count}");
      expect(at(block, `attention.items.${key}.action`), key).toEqual(expect.any(String));
    }
  });

  it("no text shows a raw code (UPPER_CASE_NAME)", () => {
    expect(texts(block).filter((text) => /\b[A-Z]{2,}_[A-Z_]+\b/.test(text))).toEqual([]);
  });

  it("the menu entry and the permission have names", () => {
    expect(messages.adminNav.monitoring).toBeTruthy();
    expect(messages.adminRoles.permissions.VIEW_MONITORING).toBeTruthy();
  });
});

describe("KPI catalogue", () => {
  it("every KPI stands in exactly one group and has a polarity", () => {
    const grouped = KPI_GROUPS.flatMap((group) => [...group.kpis]);
    expect([...grouped].sort()).toEqual([...KPI_KEYS].sort());
    expect(Object.keys(KPI_POLARITY).sort()).toEqual([...KPI_KEYS].sort());
  });
});
