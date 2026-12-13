#!/usr/bin/env node
/**
 * e2e-due — is it time to ask the owner whether to run E2E?
 *
 * Since 2026-12-13 (owner decision) e2e.yml has no timer: it runs only on
 * demand. After a merge to main the owner is ASKED whether to run it, but only
 * when code the E2E suites exercise changed since the last fully green run; before
 * a trial deploy the question is asked whenever such code changed
 * (Docs/CI_CD_SETUP.md §1, Docs/DEPLOY_RUNBOOK.md §K.10). This script answers
 * "is the question due?". It never starts a run.
 *
 * Usage (from any checkout or worktree of this repo):
 *   node scripts/e2e-due.mjs              after a merge to main
 *   node scripts/e2e-due.mjs --deploy     before a trial deploy (ignores --decline)
 *   node scripts/e2e-due.mjs --decline    the owner said no: later merges ask
 *                                         only about changes after this point
 *   --target <rev>                        compare against <rev>, not origin/main
 *
 * Exit codes: 0 not due · 3 due, ask the owner · 1 could not decide, ask the owner.
 *
 * "Fully green" is judged per LEG, never by the run's conclusion: every E2E
 * job is continue-on-error, so a run with failing legs still concludes
 * "success" (measured: ci.yml run 48230120588 concluded success with seven
 * failed E2E legs).
 */

import { execFileSync } from "child_process";
import { existsSync, readFileSync, writeFileSync } from "fs";
import { dirname, resolve } from "path";
import { fileURLToPath } from "url";

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const MARKER_NAME = "skinora-e2e-declined";
const RUNS_TO_SCAN = 10;
const LIST_LIMIT = 5;

// What the suites exercise: the E2E harness, the fake sidecar, the e2e compose
// file and the services it boots (backend, frontend, nginx), plus the workflow
// itself. Same set as the e2e-stack path filter ci.yml carried until
// 2026-12-12, except that only e2e.yml counts among the workflows now.
export const E2E_PATHS = [
  "e2e/",
  "sidecar-fake/",
  "backend/",
  "frontend/",
  "nginx/",
  "docker-compose.e2e.yml",
  ".github/workflows/e2e.yml",
];

export function isE2ePath(path) {
  return E2E_PATHS.some((p) => (p.endsWith("/") ? path.startsWith(p) : path === p));
}

/** Every leg ran and succeeded. An empty job list is not green. */
export function isFullyGreen(jobs) {
  return Array.isArray(jobs) && jobs.length > 0 && jobs.every((j) => j.conclusion === "success");
}

/**
 * The newest candidate base: the one with the fewest commits up to the target.
 * distance(sha) returns that count, or null when sha is not an ancestor of the
 * target (such a candidate is dropped).
 */
export function newestBase(candidates, distance) {
  let best = null;
  for (const c of candidates) {
    const d = distance(c.sha);
    if (d === null || d === undefined) continue;
    if (!best || d < best.distance) best = { ...c, distance: d };
  }
  return best;
}

