import { readFileSync, readdirSync } from "node:fs";
import { join, relative, resolve } from "node:path";
import { describe, expect, it } from "vitest";
import { SUPPORT_EMAIL, SUPPORT_HREF } from "./operator";

/**
 * T229 — the support address is written once, in `operator.ts`. The texts carry
 * it as `{supportEmail}`, the buttons as `SUPPORT_HREF`; the e-mails the backend
 * sends name no support address at all. A second copy anywhere in the site or
 * the e-mail code would keep pointing at the old mailbox after a change.
 *
 * T231 — every address on our own domains counts, whatever stands before the
 * `@`; the few that are allowed are listed one by one.
 */
const REPO = resolve(__dirname, "../../../..");
const TREES = ["frontend/src", "backend/src"];
const SOURCE = "frontend/src/lib/legal/operator.ts";
const ALLOWED = [
  // The sender of our e-mails; nobody reads it.
  "backend/src/Skinora.API/appsettings.json noreply@getskinora.com",
  "backend/src/Skinora.Shared/Email/ResendSettings.cs noreply@getskinora.com",
  // The first and the last stand in the comment that explains the choice.
  `${SOURCE} admin@getskinora.com`,
  `${SOURCE} ${SUPPORT_EMAIL}`,
  `${SOURCE} support@skinora.app`,
];
const OWN_ADDRESS = /[^\s@"'`<>()[\]{},;:/|=]+@(?:[a-z0-9-]+\.)*(?:get)?skinora\.[a-z]+/gi;
/** A mailbox with a support-like name on any other domain. */
const SUPPORT_ADDRESS =
  /\b(?:support|destek|soporte|help|helpdesk|contact|info)@[a-z0-9-]+\.[a-z]+/gi;
const TEXT_FILE = /\.(?:tsx?|json|cs|resx|html|cshtml)$/;
const SKIPPED = new Set(["bin", "obj", "node_modules"]);

function files(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) => {
    if (e.isDirectory()) return SKIPPED.has(e.name) ? [] : files(join(dir, e.name));
    return TEXT_FILE.test(e.name) && !/\.test\.tsx?$/.test(e.name) ? [join(dir, e.name)] : [];
  });
}

function addresses(text: string): string[] {
  const found = [OWN_ADDRESS, SUPPORT_ADDRESS].flatMap((p) => text.match(p) ?? []);
  return [...new Set(found.map((a) => a.toLowerCase()))];
}

describe("support address (single source)", () => {
  it("is written in one file only, across the site and the e-mail code", () => {
    const found = TREES.flatMap((tree) => files(join(REPO, tree))).flatMap((f) =>
      addresses(readFileSync(f, "utf8")).map(
        (a) => `${relative(REPO, f).replaceAll("\\", "/")} ${a}`,
      ),
    );
    expect(found.sort()).toEqual([...ALLOWED].sort());
  });

  it.each([
    ["Yaz: yardim@getskinora.com.", "yardim@getskinora.com"],
    ['href="mailto:iletişim@getskinora.com"', "iletişim@getskinora.com"],
    ["<p>Skinora <ekip.tr+1@mail.getskinora.com></p>", "ekip.tr+1@mail.getskinora.com"],
    ["Ayuda@Skinora.app", "ayuda@skinora.app"],
    ["support@example.com", "support@example.com"],
  ])("sees the address in %s", (text, address) => {
    expect(addresses(text)).toEqual([address]);
  });

  it("the buttons open the address that is shown", () => {
    expect(SUPPORT_HREF).toBe(`mailto:${SUPPORT_EMAIL}`);
  });
});
