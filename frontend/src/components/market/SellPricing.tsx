"use client";

import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { ArrowLeft, X } from "lucide-react";
import { Spinner } from "@/components/common/LoadingState";
import { maskWalletAddress } from "@/components/profile/helpers";
import { Button, buttonClasses } from "@/components/ui/Button";
import { ItemImage } from "@/components/ui/ItemImage";
import type { PublishRequest } from "@/lib/api/marketTrade";
import { MARKET_PATHS, asItemExterior } from "@/lib/market/catalog";
import { formatMarketAmount, formatMarketPrice } from "@/lib/market/format";
import {
  changedByPercent,
  isUsable,
  matchCheapest,
  networksTooSmall,
  parsePercent,
  PERCENT_LIMITS,
  priceProblem,
  totalOf,
  typedPrice,
  type SellInventory,
  type SellNetwork,
} from "@/lib/market/sell";
import type { MarketStatus } from "@/lib/market/types";
import { usePriceHints, type KnownHint } from "@/lib/market/usePriceHints";
import type { usePublishing } from "@/lib/market/usePublishing";
import { calculateTotal, centsToString, toCents } from "@/lib/utils/money";
import { cn } from "@/lib/utils/cn";
import { BlockchainNetwork } from "@/types/enums";
import type { ChosenItem } from "./MarketSell";
import { marketNetworkLabel } from "./NetworkChoice";
import { RefusalText } from "./RefusalText";
import { TimeLeft, useSecondsLeft, useWhenOver, WaitNote } from "./TradeGate";

/**
 * Sütunlar ekranın değil listenin genişliğine bakar: 1024–1200 px ekranda özet
 * yanda durur ve listeye 600 px kalır; tablo orada eşya adına 44 px bırakıyordu
 * (T210 doğrulama B1). 52rem'den darda her eşya karttır, ada en az 160 px kalır.
 */
const ROW_GRID =
  "@[52rem]:grid @[52rem]:grid-cols-[minmax(0,1fr)_6.5rem_6.5rem_8rem_7rem_2.75rem] @[52rem]:items-start @[52rem]:gap-3";

