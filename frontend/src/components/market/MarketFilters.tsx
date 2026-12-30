"use client";

import {
  useEffect,
  useId,
  useRef,
  useState,
  type FocusEvent,
  type FormEvent,
  type KeyboardEvent,
  type ReactNode,
} from "react";
import { useTranslations } from "next-intl";
import { ArrowRight, X } from "lucide-react";
import { buttonClasses } from "@/components/ui/Button";
import { CATEGORY_WEAPONS, ITEM_EXTERIORS, asItemExterior } from "@/lib/market/catalog";
import { formatMarketAmount } from "@/lib/market/format";
import {
  FAST_APPROVAL_MINUTES,
  TOP_RATED_SCORE,
  activeFilters,
  normalizeNumberInput,
  rangeProblem,
  withFilters,
  withoutFilter,
  withoutPanelFilters,
  type ActiveFilter,
  type MarketHomeQuery,
  type RangeKind,
  type RangeProblem,
} from "@/lib/market/homeQuery";
import type { MarketNetworkStatus } from "@/lib/market/types";
import { cn } from "@/lib/utils/cn";
import { marketNetworkLabel } from "./NetworkChoice";

export interface MarketFiltersProps {
  query: MarketHomeQuery;
  onChange: (next: MarketHomeQuery) => void;
  networks: MarketNetworkStatus[];
  exteriorCounts: Record<string, number> | null;
  /** Products of the current answer; null while it is on its way or did not come. */
  resultCount: number | null;
  open: boolean;
  onClose: () => void;
}

/**
 * T209 — S24's filters. One panel in the page: beside the list from 1024 px, a
 * full-screen dialog below it (04 §7.9 "Dar ekran"). Every choice is applied at
 * once, so the button at the bottom of the dialog can say how many products
 * there are.
 */
