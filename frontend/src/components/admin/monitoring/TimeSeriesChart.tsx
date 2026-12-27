"use client";

import { useCallback, useState, type KeyboardEvent, type PointerEvent } from "react";
import { useLocale, useTranslations } from "next-intl";
import { Button } from "@/components/ui/Button";
import type { Bucket } from "@/lib/api/monitoring";
import { formatNumber } from "@/lib/utils/format";
import { cn } from "@/lib/utils/cn";
import { NoData } from "./primitives";

export interface ChartSeries {
  key: string;
  label: string;
  /** `null` = nothing was recorded (not zero). */
  values: readonly (number | null)[];
}

export interface TimeSeriesChartProps {
  title: string;
  starts: readonly string[];
  bucket: Bucket;
  series: readonly ChartSeries[];
  /** Name of the vertical axis, with its unit. */
  unit: string;
  format: (value: number) => string;
  kind?: "line" | "bar";
}

const HEIGHT = 208;
const PAD = { top: 10, right: 12, bottom: 26, left: 48 };
/** Fixed order; the colour belongs to the series, never to its rank. */
const TONES = [
  { stroke: "stroke-chart-1", fill: "fill-chart-1", swatch: "bg-chart-1", dash: undefined },
  { stroke: "stroke-chart-2", fill: "fill-chart-2", swatch: "bg-chart-2", dash: "6 4" },
  { stroke: "stroke-chart-3", fill: "fill-chart-3", swatch: "bg-chart-3", dash: "2 4" },
] as const;

/** Round axis: 0 … a clean number at or above the peak, whole steps for counts. */
export function niceTicks(peak: number): number[] {
  if (peak <= 0) return [0, 1];
  const rough = peak / 4;
  const power = 10 ** Math.floor(Math.log10(rough));
  const factor = [1, 2, 5, 10].find((f) => f * power >= rough) ?? 10;
  const step = Math.max(1, factor * power);
  const ticks: number[] = [];
  for (let value = 0; ; value += step) {
    ticks.push(value);
    if (value >= peak) return ticks;
  }
}

/** Line pieces between the gaps: `[[0,1],[4,5,6]]`. */
export function segments(values: readonly (number | null)[]): number[][] {
  const result: number[][] = [];
  let open: number[] | null = null;
  values.forEach((value, i) => {
    if (value === null) {
      open = null;
      return;
    }
    if (!open) {
      open = [];
      result.push(open);
    }
    open.push(i);
  });
  return result;
}

/**
 * T172s — line / column chart drawn as inline SVG (no chart library). The value
 * under the pointer, or under the arrow keys, is written in words above the
 * plot; the same numbers are one press away as a table.
 */