/** S27, adım 2: fiyatlar, ağlar, yayın özeti. Toplu araçlar yalnız alanları doldurur. */
export function SellPricing({
  status,
  inventory,
  chosen,
  networks: picked,
  publishing,
  onPrices,
  onNetworks,
  onRemove,
  onBack,
  onPublish,
}: {
  status: MarketStatus;
  inventory: SellInventory;
  chosen: ChosenItem[];
  /** Kullanıcının işaretledikleri; dokunmadıysa null. */
  networks: string[] | null;
  publishing: ReturnType<typeof usePublishing>;
  onPrices: (prices: Record<string, string>) => void;
  onNetworks: (networks: string[]) => void;
  onRemove: (assetId: string) => void;
  onBack: () => void;
  onPublish: (request: PublishRequest) => void;
}) {
  const t = useTranslations("marketSell.pricing");
  const tRefusal = useTranslations("marketSell.refusal");
  const locale = useLocale();
  const { step } = publishing;
  const refusal = step.kind === "refused" ? step.refusal : null;
  const isBusy = step.kind === "sending" || step.kind === "checking";
  const { hints, see, learn } = usePriceHints(isBusy);
  const waiting = useSecondsLeft(publishing.waitUntil) > 0;
  // Bekleme süresi dolan ağ sayfa yenilenmeden açılır.
  const [now, setNow] = useState(() => Date.now());
  const waits = inventory.networks.flatMap((n) =>
    n.cooldownEndsAt !== null && n.cooldownEndsAt > now ? n.cooldownEndsAt : [],
  );
  useWhenOver(waits.length > 0 ? Math.min(...waits) : null, () => setNow(Date.now()));

  const usable = inventory.networks.filter((n) => isUsable(n, now));
  // Kişi ağları seçtiyse seçmediği ağ, tek kalsa bile, kendiliğinden eklenmez.
  const taken = usable.filter((n) => picked === null || picked.includes(n.network));
  const [showProblems, setShowProblems] = useState(false);
  const problems = chosen.map(({ price }) => priceProblem(price, status, taken));
  const fields = useRef(new Map<string, HTMLInputElement>());
  const networksBox = useRef<HTMLDivElement>(null);
  const isFeeShared = taken.some((n) => n.network === BlockchainNetwork.TRON);

  function publish() {
    if (isBusy || waiting) return;
    setShowProblems(true);
    if (taken.length === 0) return networksBox.current?.focus();
    const wrong = problems.findIndex((problem) => problem !== null);
    if (wrong >= 0) return fields.current.get(chosen[wrong].item.assetId)?.focus();
    onPublish({
      networks: taken.map((n) => n.network),
      // "05" ve "5." gibi yazımlar sunucuda bütün isteği düşürür; tek biçim gider.
      items: chosen.map(({ item, price }) => ({
        assetId: item.assetId,
        price: centsToString(toCents(price)!),
      })),
    });
  }

  return (
    <div className="flex flex-col gap-5 lg:grid lg:grid-cols-[minmax(0,1fr)_20rem] lg:items-start lg:gap-7 ">
      <div className="min-w-0 space-y-5">
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <Button variant="ghost" onClick={onBack} disabled={isBusy} className="-ml-3 max-lg:h-11">
            <ArrowLeft className="h-4 w-4" aria-hidden="true" />
            {t("back")}
          </Button>
          <h2 className="text-lg font-semibold text-fg">{t("title")}</h2>
        </div>
        <BulkTools chosen={chosen} disabled={isBusy} learn={learn} onPrices={onPrices} />
        <section aria-label={t("title")} className="surface-card @container">
          <div
            aria-hidden="true"
            className={cn("hidden border-b border-line px-4 py-3 text-xs text-fg-muted", ROW_GRID)}
          >
            <span>{t("item")}</span>
            <span className="text-right">{t("cheapest")}</span>
            <span className="text-right">{t("steam")}</span>
            <span>{t("yours")}</span>
            <span className="text-right">{t("buyerPays")}</span>
          </div>
          <ul className="divide-y divide-line">
            {chosen.map((row, index) => (
              <PriceRow
                key={row.item.assetId}
                row={row}
                hint={hints[row.item.assetId]}
                onSeen={see}
                total={calculateTotal(row.price, status.commissionRate)}
                isFeeShared={isFeeShared}
                tooSmall={networksTooSmall(row.price, taken)}
                problem={
                  showProblems && problems[index]
                    ? t(`problem.${problems[index]}`, {
                        min: formatMarketAmount(status.minPrice),
                        max: formatMarketAmount(status.maxPrice),
                      })
                    : null
                }
                disabled={isBusy}
                inputRef={(element) => {
                  if (element) fields.current.set(row.item.assetId, element);
                  else fields.current.delete(row.item.assetId);
                }}
                onPrice={(price) => onPrices({ [row.item.assetId]: price })}
                onRemove={() => onRemove(row.item.assetId)}
              />
            ))}
          </ul>
        </section>
        <p className="text-xs text-fg-muted">{t("steamNote")}</p>
        <Networks
          all={inventory.networks}
          taken={taken}
          now={now}
          isChosen={picked !== null}
          boxRef={networksBox}
          error={showProblems && taken.length === 0 ? t("noNetwork") : null}
          disabled={isBusy}
          onChange={onNetworks}
        />
      </div>

      <aside className="max-lg:contents">
        <section
          aria-labelledby="publish-summary"
          className="surface-card p-5 lg:rounded-b-none lg:border-b-0"
        >
          <h2 id="publish-summary" className="mb-3 text-base font-semibold text-fg">
            {t("summary.title")}
          </h2>
          <dl className="text-sm">
            <Line name={t("summary.items")}>{chosen.length}</Line>
            <Line name={t("summary.lifetime")}>
              {t("summary.days", { count: status.listingLifetimeDays })}
            </Line>
            {taken.map((n) => (
              <Line key={n.network} name={marketNetworkLabel(n.network)}>
                <span className="break-all font-mono">{maskWalletAddress(n.payoutAddress!)}</span>
              </Line>
            ))}
            <Line name={t("summary.total")} strong>
              {formatMarketPrice(totalOf(chosen.map((c) => c.price)))}
            </Line>
          </dl>
          <div className="mt-3 space-y-2 text-[13px] text-fg-muted">
            <p data-testid="payout-note">{t("summary.payout", { days: status.settlementDays })}</p>
            {isFeeShared && <p>{t("summary.tronShare")}</p>}
          </div>
        </section>
        <div
          className="surface-card space-y-3 p-5 max-lg:sticky max-lg:bottom-0 max-lg:z-20 max-lg:-mx-4 max-lg:rounded-none max-lg:border-x-0 max-lg:border-b-0 max-lg:px-4 max-lg:py-3 sm:max-lg:-mx-6 sm:max-lg:px-6 lg:rounded-t-none"
          data-testid="publish-bar"
          data-sticky-bar=""
        >
          {refusal && (
            <p role="alert" className="text-sm text-danger-text" data-testid="refusal">
              <RefusalText t={tRefusal} refusal={refusal} /> {t("nothingPublished")}
            </p>
          )}
          {step.kind === "idle" && <WaitNote until={publishing.waitUntil} />}
          {step.kind === "checking" && (
            <p role="status" className="flex items-center gap-2 text-sm text-fg">
              <span aria-hidden="true">
                <Spinner size="sm" />
              </span>
              {t("checking")}
            </p>
          )}
          {step.kind === "unresolved" ? (
            <div role="alert" className="space-y-3" data-testid="unresolved">
              <p className="text-sm text-warning-text">{t("unresolved")}</p>
              <WaitNote until={publishing.waitUntil} />
              <div className="flex flex-wrap gap-2">
                <Button
                  onClick={() => void publishing.check(step.request)}
                  disabled={waiting}
                  className="max-lg:h-11"
                >
                  {t("checkAgain")}
                </Button>
                <Link
                  href={`/${locale}${MARKET_PATHS.selling}`}
                  className={buttonClasses({ variant: "secondary", className: "max-lg:h-11" })}
                  data-track="MARKET_SELLING_OPEN"
                >
                  {t("sellerPanel")}
                </Link>
              </div>
            </div>
          ) : (
            <div className="flex items-center gap-4">
              <span className="num shrink-0 text-sm text-fg-muted lg:hidden">
                {t("summary.count", { count: chosen.length })}
              </span>
              <Button
                size="lg"
                onClick={publish}
                disabled={isBusy || waiting}
                aria-busy={isBusy || undefined}
                className="flex-1"
                data-track="MARKET_PUBLISH"
              >
                {isBusy && (
                  <span aria-hidden="true">
                    <Spinner size="sm" />
                  </span>
                )}
                {t(step.kind === "sending" ? "publishing" : "publish")}
              </Button>
            </div>
          )}
        </div>
      </aside>
    </div>
  );
}