function git(...args) {
  return execFileSync("git", ["-C", ROOT, ...args], { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
}

function gh(...args) {
  return execFileSync("gh", args, { cwd: ROOT, encoding: "utf8", stdio: ["ignore", "pipe", "pipe"] }).trim();
}

function isAncestor(sha, target) {
  try {
    execFileSync("git", ["-C", ROOT, "merge-base", "--is-ancestor", sha, target], { stdio: "ignore" });
    return true;
  } catch {
    return false;
  }
}

const short = (sha) => String(sha).slice(0, 8);
const targetName = (rev, sha) => (sha.startsWith(rev) ? short(sha) : `${rev} ${short(sha)}`);

function main() {
  const args = process.argv.slice(2);
  const deploy = args.includes("--deploy");
  const decline = args.includes("--decline");
  const ti = args.indexOf("--target");
  const targetRev = ti >= 0 ? args[ti + 1] : "origin/main";
  if (!targetRev) throw new Error("--target bir revizyon ister");

  git("fetch", "-q", "origin", "main");
  const target = git("rev-parse", "--verify", `${targetRev}^{commit}`);
  const marker = resolve(ROOT, git("rev-parse", "--git-common-dir"), MARKER_NAME);

  if (decline) {
    writeFileSync(marker, target + "\n", "utf8");
    console.log(`Kaydedildi: ${short(target)} — sonraki merge'lerde yalnız bundan sonraki değişiklikler sorulur.`);
    console.log("Kurulum öncesi soru (--deploy) bu kaydı saymaz.");
    return 0;
  }

  const runs = JSON.parse(
    gh("run", "list", "--workflow", "e2e.yml", "--branch", "main", "--limit", "20",
      "--json", "databaseId,headSha,status,createdAt"),
  );
  const running = runs.filter((r) => r.status !== "completed");
  let green = null;
  for (const r of runs.filter((r) => r.status === "completed").slice(0, RUNS_TO_SCAN)) {
    const { jobs } = JSON.parse(gh("run", "view", String(r.databaseId), "--json", "jobs"));
    if (isFullyGreen(jobs)) {
      green = r;
      break;
    }
  }

  const candidates = [];
  if (green) {
    candidates.push({ sha: green.headSha, label: `son tam yeşil E2E (run ${green.databaseId}, ${green.createdAt.slice(0, 10)})` });
  }
  if (!deploy) {
    if (existsSync(marker)) {
      const declined = readFileSync(marker, "utf8").trim();
      if (declined) candidates.push({ sha: declined, label: "proje sahibi \"hayır\" dedi (--decline)" });
    }
    for (const r of running) candidates.push({ sha: r.headSha, label: `şu an çalışan E2E (run ${r.databaseId})` });
  }
  const base = newestBase(candidates, (sha) =>
    isAncestor(sha, target) ? Number(git("rev-list", "--count", `${sha}..${target}`)) : null,
  );

  const notes = [];
  if (deploy && running.length) {
    notes.push(`Not: main'de çalışan E2E var (run ${running.map((r) => r.databaseId).join(", ")}); bitmesini beklemek de bir seçenek.`);
  }

  if (!base) {
    console.log("E2E SORUSU GEREKLİ");
    console.log(`Karşılaştırılacak temel yok: main'de bütün bacakları yeşil bir E2E koşusu bulunamadı (son ${RUNS_TO_SCAN} tamamlanmış koşu).`);
    console.log(`Hedef: ${targetName(targetRev, target)}`);
    for (const n of notes) console.log(n);
    console.log("Evet: gh workflow run e2e.yml --ref main · Hayır: node scripts/e2e-due.mjs --decline");
    return 3;
  }

  const changed = base.distance === 0 ? [] : git("diff", "--name-only", base.sha, target).split("\n").filter(Boolean);
  const relevant = changed.filter(isE2ePath);
  const head = relevant.length ? "E2E SORUSU GEREKLİ" : "E2E SORUSU GEREKMİYOR";
  console.log(head);
  console.log(`Temel: ${short(base.sha)} — ${base.label}`);
  console.log(`Hedef: ${targetName(targetRev, target)}; arada ${base.distance} commit, ${changed.length} dosya değişti`);
  if (relevant.length) {
    const more = relevant.length > LIST_LIMIT ? ` … (+${relevant.length - LIST_LIMIT})` : "";
    console.log(`E2E'nin sınadığı değişen dosyalar (${relevant.length}): ${relevant.slice(0, LIST_LIMIT).join(", ")}${more}`);
  }
  for (const n of notes) console.log(n);
  if (relevant.length) {
    console.log("Evet: gh workflow run e2e.yml --ref main · Hayır: node scripts/e2e-due.mjs --decline");
    return 3;
  }
  return 0;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  let code;
  try {
    code = main();
  } catch (e) {
    console.log(`E2E DURUMU BELİRLENEMEDİ: ${String(e.message || e).split("\n")[0]}`);
    code = 1;
  }
  process.exit(code);
}
