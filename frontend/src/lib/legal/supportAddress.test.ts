import { readFileSync, readdirSync } from "node:fs";
import { join, relative, resolve } from "node:path";
import { describe, expect, it } from "vitest";
import { SUPPORT_EMAIL, SUPPORT_HREF } from "./operator";

/**
 * T229 — the support address is written once, in `operator.ts`. The texts carry
 * it as `{supportEmail}`, the buttons as `SUPPORT_HREF`; the e-mails the backend
 * sends name no support address at all. A second copy anywhere in the site or
 * the e-mail code would keep pointing at the old mailbox after a change.
 */
const REPO = resolve(__dirname, "../../../..");
const TREES = ["frontend/src", "backend/src"];
const SOURCE = "frontend/src/lib/legal/operator.ts";
const SUPPORT_ADDRESS =
  /\b(?:support|destek|soporte|help|helpdesk|contact|info)@[a-z0-9-]+\.[a-z]/i;
const TEXT_FILE = /\.(?:tsx?|json|cs|resx|html|cshtml)$/;
const SKIPPED = new Set(["bin", "obj", "node_modules"]);

function files(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) => {
    if (e.isDirectory()) return SKIPPED.has(e.name) ? [] : files(join(dir, e.name));
    return TEXT_FILE.test(e.name) && !/\.test\.tsx?$/.test(e.name) ? [join(dir, e.name)] : [];
  });
}

describe("support address (single source)", () => {
  it("is written in one file only, across the site and the e-mail code", () => {
    const found = TREES.flatMap((tree) => files(join(REPO, tree)))
      .filter((f) => SUPPORT_ADDRESS.test(readFileSync(f, "utf8")))
      .map((f) => relative(REPO, f).replaceAll("\\", "/"));
    expect(found).toEqual([SOURCE]);
  });

  it("the buttons open the address that is shown", () => {
    expect(SUPPORT_HREF).toBe(`mailto:${SUPPORT_EMAIL}`);
  });
});