function Line({
  name,
  strong = false,
  children,
}: {
  name: string;
  strong?: boolean;
  children: ReactNode;
}) {
  return (
    <div
      className={cn(
        "flex items-baseline justify-between gap-4 py-1.5",
        strong && "mt-1.5 border-t border-line pt-3 font-semibold",
      )}
    >
      <dt className={strong ? "text-fg" : "text-fg-muted"}>{name}</dt>
      <dd className="num min-w-0 text-right font-medium text-fg">{children}</dd>
    </div>
  );
}

/** "En ucuza eşitle" ve "yüzdeyle değiştir": alanları doldurur, hiçbir şey göndermez. */
function BulkTools({
  chosen,
  disabled,
  learn,
  onPrices,
}: {
  chosen: ChosenItem[];
  disabled: boolean;
  learn: (assetIds: string[]) => Promise<Record<string, KnownHint>>;
  onPrices: (prices: Record<string, string>) => void;
}) {
  const t = useTranslations("marketSell.bulk");
  const id = useId();
  const [percent, setPercent] = useState("");
  const [problem, setProblem] = useState<string | null>(null);
  const [said, setSaid] = useState("");
  const [matching, setMatching] = useState(false);
  // Fiyatlar sorulurken yazılan fiyat sayılır.
  const latest = useRef(chosen);
  useEffect(() => {
    latest.current = chosen;
  });

  async function matchAll() {
    setMatching(true);
    setProblem(null);
    const known = await learn(chosen.map(({ item }) => item.assetId));
    setMatching(false);
    const prices: Record<string, string> = {};
    const counts = { matched: 0, alreadyCheapest: 0, noOffer: 0, notLearnt: 0 };
    for (const { item, price } of latest.current) {
      const hint = known[item.assetId] ?? "failed";
      const match = hint === "failed" ? null : matchCheapest(price, hint.cheapestPrice);
      if (match === null) counts.notLearnt++;
      else if (match === "NO_OTHER_OFFER") counts.noOffer++;
      else if (match === "ALREADY_CHEAPEST") counts.alreadyCheapest++;
      else {
        counts.matched++;
        prices[item.assetId] = match.price;
      }
    }
    onPrices(prices);
    setSaid(
      (["matched", "alreadyCheapest", "noOffer", "notLearnt"] as const)
        .filter((key) => counts[key] > 0)
        .map((key) => t(key, { count: counts[key] }))
        .join(" "),
    );
  }

  function changeByPercent(event: React.FormEvent) {
    event.preventDefault();
    const units = parsePercent(percent);
    if (units === null) {
      setSaid("");
      return setProblem(t("percentProblem", { min: PERCENT_LIMITS.min, max: PERCENT_LIMITS.max }));
    }
    setProblem(null);
    const prices: Record<string, string> = {};
    for (const { item, price } of chosen) {
      const next = changedByPercent(price, units);
      if (next !== null && toCents(next) !== toCents(price)) prices[item.assetId] = next;
    }
    onPrices(prices);
    setSaid(t("changed", { count: Object.keys(prices).length }));
  }

  return (
    <div className="space-y-2">
      <div className="flex flex-wrap items-end gap-3">
        <Button
          variant="secondary"
          onClick={() => void matchAll()}
          disabled={disabled || matching}
          aria-busy={matching || undefined}
          className="h-11"
          data-track="MARKET_SELL_MATCH_CHEAPEST"
        >
          {t("matchCheapest")}
        </Button>
        <form onSubmit={changeByPercent} noValidate className="flex items-end gap-2">
          <div>
            <label htmlFor={id} className="mb-1 block text-xs text-fg-muted">
              {t("percent")}
            </label>
            <input
              id={id}
              inputMode="text"
              autoComplete="off"
              value={percent}
              onChange={(event) => setPercent(event.target.value)}
              placeholder="-5"
              aria-invalid={problem ? true : undefined}
              aria-describedby={problem ? `${id}-error` : undefined}
              className={cn(
                "num h-11 w-24 rounded-[var(--radius-control)] border bg-surface px-3 text-sm text-fg",
                problem ? "border-danger" : "border-line-strong",
              )}
            />
          </div>
          <Button
            type="submit"
            variant="secondary"
            disabled={disabled}
            className="h-11"
            data-track="MARKET_SELL_CHANGE_PERCENT"
          >
            {t("apply")}
          </Button>
        </form>
      </div>
      {problem && (
        <p id={`${id}-error`} role="alert" className="text-sm text-danger-text">
          {problem}
        </p>
      )}
      <p role="status" className="text-sm text-fg-muted empty:hidden">
        {said}
      </p>
    </div>
  );
}