export function TimeSeriesChart({
  title,
  starts,
  bucket,
  series,
  unit,
  format,
  kind = "line",
}: TimeSeriesChartProps) {
  const t = useTranslations("adminMonitoring");
  const locale = useLocale();
  const [asTable, setAsTable] = useState(false);
  const [active, setActive] = useState<number | null>(null);
  const [width, setWidth] = useState(560);

  const measure = useCallback((node: HTMLDivElement | null) => {
    if (!node || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry.contentRect.width > 0) setWidth(entry.contentRect.width);
    });
    observer.observe(node);
    return () => observer.disconnect();
  }, []);

  const count = starts.length;
  const known = series.flatMap((s) => s.values.filter((v): v is number => v !== null));
  if (count === 0 || known.length === 0) return <NoData>{t("noData")}</NoData>;

  const ticks = niceTicks(Math.max(...known));
  const top = ticks[ticks.length - 1];
  const plotWidth = Math.max(60, width - PAD.left - PAD.right);
  const plotHeight = HEIGHT - PAD.top - PAD.bottom;
  const band = plotWidth / count;
  const x = (i: number) => PAD.left + band * (i + 0.5);
  const y = (value: number) => PAD.top + plotHeight * (1 - value / top);

  const hour = new Intl.DateTimeFormat(locale, { hour: "2-digit", minute: "2-digit" });
  const day = new Intl.DateTimeFormat(locale, { day: "numeric", month: "short" });
  const full = new Intl.DateTimeFormat(
    locale,
    bucket === "HOUR"
      ? { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" }
      : { weekday: "short", day: "numeric", month: "long" },
  );
  const axis = (iso: string) => (bucket === "HOUR" ? hour : day).format(new Date(iso));
  const compact = (value: number) =>
    formatNumber(
      value,
      locale,
      top >= 10_000 ? { notation: "compact", maximumFractionDigits: 1 } : undefined,
    );

  const every = Math.max(1, Math.ceil(count / Math.max(2, Math.floor(plotWidth / 72))));
  const index = active === null ? null : Math.min(active, count - 1);
  const valueText = (value: number | null) => (value === null ? t("noData") : format(value));
  const describe = (i: number) =>
    `${full.format(new Date(starts[i]))}: ${series
      .map((s) => `${s.label} ${valueText(s.values[i])}`)
      .join(", ")}`;

  function onPointer(event: PointerEvent<SVGSVGElement>) {
    const rect = event.currentTarget.getBoundingClientRect();
    const i = Math.floor((event.clientX - rect.left - PAD.left) / band);
    setActive(Math.min(count - 1, Math.max(0, i)));
  }

  function onKey(event: KeyboardEvent) {
    const from = index ?? count - 1;
    const target = {
      ArrowLeft: index === null ? from : from - 1,
      ArrowRight: index === null ? from : from + 1,
      Home: 0,
      End: count - 1,
    }[event.key];
    if (event.key === "Escape") setActive(null);
    if (target === undefined) return;
    event.preventDefault();
    setActive(Math.min(count - 1, Math.max(0, target)));
  }

  return (
    <div ref={measure} className="min-w-0">
      <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
        <ul className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-fg-muted">
          {series.length > 1 &&
            series.map((s, i) => (
              <li key={s.key} className="flex items-center gap-1.5">
                <svg width="18" height="8" aria-hidden="true">
                  <line
                    x1="0"
                    x2="18"
                    y1="4"
                    y2="4"
                    strokeWidth="2.5"
                    strokeDasharray={TONES[i].dash}
                    className={TONES[i].stroke}
                  />
                </svg>
                {s.label}
              </li>
            ))}
        </ul>
        <Button variant="ghost" size="sm" onClick={() => setAsTable((v) => !v)}>
          {asTable ? t("chart.asChart") : t("chart.asTable")}
        </Button>
      </div>

      {asTable ? (
        <div className="max-h-72 overflow-auto rounded-[var(--radius-control)] border border-line">
          <table className="w-full text-left text-sm" aria-label={title}>
            <thead className="sticky top-0 bg-surface-2 text-xs text-fg-subtle">
              <tr>
                <th scope="col" className="px-3 py-2 font-medium">
                  {t("chart.time")}
                </th>
                {series.map((s) => (
                  <th key={s.key} scope="col" className="px-3 py-2 text-right font-medium">
                    {s.label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {starts.map((start, i) => (
                <tr key={start} className="border-t border-line">
                  <td className="px-3 py-1.5 text-fg-muted">{full.format(new Date(start))}</td>
                  {series.map((s) => (
                    <td key={s.key} className="px-3 py-1.5 text-right text-fg num">
                      {valueText(s.values[i])}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <div
          role="slider"
          tabIndex={0}
          aria-label={t("chart.slider", { title })}
          aria-valuemin={0}
          aria-valuemax={count - 1}
          aria-valuenow={index ?? count - 1}
          aria-valuetext={describe(index ?? count - 1)}
          onKeyDown={onKey}
          onBlur={() => setActive(null)}
          className="rounded-[var(--radius-control)]"
        >
          {/* Fixed height: pointing at the chart must not move the page. */}
          <p className="min-h-9 text-xs leading-[18px] text-fg-muted" data-testid="chart-readout">
            {index === null ? (
              <span className="text-fg-subtle">{t("chart.hint", { unit })}</span>
            ) : (
              <>
                <span className="font-semibold text-fg">
                  {full.format(new Date(starts[index]))}
                </span>
                {series.map((s, i) => (
                  <span key={s.key} className="ml-3 inline-flex items-center gap-1.5">
                    <span
                      className={cn("h-2 w-2 rounded-full", TONES[i].swatch)}
                      aria-hidden="true"
                    />
                    {s.label}{" "}
                    <span className="font-semibold text-fg num">{valueText(s.values[index])}</span>
                  </span>
                ))}
              </>
            )}
          </p>
          <svg
            width="100%"
            height={HEIGHT}
            viewBox={`0 0 ${width} ${HEIGHT}`}
            aria-hidden="true"
            className="block touch-pan-y"
            onPointerMove={onPointer}
            onPointerDown={onPointer}
            onPointerLeave={() => setActive(null)}
          >
            {ticks.map((tick) => (
              <g key={tick}>
                <line
                  x1={PAD.left}
                  x2={width - PAD.right}
                  y1={y(tick)}
                  y2={y(tick)}
                  className={tick === 0 ? "stroke-line-strong" : "stroke-line"}
                />
                <text
                  x={PAD.left - 8}
                  y={y(tick) + 4}
                  textAnchor="end"
                  className="fill-fg-subtle text-[11px] num"
                >
                  {compact(tick)}
                </text>
              </g>
            ))}
            {starts.map((start, i) =>
              i % every === 0 ? (
                <text
                  key={start}
                  x={x(i)}
                  y={HEIGHT - 8}
                  textAnchor="middle"
                  className="fill-fg-subtle text-[11px]"
                >
                  {axis(start)}
                </text>
              ) : null,
            )}
            {index !== null && (
              <line
                x1={x(index)}
                x2={x(index)}
                y1={PAD.top}
                y2={PAD.top + plotHeight}
                className="stroke-fg-subtle"
              />
            )}
            {kind === "bar"
              ? series[0].values.map((value, i) => {
                  if (!value) return null;
                  const barWidth = Math.min(24, Math.max(1, band - 2));
                  const height = plotHeight * (value / top);
                  const r = Math.min(4, barWidth / 2, height);
                  const left = x(i) - barWidth / 2;
                  const base = PAD.top + plotHeight;
                  return (
                    <path
                      key={starts[i]}
                      d={`M${left},${base}v${-(height - r)}q0,${-r} ${r},${-r}h${barWidth - 2 * r}q${r},0 ${r},${r}v${height - r}z`}
                      className={cn("fill-chart-1", index !== null && index !== i && "opacity-60")}
                    />
                  );
                })
              : series.map((s, si) => (
                  <g key={s.key}>
                    {segments(s.values).map((piece) => (
                      <g key={piece[0]}>
                        {piece.length > 1 ? (
                          <polyline
                            points={piece.map((i) => `${x(i)},${y(s.values[i]!)}`).join(" ")}
                            fill="none"
                            strokeWidth={2}
                            strokeLinejoin="round"
                            strokeLinecap="round"
                            strokeDasharray={TONES[si].dash}
                            className={TONES[si].stroke}
                          />
                        ) : (
                          <circle
                            cx={x(piece[0])}
                            cy={y(s.values[piece[0]]!)}
                            r={3}
                            className={TONES[si].fill}
                          />
                        )}
                      </g>
                    ))}
                    {index !== null && s.values[index] !== null && (
                      <circle
                        cx={x(index)}
                        cy={y(s.values[index]!)}
                        r={4.5}
                        strokeWidth={2}
                        className={cn(TONES[si].fill, "stroke-surface")}
                      />
                    )}
                  </g>
                ))}
          </svg>
        </div>
      )}
    </div>
  );
}
