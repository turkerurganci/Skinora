#!/usr/bin/env node
// T172i — tasarım dili kontrast ölçümü (WCAG 2.1, sRGB göreli parlaklık).
// globals.css'teki iki temanın `--sk-*` belirteçlerini doğrudan okur, metin/zemin
// çiftlerini hesaplar; AA altını listeler ve sıfırdan farklı çıkış koduyla biter.
// Çalıştır: `node scripts/contrast-check.mjs`.
//
// Ölçülen çiftler:
//   1. Opak zeminler (bg, surface, surface-2, raised) üstünde bütün metin renkleri.
//   2. Dolu düğmeler (accent-fg / accent, danger-fg / danger).
//   3. (S4-3) Yumuşak zeminler (`*-soft`: rozet, uyarı kutusu, bildirim kutusu)
//      her opak zeminin üstüne bindirilerek (saydamlık hesaplanır) — kendi `*-text`
//      rengi ve fg / fg-muted ile.
//   4. (T208, 04 §11.9) Pazar yeri: tanıtım bandı metni bandın zemini ve ışığı
//      üstünde, eşya zemini (`stage`) geçişin iki ucunda.
// Not: tur raporunun ölçümü `lab()` renklerini yanlış çözdüğü için geçersizdi;
// burada değerler hex ya da `rgb(r g b / a)` belirteçlerden okunur.

import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { dirname, join } from "node:path";

const here = dirname(fileURLToPath(import.meta.url));
const css = readFileSync(join(here, "..", "src", "app", "globals.css"), "utf8");

function readBlock(selector) {
  const start = css.indexOf(`${selector} {`);
  if (start < 0) throw new Error(`globals.css: ${selector} bulunamadı`);
  const end = css.indexOf("\n}", start);
  const tokens = {};
  for (const m of css.slice(start, end).matchAll(/--sk-([a-z0-9-]+):\s*([^;]+);/g)) {
    tokens[m[1]] = m[2].trim();
  }
  return tokens;
}

function parseColor(value) {
  const hex = /^#([0-9a-f]{6})$/i.exec(value);
  if (hex) {
    const n = parseInt(hex[1], 16);
    return { r: (n >> 16) & 255, g: (n >> 8) & 255, b: n & 255, a: 1 };
  }
  const rgb = /^rgb\(\s*(\d+)\s+(\d+)\s+(\d+)\s*(?:\/\s*([\d.]+))?\s*\)$/i.exec(value);
  if (rgb) {
    return { r: +rgb[1], g: +rgb[2], b: +rgb[3], a: rgb[4] === undefined ? 1 : +rgb[4] };
  }
  throw new Error(`çözülemeyen renk: ${value}`);
}

/** Saydam rengi opak zeminin üstüne bindirir. */
function over(top, base) {
  const mix = (t, b) => Math.round(t * top.a + b * (1 - top.a));
  return { r: mix(top.r, base.r), g: mix(top.g, base.g), b: mix(top.b, base.b), a: 1 };
}

function lum({ r, g, b }) {
  const c = [r, g, b].map((v) => {
    const s = v / 255;
    return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
}
function ratio(a, b) {
  const [l1, l2] = [lum(a), lum(b)].sort((x, y) => y - x);
  return (l1 + 0.05) / (l2 + 0.05);
}

const themes = {
  dark: readBlock('html:not([data-theme="light"])'),
  light: readBlock('html[data-theme="light"]'),
};

const OPAQUE = ["bg", "surface", "surface-2", "raised"];
const TEXTS = [
  "fg",
  "fg-muted",
  "fg-subtle",
  "accent-text",
  "success-text",
  "warning-text",
  "danger-text",
  "info-text",
];
const SOFT_FAMILIES = ["accent", "success", "warning", "danger", "info"];

let fail = 0;
let count = 0;
for (const [name, t] of Object.entries(themes)) {
  const c = (key) => parseColor(t[key]);
  const rows = [];
  for (const bgKey of OPAQUE) {
    for (const fgKey of TEXTS) rows.push([fgKey, bgKey, c(fgKey), c(bgKey)]);
  }
  rows.push(["accent-fg", "accent", c("accent-fg"), c("accent")]);
  rows.push(["danger-fg", "danger", c("danger-fg"), c("danger")]);
  for (const family of SOFT_FAMILIES) {
    for (const bgKey of OPAQUE) {
      const soft = over(c(`${family}-soft`), c(bgKey));
      for (const fgKey of [`${family}-text`, "fg", "fg-muted"]) {
        rows.push([fgKey, `${family}-soft/${bgKey}`, c(fgKey), soft]);
      }
    }
  }
  for (const bgKey of ["banner", "banner-glow"]) {
    for (const fgKey of ["banner-text", "banner-muted"]) rows.push([fgKey, bgKey, c(fgKey), c(bgKey)]);
  }
  // Ana düğme banttadır; üstündeki metin zaten accent-fg / accent satırında.
  for (const bgKey of ["stage-from", "stage-to"]) {
    for (const fgKey of ["fg", "fg-muted"]) rows.push([fgKey, bgKey, c(fgKey), c(bgKey)]);
  }
  console.log(`\n${name}`);
  for (const [f, b, fc, bc] of rows) {
    const r = ratio(fc, bc);
    const ok = r >= 4.5;
    count++;
    if (!ok) fail++;
    console.log(`  ${ok ? "ok  " : "FAIL"} ${f.padEnd(13)} on ${b.padEnd(22)} ${r.toFixed(2)}:1`);
  }
}
console.log(`\n${count} çift, ${fail} AA altı`);
process.exit(fail ? 1 : 0);