function PriceRow({
  row: { item, price },
  hint,
  onSeen,
  total,
  isFeeShared,
  tooSmall,
  problem,
  disabled,
  inputRef,
  onPrice,
  onRemove,
}: {
  row: ChosenItem;
  hint: KnownHint | undefined;
  onSeen: (assetId: string) => void;
  total: string | null;
  isFeeShared: boolean;
  tooSmall: string[];
  problem: string | null;
  disabled: boolean;
  inputRef: (element: HTMLInputElement | null) => void;
  onPrice: (price: string) => void;
  onRemove: () => void;
}) {
  const t = useTranslations("marketSell.pricing");
  const tExterior = useTranslations("marketCommon.exterior");
  const id = useId();
  const li = useRef<HTMLLIElement>(null);
  const exterior = asItemExterior(item.exterior);
  const { assetId } = item;

  useEffect(() => {
    const element = li.current;
    if (!element || typeof IntersectionObserver === "undefined") return onSeen(assetId);
    const observer = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting)) {
        observer.disconnect();
        onSeen(assetId);
      }
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, [assetId, onSeen]);

  const failed = hint === "failed";
  const cheapest = !hint
    ? "…"
    : failed
      ? t("notLearnt")
      : hint.cheapestPrice
        ? formatMarketAmount(hint.cheapestPrice)
        : t("noOffer");
  const steam = !hint
    ? "…"
    : failed || !hint.steamPrice
      ? t(!failed && hint.steamPriceStatus === "PENDING" ? "steamPending" : "notLearnt")
      : formatMarketAmount(hint.steamPrice);
  const notes = [problem && `${id}-error`, tooSmall.length > 0 && `${id}-network`].filter(Boolean);

  return (
    <li
      ref={li}
      className={cn("relative p-4 @max-[52rem]:space-y-3", ROW_GRID)}
      data-testid="price-row"
    >
      <div className="flex min-w-0 items-center gap-3 @max-[52rem]:pr-12">
        <ItemImage src={item.imageUrl} name={item.name} size="xs" />
        <div className="min-w-0">
          <p
            id={`${id}-name`}
            className="text-sm font-medium text-fg [overflow-wrap:anywhere]"
            data-testid="price-row-name"
          >
            {item.name}
          </p>
          {exterior && <p className="text-xs text-fg-muted">{tExterior(exterior)}</p>}
        </div>
      </div>
      <Guide name={t("cheapest")}>{cheapest}</Guide>
      <Guide name={t("steam")}>{steam}</Guide>
      <div className="min-w-0">
        <label htmlFor={id} className="mb-1 block text-xs text-fg-muted @[52rem]:sr-only">
          {t("yours")}
          <span className="sr-only">: {item.name}</span>
        </label>
        <input
          id={id}
          ref={inputRef}
          inputMode="decimal"
          autoComplete="off"
          value={price}
          onChange={(event) => onPrice(typedPrice(event.target.value))}
          disabled={disabled}
          placeholder="0.00"
          aria-invalid={problem ? true : undefined}
          aria-describedby={notes.length > 0 ? notes.join(" ") : undefined}
          className={cn(
            "num h-11 w-full rounded-[var(--radius-control)] border bg-surface px-3 text-sm text-fg",
            problem ? "border-danger" : "border-line-strong",
          )}
        />
        {problem && (
          <p id={`${id}-error`} className="mt-1 text-xs text-danger-text">
            {problem}
          </p>
        )}
        {!problem && tooSmall.length > 0 && (
          <p id={`${id}-network`} className="mt-1 text-xs text-warning-text">
            {t("networkTooSmall", { networks: tooSmall.map(marketNetworkLabel).join(", ") })}
          </p>
        )}
      </div>
      <div>
        <Guide name={t("buyerPays")}>{total ? formatMarketAmount(total) : "–"}</Guide>
        {isFeeShared && <p className="mt-0.5 text-right text-xs text-fg-muted">{t("tronFee")}</p>}
      </div>
      <Button
        variant="ghost"
        onClick={onRemove}
        disabled={disabled}
        aria-label={t("remove", { name: item.name })}
        className="h-11 w-11 px-0 @max-[52rem]:absolute @max-[52rem]:right-2 @max-[52rem]:top-2 @max-[52rem]:!mt-0"
        data-track="MARKET_SELL_ITEM_REMOVE"
      >
        <X className="h-4 w-4" aria-hidden="true" />
      </Button>
    </li>
  );
}

