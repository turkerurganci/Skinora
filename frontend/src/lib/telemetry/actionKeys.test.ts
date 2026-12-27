import { readFileSync, readdirSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";
import { describe, expect, it } from "vitest";
import { ACTION_KEYS, isActionKey } from "./actionKeys";

const src = join(dirname(fileURLToPath(import.meta.url)), "..", "..");

function componentSources(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return entry.name === "monitoring" ? [] : componentSources(path);
    return entry.name.endsWith(".tsx") && !entry.name.endsWith(".test.tsx")
      ? [readFileSync(path, "utf8")]
      : [];
  });
}

const code = [...componentSources(join(src, "app")), ...componentSources(join(src, "components"))]
  // A key that only appears in a comment is not used.
  .map((text) => text.replace(/\/\*[\s\S]*?\*\//g, "").replace(/^\s*\/\/.*$/gm, ""))
  .join("\n");

describe("T172s — action catalogue", () => {
  it("has no key that the interface never uses", () => {
    expect(ACTION_KEYS.filter((key) => !code.includes(`"${key}"`))).toEqual([]);
  });

  it("covers every key written on an element", () => {
    const written = [...code.matchAll(/data-track="([^"]*)"/g)].map((m) => m[1]);
    expect(written.length).toBeGreaterThan(25);
    expect(written.filter((key) => !isActionKey(key))).toEqual([]);
  });

  it("has no duplicates and only plain constant names", () => {
    expect(new Set(ACTION_KEYS).size).toBe(ACTION_KEYS.length);
    for (const key of ACTION_KEYS) expect(key).toMatch(/^[A-Z][A-Z0-9_]*$/);
  });

  it("takes the extra word only from a closed set, never from user input", () => {
    // `data-track-detail` may name a network, channel, language or theme.
    const details = [...code.matchAll(/data-track-detail=\{([^}]*)\}/g)].map((m) => m[1]);
    expect(details.length).toBeGreaterThan(0);
    for (const expression of details) {
      expect(["network", "option.network", "channel", "locale", "value", "next"]).toContain(
        expression,
      );
    }
  });
});
