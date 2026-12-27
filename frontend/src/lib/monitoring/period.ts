/** T172s — period picker ↔ URL ↔ query conversion (04 §8.12). */

export const PERIOD_PRESETS = ["24h", "7d", "30d", "90d", "custom"] as const;
export type PeriodPreset = (typeof PERIOD_PRESETS)[number];

export interface PeriodSelection {
  preset: PeriodPreset;
  /** Local calendar days, `yyyy-mm-dd`; only for `custom`. */
  from?: string;
  to?: string;
}

export interface ResolvedPeriod {
  /** UTC ISO. */
  from: string;
  to: string;
  /** Minutes the viewer's clock is ahead of UTC (Türkiye: 180). */
  tzOffset: number;
}

export const DEFAULT_PERIOD: PeriodSelection = { preset: "24h" };

/** The API accepts 366 days; one day of slack absorbs a clock change. */
export const MAX_CUSTOM_DAYS = 365;

const DAY_MS = 86_400_000;
const PRESET_DAYS = { "7d": 7, "30d": 30, "90d": 90 } as const;

function parseLocalDay(value: string | null | undefined): Date | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(value ?? "");
  if (!match) return null;
  const [year, month, day] = [Number(match[1]), Number(match[2]), Number(match[3])];
  const date = new Date(year, month - 1, day);
  // 2026-02-31 rolls over to March; that is not the day that was typed.
  return date.getMonth() === month - 1 && date.getDate() === day ? date : null;
}

export function toLocalDay(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

export type CustomRangeError = "missing" | "order" | "tooLong";

export function validateCustomRange(from?: string, to?: string): CustomRangeError | null {
  const start = parseLocalDay(from);
  const end = parseLocalDay(to);
  if (!start || !end) return "missing";
  if (end < start) return "order";
  const days = Math.round((end.getTime() - start.getTime()) / DAY_MS) + 1;
  return days > MAX_CUSTOM_DAYS ? "tooLong" : null;
}

/** Reads the URL; anything malformed falls back to the default period. */
export function parsePeriod(params: Pick<URLSearchParams, "get">): PeriodSelection {
  const preset = params.get("period");
  if (preset === "custom") {
    const from = params.get("from") ?? undefined;
    const to = params.get("to") ?? undefined;
    return validateCustomRange(from, to) === null ? { preset, from, to } : DEFAULT_PERIOD;
  }
  return (PERIOD_PRESETS as readonly string[]).includes(preset ?? "")
    ? { preset: preset as PeriodPreset }
    : DEFAULT_PERIOD;
}

/** URL parameters of a selection (`undefined` = remove the parameter). */
export function periodParams(period: PeriodSelection): Record<string, string | undefined> {
  const custom = period.preset === "custom";
  return {
    period: period.preset,
    from: custom ? period.from : undefined,
    to: custom ? period.to : undefined,
  };
}

/**
 * Turns the selection into the API range at `now`.
 *
 * "Last 24 hours" is rolling. The day presets start at local midnight so every
 * daily bar is a whole day, today being the last one: 7 days = today and the
 * six days before it.
 */
export function resolvePeriod(period: PeriodSelection, now: Date = new Date()): ResolvedPeriod {
  const tzOffset = -now.getTimezoneOffset() || 0;
  if (period.preset === "custom") {
    const from = parseLocalDay(period.from);
    const to = parseLocalDay(period.to);
    if (from && to) {
      const end = new Date(to.getFullYear(), to.getMonth(), to.getDate(), 23, 59, 59, 999);
      return { from: from.toISOString(), to: end.toISOString(), tzOffset };
    }
  }
  if (period.preset === "7d" || period.preset === "30d" || period.preset === "90d") {
    const start = new Date(
      now.getFullYear(),
      now.getMonth(),
      now.getDate() - (PRESET_DAYS[period.preset] - 1),
    );
    return { from: start.toISOString(), to: now.toISOString(), tzOffset };
  }
  return {
    from: new Date(now.getTime() - DAY_MS).toISOString(),
    to: now.toISOString(),
    tzOffset,
  };
}

/** The last `days` calendar days including today, as a custom selection. */
export function lastDays(days: number, now: Date = new Date()): PeriodSelection {
  const start = new Date(now.getFullYear(), now.getMonth(), now.getDate() - (days - 1));
  return { preset: "custom", from: toLocalDay(start), to: toLocalDay(now) };
}