/** Kartta adıyla yan yana, tabloda sütun başlığının altında. */
function Guide({ name, children }: { name: string; children: ReactNode }) {
  return (
    <p className="flex items-baseline justify-between gap-3 text-sm @[52rem]:block @[52rem]:pt-3 @[52rem]:text-right">
      <span className="text-xs text-fg-muted @[52rem]:sr-only">{name}: </span>
      <span className="num text-fg">{children}</span>
    </p>
  );
}

function Networks({
  all,
  taken,
  now,
  isChosen,
  boxRef,
  error,
  disabled,
  onChange,
}: {
  all: SellNetwork[];
  taken: SellNetwork[];
  now: number;
  /** Kişi seçti; tek ağ kalsa da işareti kendisi koyar. */
  isChosen: boolean;
  boxRef: React.Ref<HTMLDivElement>;
  error: string | null;
  disabled: boolean;
  onChange: (networks: string[]) => void;
}) {
  const t = useTranslations("marketSell.networks");
  const tNetwork = useTranslations("marketCommon.network");
  const locale = useLocale();
  const id = useId();
  const isTaken = (n: SellNetwork) => taken.some((other) => other.network === n.network);

  const notes = (n: SellNetwork) => (
    <>
      {!n.acceptsNewOrders && (
        <span className="block text-xs text-warning-text">{tNetwork("paused")}</span>
      )}
      {n.payoutAddress === null ? (
        <span className="block text-xs text-fg-muted">
          <Link href={`/${locale}/profile`} className="font-medium text-accent-text underline">
            {t("addAddress")}
          </Link>{" "}
          {n.newAddressCooldownHours !== null && (
            <span className="text-warning-text" data-testid="new-address-wait">
              {t("newAddressWait", { hours: n.newAddressCooldownHours })}
            </span>
          )}
        </span>
      ) : (
        !isUsable(n, now) && (
          <span className="block text-xs text-warning-text">
            {t.rich("cooldown", { time: () => <TimeLeft until={n.cooldownEndsAt} /> })}
          </span>
        )
      )}
    </>
  );

  return (
    <div
      ref={boxRef}
      role="group"
      aria-labelledby={id}
      aria-describedby={error ? `${id}-error` : undefined}
      tabIndex={-1}
      className="surface-card p-5"
    >
      <h2 id={id} className="text-base font-semibold text-fg">
        {t("title")}
      </h2>
      <p className="mt-1 text-sm text-fg-muted">{t("note")}</p>
      {all.length === 0 || (all.length === 1 && !isChosen) ? (
        <div className="mt-3 text-sm text-fg" data-testid="network-text">
          {all[0] ? marketNetworkLabel(all[0].network) : tNetwork("none")}
          {all[0] && notes(all[0])}
        </div>
      ) : (
        <ul className="mt-3 space-y-1">
          {all.map((n) => (
            <li key={n.network} className="flex items-start gap-3 text-sm text-fg">
              <input
                id={`${id}-${n.network}`}
                type="checkbox"
                checked={isTaken(n)}
                disabled={disabled || !isUsable(n, now)}
                aria-describedby={`${id}-${n.network}-notes`}
                onChange={() =>
                  onChange(
                    isTaken(n)
                      ? taken.flatMap((o) => (o.network === n.network ? [] : o.network))
                      : [...taken.map((o) => o.network), n.network],
                  )
                }
                className="mt-3.5 h-4 w-4 shrink-0 accent-accent"
                data-track="MARKET_SELL_NETWORK"
                data-track-detail=""
              />
              <div className="min-w-0 py-1">
                <label
                  htmlFor={`${id}-${n.network}`}
                  className="flex min-h-9 cursor-pointer items-center"
                >
                  {marketNetworkLabel(n.network)}
                </label>
                <div id={`${id}-${n.network}-notes`}>{notes(n)}</div>
              </div>
            </li>
          ))}
        </ul>
      )}
      {error && (
        <p id={`${id}-error`} role="alert" className="mt-2 text-sm text-danger-text">
          {error}
        </p>
      )}
    </div>
  );
}
