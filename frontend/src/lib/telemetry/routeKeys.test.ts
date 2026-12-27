import { readdirSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";
import { describe, expect, it } from "vitest";
import { routing } from "@/i18n/routing";
import { ROUTE_LABEL_IDS } from "@/lib/monitoring/catalog";
import { PAGE_VIEW_ROUTE_KEYS, stripLocale, toRouteKey, transactionIdOf } from "./routeKeys";

const here = dirname(fileURLToPath(import.meta.url));
const APP_DIR = join(here, "..", "..", "app", "[locale]");
const TX = "0b7c1c2e-6f0a-4a57-9a55-1d2f3a4b5c6d";

/** Every page of the app as a route key, route groups dropped. */
function pages(dir: string, prefix = ""): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    if (entry.isDirectory()) {
      const group = entry.name.startsWith("(") && entry.name.endsWith(")");
      return pages(join(dir, entry.name), group ? prefix : `${prefix}/${entry.name}`);
    }
    return entry.name === "page.tsx" ? [prefix || "/"] : [];
  });
}

const measured = pages(APP_DIR).filter((key) => !/^\/(admin|dev)(\/|$)/.test(key));

describe("T172s — page allow-list", () => {
  it("lists every page of the app except admin and dev, and nothing else", () => {
    expect(measured.length).toBeGreaterThan(15);
    expect([...PAGE_VIEW_ROUTE_KEYS].sort()).toEqual([...new Set(measured)].sort());
  });

  it("has a readable name for every page", () => {
    expect(Object.keys(ROUTE_LABEL_IDS).sort()).toEqual([...PAGE_VIEW_ROUTE_KEYS].sort());
  });

  it.each([
    ["/", "/"],
    ["/dashboard", "/dashboard"],
    ["/transactions/new", "/transactions/new"],
    [`/transactions/${TX}`, "/transactions/[id]"],
    ["/invite/s3cr3t-token", "/invite/[token]"],
    ["/users/76561198000000001", "/users/[steamId]"],
    ["/no/such/page", "/[...rest]"],
    ["/dashboard/extra", "/[...rest]"],
  ])("%s → %s", (path, key) => {
    expect(toRouteKey(path)).toBe(key);
  });

  it("does not measure the admin panel or the dev pages", () => {
    for (const path of ["/admin", "/admin/monitoring", `/admin/transactions/${TX}`, "/dev/ui"]) {
      expect(toRouteKey(path)).toBeNull();
    }
  });

  it("drops the locale, and only the locale", () => {
    for (const locale of routing.locales) {
      expect(stripLocale(`/${locale}/dashboard`, routing.locales)).toBe("/dashboard");
      expect(stripLocale(`/${locale}`, routing.locales)).toBe("/");
    }
    expect(stripLocale("/transactions/tr", routing.locales)).toBe("/transactions/tr");
  });

  it("reports a transaction id only from the transaction page, and only a real one", () => {
    expect(transactionIdOf(`/transactions/${TX}`)).toBe(TX);
    expect(transactionIdOf("/transactions/new")).toBeNull();
    expect(transactionIdOf(`/invite/${TX}`)).toBeNull();
    expect(transactionIdOf(`/transactions/${TX}/more`)).toBeNull();
  });
});
