#!/usr/bin/env node
// T172i — tasarım dili kontrast ölçümü (WCAG 2.1, sRGB göreli parlaklık).
// globals.css'teki iki temanın metin/zemin çiftlerini hesaplar; AA altını
// listeler ve sıfırdan farklı çıkış koduyla biter. Çalıştır: `node scripts/contrast-check.mjs`.
// Not: tur raporunun ölçümü `lab()` renklerini yanlış çözdüğü için geçersizdi;
// burada değerler doğrudan hex belirteçlerden okunur.

const themes = {
  dark: {
    bg: "#0b0e14", surface: "#121722", surface2: "#1a2130", raised: "#1d2535",
    fg: "#e8edf5", fgMuted: "#a6b1c4", fgSubtle: "#8591a7",
    accent: "#2dd4bf", accentFg: "#042f2e", accentText: "#2dd4bf",
    success: "#86efac", warning: "#fcd34d", danger: "#fca5a5", dangerBtn: "#f87171", dangerFg: "#1f0707",
    info: "#cbd5e1",
  },
  light: {
    bg: "#f4f6f9", surface: "#ffffff", surface2: "#f1f4f8", raised: "#ffffff",
    fg: "#0f1520", fgMuted: "#4a5568", fgSubtle: "#5f6b80",
    accent: "#0f766e", accentFg: "#ffffff", accentText: "#0f766e",
    success: "#166534", warning: "#92400e", danger: "#b91c1c", dangerBtn: "#dc2626", dangerFg: "#ffffff",
    info: "#334155",
  },
};

function lum(hex) {
  const n = parseInt(hex.slice(1), 16);
  const c = [(n >> 16) & 255, (n >> 8) & 255, n & 255].map((v) => {
    const s = v / 255;
    return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * c[0] + 0.7152 * c[1] + 0.0722 * c[2];
}
function ratio(a, b) {
  const [l1, l2] = [lum(a), lum(b)].sort((x, y) => y - x);
  return (l1 + 0.05) / (l2 + 0.05);
}

let fail = 0;
for (const [name, t] of Object.entries(themes)) {
  const pairs = [];
  for (const bgKey of ["bg", "surface", "surface2", "raised"]) {
    for (const fgKey of ["fg", "fgMuted", "fgSubtle", "accentText", "success", "warning", "danger", "info"]) {
      pairs.push([fgKey, bgKey, 4.5]);
    }
  }
  pairs.push(["accentFg", "accent", 4.5], ["dangerFg", "dangerBtn", 4.5]);
  console.log(`\n${name}`);
  for (const [f, b, min] of pairs) {
    const r = ratio(t[f], t[b]);
    const ok = r >= min;
    if (!ok) fail++;
    console.log(`  ${ok ? "ok  " : "FAIL"} ${f.padEnd(10)} on ${b.padEnd(8)} ${r.toFixed(2)}:1`);
  }
}
process.exit(fail ? 1 : 0);
