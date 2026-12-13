import { test, describe } from "node:test";
import assert from "node:assert/strict";
import { isE2ePath, isFullyGreen, newestBase } from "./e2e-due.mjs";

/**
 * Run with: node --test scripts/e2e-due.test.mjs
 *
 * Only the decisions are tested here; the git/gh plumbing is exercised by
 * running the script itself (it needs the network and the real repository).
 */

describe("isE2ePath", () => {
  for (const p of [
    "backend/src/Skinora.API/Program.cs",
    "frontend/src/app/page.tsx",
    "e2e/tests/happy-path.spec.ts",
    "sidecar-fake/server.js",
    "nginx/nginx.conf",
    "docker-compose.e2e.yml",
    ".github/workflows/e2e.yml",
  ]) {
    test(`counts ${p}`, () => assert.equal(isE2ePath(p), true));
  }
  for (const p of [
    "Docs/CI_CD_SETUP.md",
    ".github/workflows/ci.yml",
    "docker-compose.yml",
    "docker-compose.trial.yml",
    "scripts/e2e-due.mjs",
    "sidecar-steam/src/index.ts",
    "backend",
    "e2e.yml",
    "backend-old/x.cs",
  ]) {
    test(`ignores ${p}`, () => assert.equal(isE2ePath(p), false));
  }
});

describe("isFullyGreen", () => {
  const ok = { conclusion: "success" };
  test("every leg succeeded", () => assert.equal(isFullyGreen([ok, ok]), true));
  test("a failed leg is not green, even though the run concluded success", () =>
    assert.equal(isFullyGreen([ok, { conclusion: "failure" }]), false));
  test("a cancelled leg is not green", () => assert.equal(isFullyGreen([ok, { conclusion: "cancelled" }]), false));
  test("a skipped leg is not green", () => assert.equal(isFullyGreen([ok, { conclusion: "skipped" }]), false));
  test("no jobs is not green", () => assert.equal(isFullyGreen([]), false));
  test("missing job list is not green", () => assert.equal(isFullyGreen(undefined), false));
});

describe("newestBase", () => {
  const distances = { a: 5, b: 2, c: null, d: 0 };
  const distance = (sha) => distances[sha];
  test("picks the candidate closest to the target", () =>
    assert.equal(newestBase([{ sha: "a" }, { sha: "b" }], distance).sha, "b"));
  test("drops candidates that are not ancestors of the target", () =>
    assert.equal(newestBase([{ sha: "c" }, { sha: "a" }], distance).sha, "a"));
  test("a candidate at the target itself wins with distance 0", () => {
    const base = newestBase([{ sha: "a" }, { sha: "d" }], distance);
    assert.equal(base.sha, "d");
    assert.equal(base.distance, 0);
  });
  test("keeps the label", () =>
    assert.equal(newestBase([{ sha: "b", label: "son yeşil" }], distance).label, "son yeşil"));
  test("no usable candidate gives null", () => assert.equal(newestBase([{ sha: "c" }], distance), null));
  test("no candidates gives null", () => assert.equal(newestBase([], distance), null));
});