export function MarketFilters({
  query,
  onChange,
  networks,
  exteriorCounts,
  resultCount,
  open,
  onClose,
}: MarketFiltersProps) {
  const t = useTranslations("marketHome.filters");
  const tCommon = useTranslations("marketCommon");
  const panel = useRef<HTMLElement>(null);
  const titleId = useId();
  const change = (part: Parameters<typeof withFilters>[1]) => onChange(withFilters(query, part));
  const filtersInPanel = panelFilterCount(query);

  useEffect(() => {
    if (!open) return;
    const { overflow } = document.body.style;
    document.body.style.overflow = "hidden";
    panel.current?.focus();
    // Wide enough for the panel to stand beside the list: no longer a dialog.
    const wide = window.matchMedia?.("(min-width: 1024px)");
    const onWide = () => wide.matches && onClose();
    wide?.addEventListener("change", onWide);
    return () => {
      wide?.removeEventListener("change", onWide);
      document.body.style.overflow = overflow;
      // Looked up when closing: a first filter at `/` draws the page anew at
      // `/market` and takes the button that opened the panel with it.
      document.querySelector<HTMLElement>("[aria-controls=market-filters]")?.focus();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- once per opening
  }, [open]);

  function onKeyDown(event: KeyboardEvent) {
    if (!open) return;
    if (event.key === "Escape") onClose();
    if (event.key === "Tab") keepFocusInside(event, panel.current!);
  }

  function showProducts() {
    // A range that was typed but is wrong was not applied: its message is what
    // the visitor has to see, not the list.
    const wrong = panel.current?.querySelector<HTMLElement>("[aria-invalid=true]");
    if (wrong) wrong.focus();
    else onClose();
  }

  const weapons: readonly string[] = query.category ? CATEGORY_WEAPONS[query.category] : [];
  const weaponOptions =
    query.weapon && !weapons.includes(query.weapon) ? [...weapons, query.weapon] : weapons;

  return (
    <aside
      ref={panel}
      id="market-filters"
      aria-labelledby={titleId}
      role={open ? "dialog" : undefined}
      aria-modal={open || undefined}
      tabIndex={-1}
      onKeyDown={onKeyDown}
      data-testid="market-filters"
      className={cn(
        "bg-surface focus:outline-none max-lg:fixed max-lg:inset-0 max-lg:z-50 max-lg:flex-col lg:block lg:rounded-[var(--radius-card)] lg:border lg:border-line",
        open ? "max-lg:flex" : "max-lg:hidden",
      )}
    >
      <div className="flex shrink-0 items-center justify-between gap-2 px-4 py-3 max-lg:border-b max-lg:border-line lg:pt-4">
        <h2 id={titleId} className="text-base font-semibold text-fg">
          {t("title")}
        </h2>
        <button
          type="button"
          onClick={onClose}
          aria-label={t("close")}
          className="inline-flex h-11 w-11 items-center justify-center rounded-[var(--radius-control)] text-fg-muted hover:bg-surface-2 hover:text-fg lg:hidden"
        >
          <X className="h-5 w-5" aria-hidden="true" />
        </button>
      </div>

      <div className="space-y-5 px-4 pb-5 max-lg:min-h-0 max-lg:flex-1 max-lg:overflow-y-auto max-lg:py-5">
        {weaponOptions.length > 0 && (
          <label className="block">
            <span className="mb-1.5 block text-sm font-semibold text-fg">{t("weapon")}</span>
            <select
              value={query.weapon ?? ""}
              onChange={(e) => change({ weapon: e.target.value || null })}
              className={fieldClasses}
              data-track="MARKET_FILTER_CHANGE"
              // The chosen weapon is a filter: it must not reach the visit log.
              data-track-detail=""
            >
              <option value="">{t("any")}</option>
              {weaponOptions.map((weapon) => (
                <option key={weapon} value={weapon}>
                  {weapon}
                </option>
              ))}
            </select>
          </label>
        )}

        <Group title={t("exterior")}>
          {ITEM_EXTERIORS.map((exterior) => (
            <Check
              key={exterior}
              checked={query.exteriors.includes(exterior)}
              onChange={(on) =>
                change({
                  exteriors: on
                    ? [...query.exteriors, exterior]
                    : query.exteriors.filter((e) => e !== exterior),
                })
              }
              count={exteriorCounts ? (exteriorCounts[exterior] ?? 0) : undefined}
            >
              {tCommon(`exterior.${exterior}`)}
            </Check>
          ))}
        </Group>
        <Range kind="wear" title={t("wear")} query={query} onApply={onChange} />
        <Range kind="price" title={t("price")} query={query} onApply={onChange} />

        <Group title={t("seller")}>
          <Check checked={query.topRated} onChange={(topRated) => change({ topRated })}>
            {t("topRated", { score: TOP_RATED_SCORE })}
          </Check>
          <Check checked={query.fastApproval} onChange={(fastApproval) => change({ fastApproval })}>
            {t("fastApproval", { minutes: FAST_APPROVAL_MINUTES })}
          </Check>
        </Group>

        <Group title={t("trait")}>
          <Check checked={query.statTrak} onChange={(statTrak) => change({ statTrak })}>
            StatTrak™
          </Check>
          <Check checked={query.souvenir} onChange={(souvenir) => change({ souvenir })}>
            Souvenir
          </Check>
        </Group>

        {networks.length > 1 && (
          <Group title={t("network")}>
            {[null, ...networks.map((n) => n.network)].map((network) => (
              <Check
                key={network ?? "any"}
                radio
                checked={query.network === network}
                onChange={() => change({ network })}
              >
                {network ? marketNetworkLabel(network) : t("any")}
              </Check>
            ))}
          </Group>
        )}
      </div>

      <div className="flex shrink-0 gap-3 border-t border-line p-4 lg:hidden">
        <button
          type="button"
          onClick={() => onChange(withoutPanelFilters(query))}
          disabled={filtersInPanel === 0}
          className={buttonClasses({ variant: "secondary", size: "lg" })}
          data-track="MARKET_FILTER_CLEAR"
        >
          {t("clear")}
        </button>
        <button
          type="button"
          onClick={showProducts}
          className={buttonClasses({ size: "lg", className: "min-w-0 flex-1" })}
          data-testid="show-products"
        >
          {resultCount === null ? t("showAny") : t("show", { count: resultCount })}
        </button>
      </div>
    </aside>
  );
}

const fieldClasses =
  "h-11 w-full min-w-0 rounded-[var(--radius-control)] border border-line-strong bg-surface px-3 text-sm text-fg placeholder:text-fg-subtle lg:h-10";

/** How many filters the panel holds; search and category have their own places. */
export function panelFilterCount(query: MarketHomeQuery): number {
  return activeFilters(query).filter(({ kind }) => kind !== "q" && kind !== "category").length;
}

function keepFocusInside(event: KeyboardEvent, panel: HTMLElement) {
  // Of a radio group Tab only stops at the chosen one.
  const stops = [...panel.querySelectorAll<HTMLInputElement>("button, select, input")].filter(
    (field) => !field.disabled && (field.type !== "radio" || field.checked),
  );
  const [first, last] = [stops[0], stops[stops.length - 1]];
  const at = document.activeElement;
  if (event.shiftKey && (at === first || at === panel)) {
    event.preventDefault();
    last?.focus();
  } else if (!event.shiftKey && at === last) {
    event.preventDefault();
    first?.focus();
  }
}

function Group({ title, children }: { title: string; children: ReactNode }) {
  return (
    <fieldset className="min-w-0">
      <legend className="mb-1 text-sm font-semibold text-fg">{title}</legend>
      {children}
    </fieldset>
  );
}

function Check({
  checked,
  onChange,
  count,
  radio = false,
  children,
}: {
  checked: boolean;
  onChange: (on: boolean) => void;
  count?: number;
  radio?: boolean;
  children: ReactNode;
}) {
  const t = useTranslations("marketHome.list");
  return (
    <label className="flex min-h-11 cursor-pointer items-center gap-2.5 text-sm text-fg-muted hover:text-fg lg:min-h-8">
      <input
        type={radio ? "radio" : "checkbox"}
        checked={checked}
        onChange={(e) => onChange(e.target.checked)}
        className="h-4 w-4 shrink-0 accent-accent"
        data-track="MARKET_FILTER_CHANGE"
      />
      <span className="min-w-0 flex-1">{children}</span>
      {count !== undefined && (
        <span className="num shrink-0 text-xs text-fg-subtle">
          <span aria-hidden="true">{count}</span>
          <span className="sr-only">{t("count", { count })}</span>
        </span>
      )}
    </label>
  );
}

/**
 * Two numbers that are applied together: with Enter, with the button, or by
 * leaving the pair. A wrong pair says so under the fields and is not applied.
 */
function Range({
  kind,
  title,
  query,
  onApply,
}: {
  kind: RangeKind;
  title: string;
  query: MarketHomeQuery;
  onApply: (next: MarketHomeQuery) => void;
}) {
  const t = useTranslations("marketHome.filters");
  const errorId = useId();
  const [min, max] = [query[`${kind}Min`], query[`${kind}Max`]];
  const applied = `${min ?? ""}|${max ?? ""}`;
  const [typed, setTyped] = useState({ applied, min: min ?? "", max: max ?? "" });
  const [wrong, setWrong] = useState<RangeProblem | null>(query.problems[kind] ?? null);
  // The address changed (back button, "Temizle"): the fields follow it.
  if (typed.applied !== applied) {
    setTyped({ applied, min: min ?? "", max: max ?? "" });
    setWrong(query.problems[kind] ?? null);
  }

  function apply() {
    const [nextMin, nextMax] = [normalizeNumberInput(typed.min), normalizeNumberInput(typed.max)];
    const problem = rangeProblem(kind, nextMin, nextMax);
    setWrong(problem);
    if (problem || (nextMin === min && nextMax === max)) return;
    onApply(
      withFilters(
        query,
        kind === "wear"
          ? { wearMin: nextMin, wearMax: nextMax }
          : { priceMin: nextMin, priceMax: nextMax },
      ),
    );
  }

  function submit(event: FormEvent) {
    event.preventDefault();
    apply();
  }
  function onBlur(event: FocusEvent<HTMLFormElement>) {
    if (!event.currentTarget.contains(event.relatedTarget)) apply();
  }

  return (
    <form onSubmit={submit} onBlur={onBlur} noValidate>
      <Group title={title}>
        <div className="flex items-center gap-2">
          {(["min", "max"] as const).map((end) => (
            <input
              key={end}
              type="text"
              inputMode="decimal"
              autoComplete="off"
              maxLength={20}
              value={typed[end]}
              onChange={(e) => setTyped({ ...typed, [end]: e.target.value })}
              placeholder={t(end)}
              aria-label={`${title}, ${t(end)}`}
              aria-invalid={wrong !== null}
              aria-describedby={wrong ? errorId : undefined}
              className={cn(fieldClasses, "num px-2.5", wrong && "border-danger")}
            />
          ))}
          <button
            type="submit"
            className={buttonClasses({
              variant: "secondary",
              className: "h-11 w-11 shrink-0 !px-0 lg:h-10 lg:w-9",
            })}
            aria-label={`${title}: ${t("apply")}`}
            title={t("apply")}
            data-track="MARKET_FILTER_CHANGE"
          >
            <ArrowRight className="h-4 w-4" aria-hidden="true" />
          </button>
        </div>
        {wrong && (
          <p id={errorId} role="alert" className="mt-1.5 text-xs text-danger-text">
            {t(wrong === "order" ? "errors.order" : `errors.${kind}`)}
          </p>
        )}
      </Group>
    </form>
  );
}

/** What the list is narrowed by, above it; each one can be taken away. */
export function ActiveFilters({
  query,
  onChange,
}: {
  query: MarketHomeQuery;
  onChange: (next: MarketHomeQuery) => void;
}) {
  const t = useTranslations("marketHome.filters");
  const label = useFilterLabel();
  const filters = activeFilters(query);
  if (filters.length === 0) return null;
  return (
    <ul aria-label={t("active")} className="mb-4 flex flex-wrap gap-2">
      {filters.map((filter) => {
        const text = label(filter);
        return (
          <li key={text} className="min-w-0 max-w-full">
            <button
              type="button"
              onClick={() => onChange(withoutFilter(query, filter))}
              aria-label={t("remove", { filter: text })}
              className="inline-flex min-h-9 max-w-full items-center gap-1.5 rounded-full border border-line-strong bg-surface px-3 text-[13px] text-fg transition-colors hover:border-accent max-lg:min-h-11"
              data-testid="active-filter"
              data-track="MARKET_FILTER_CHANGE"
            >
              <span className="truncate">{text}</span>
              <X className="h-3.5 w-3.5 shrink-0 text-fg-subtle" aria-hidden="true" />
            </button>
          </li>
        );
      })}
    </ul>
  );
}

function useFilterLabel(): (filter: ActiveFilter) => string {
  const t = useTranslations("marketHome.filters");
  const tCommon = useTranslations("marketCommon");
  return (filter) => {
    switch (filter.kind) {
      case "q":
        return t("chips.search", { text: filter.value });
      case "category":
        return tCommon(`nav.${filter.value as keyof typeof CATEGORY_WEAPONS}`);
      case "weapon":
        return filter.value;
      case "network":
        return marketNetworkLabel(filter.value);
      case "exterior":
        return tCommon(`exterior.${asItemExterior(filter.value)!}`);
      case "topRated":
        return t("topRated", { score: TOP_RATED_SCORE });
      case "fastApproval":
        return t("fastApproval", { minutes: FAST_APPROVAL_MINUTES });
      case "statTrak":
        return "StatTrak™";
      case "souvenir":
        return "Souvenir";
      default: {
        const show = (value: string) =>
          filter.kind === "price" ? formatMarketAmount(value) : value;
        const { kind, min, max } = filter;
        if (min !== null && max !== null) {
          return t(`chips.${kind}Between`, { min: show(min), max: show(max) });
        }
        return min !== null
          ? t(`chips.${kind}From`, { min: show(min) })
          : t(`chips.${kind}To`, { max: show(max!) });
      }
    }
  };
}
