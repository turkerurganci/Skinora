"use client";

import { useEffect, useRef, useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useLocale, useTranslations } from "next-intl";
import { SuspendedScreen } from "@/components/auth/SuspendedScreen";
import { Button, buttonClasses } from "@/components/ui/Button";
import { fetchSellInventory } from "@/lib/api/marketTrade";
import { MARKET_PATHS } from "@/lib/market/catalog";
import type { Refusal } from "@/lib/market/refusal";
import {
  isSellerBlocker,
  MAX_PUBLISH_ITEMS,
  type PublishRow,
  type SellInventory,
  type SellItem,
} from "@/lib/market/sell";
import { readSellDraft, writeSellDraft, type SellDraft } from "@/lib/market/sellDraft";
import type { MarketAccess, MarketStatus } from "@/lib/market/types";
import { usePublishing } from "@/lib/market/usePublishing";
import { MarketClosed, MarketFailed } from "./MarketAccessScreens";
import { RefusalText } from "./RefusalText";
import { SellChoose } from "./SellChoose";
import { SellPricing } from "./SellPricing";
import { SellResults } from "./SellResults";
import { PageSkeleton, TradeGate, useSecondsLeft, useWhenOver } from "./TradeGate";
import { StatusBox } from "./parts";

const STEAM_PRIVACY = "https://steamcommunity.com/my/edit/settings";

/** S27 — satışa koy (T210, 04 §7.12). */
export function MarketSell({ access }: { access: MarketAccess }) {
  return (
    <TradeGate access={access}>
      {(status, userId) => <Sell key={userId} status={status} userId={userId} />}
    </TradeGate>
  );
}

function Title() {
  const t = useTranslations("marketSell");
  return <h1 className="text-2xl font-semibold tracking-[-0.02em] text-fg">{t("title")}</h1>;
}

function Sell({ status, userId }: { status: MarketStatus; userId: string }) {
  const t = useTranslations("marketSell");
  const [draft, setDraft] = useState<SellDraft>(() => readSellDraft(userId));
  useEffect(() => writeSellDraft(draft), [draft]);

  const readSteam = useRef(false);
  const query = useQuery({
    queryKey: ["market", userId, "sellInventory"],
    queryFn: () => {
      const refresh = readSteam.current;
      readSteam.current = false;
      return fetchSellInventory(refresh);
    },
    retry: false,
    staleTime: 0,
    gcTime: 0,
    refetchOnWindowFocus: false,
  });
  const again = (refresh = false) => {
    readSteam.current = refresh;
    void query.refetch();
  };

  // Sonuç listesi adları kendisi taşır: envanter o sırada yeniden okunuyor olabilir.
  const [names, setNames] = useState<Record<string, string>>({});
  const publishing = usePublishing({
    onDone(rows: PublishRow[]) {
      const settled = new Set(
        rows
          .filter((r) => r.outcome !== "NOT_PUBLISHED" || r.reason === "ITEM_ALREADY_LISTED")
          .map((r) => r.assetId),
      );
      setDraft((now) => ({ ...now, items: now.items.filter((i) => !settled.has(i.assetId)) }));
      again();
    },
    onRefused({ code }) {
      // Ekrandaki ağ listesi eskimiş; okunmazsa aynı istek aynı redde döner.
      if (code === "NETWORK_NOT_SELLABLE") again();
    },
  });
  const { step } = publishing;

  if (step.kind === "done") {
    return (
      <SellResults
        rows={step.rows}
        lost={step.lost}
        names={names}
        remaining={draft.items.length}
        onFix={() => {
          setDraft((now) => ({ ...now, step: now.items.length > 0 ? "price" : "choose" }));
          publishing.reset();
        }}
      />
    );
  }

  const answer = query.data;
  const publishRefusal = step.kind === "refused" ? step.refusal : null;
  const isAsking = step.kind === "sending" || step.kind === "checking";
  const refusals: Refusal[] =
    publishRefusal && takesThePage(publishRefusal.code)
      ? [publishRefusal]
      : isAsking || step.kind === "unresolved"
        ? []
        : answer?.kind === "refused"
          ? [answer.refusal]
          : answer?.kind === "ok"
            ? answer.data.blockers
            : [];
  const retry = (refresh = false) => {
    publishing.reset();
    again(refresh);
  };

  if (refusals.some((r) => r.code === "ACCOUNT_SUSPENDED")) return <SuspendedScreen />;
  if (refusals.some((r) => r.code === "MARKETPLACE_CLOSED")) return <MarketClosed />;
  if (refusals.length > 0) {
    // Başka ağda adresi olana, yeni ağın beklemesi adresi yazmadan söylenir (02 §12.3).
    const waitHours =
      answer?.kind === "ok"
        ? answer.data.networks.reduce((h, n) => Math.max(h, n.newAddressCooldownHours ?? 0), 0)
        : 0;
    return (
      <div className="space-y-5">
        <Title />
        {refusals.map((refusal) => (
          <RefusalBox
            key={refusal.code}
            refusal={refusal}
            waitHours={waitHours}
            busy={query.isFetching}
            onRetry={retry}
          />
        ))}
        {draft.items.length > 0 && <p className="text-sm text-fg-muted">{t("draftKept")}</p>}
      </div>
    );
  }
  if (!answer) return <PageSkeleton hint={t("readingSteam")} />;
  if (answer.kind !== "ok") return <MarketFailed reason="server" onRetry={() => retry()} />;

  const inventory = answer.data;
  const chosen = chosenItems(draft, inventory);
  const lostItems = draft.items.length - chosen.length;
  const notice = lostItems > 0 && (
    <StatusBox
      action={
        <Button
          variant="secondary"
          className="max-lg:h-11"
          onClick={() =>
            setDraft((now) => ({
              ...now,
              items: now.items.filter((i) => chosen.some((c) => c.item.assetId === i.assetId)),
            }))
          }
        >
          {t("dropLost")}
        </Button>
      }
    >
      {t("lostItems", { count: lostItems })}
    </StatusBox>
  );

  return (
    <div className="space-y-5">
      <Title />
      {notice}
      {draft.step === "price" && chosen.length > 0 ? (
        <SellPricing
          status={status}
          inventory={inventory}
          chosen={chosen}
          networks={draft.networks}
          publishing={publishing}
          onPrices={(prices) =>
            setDraft((now) => ({
              ...now,
              items: now.items.map((i) =>
                Object.hasOwn(prices, i.assetId) ? { ...i, price: prices[i.assetId] } : i,
              ),
            }))
          }
          onNetworks={(networks) => setDraft((now) => ({ ...now, networks }))}
          onRemove={(assetId) =>
            setDraft((now) => ({ ...now, items: now.items.filter((i) => i.assetId !== assetId) }))
          }
          onBack={() => setDraft((now) => ({ ...now, step: "choose" }))}
          onPublish={(request) => {
            setNames(Object.fromEntries(chosen.map(({ item }) => [item.assetId, item.name])));
            void publishing.publish(request);
          }}
        />
      ) : (
        <SellChoose
          inventory={inventory}
          chosen={chosen.map(({ item }) => item.assetId)}
          limit={Math.min(MAX_PUBLISH_ITEMS, Math.max(0, inventory.remainingListingSlots))}
          refreshing={query.isFetching}
          onToggle={(assetId) =>
            setDraft((now) => ({
              ...now,
              items: now.items.some((i) => i.assetId === assetId)
                ? now.items.filter((i) => i.assetId !== assetId)
                : [...now.items, { assetId, price: "" }],
            }))
          }
          onContinue={() => setDraft((now) => ({ ...now, step: "price" }))}
          onRefresh={() => again(true)}
        />
      )}
    </div>
  );
}

export interface ChosenItem {
  item: SellItem;
  price: string;
}

/** Seçilmişlerden envanterde duran ve hâlâ satılabilenler. */
function chosenItems(draft: SellDraft, inventory: SellInventory): ChosenItem[] {
  return draft.items.flatMap(({ assetId, price }) => {
    const item = inventory.items.find((i) => i.assetId === assetId);
    return item && item.unsellableReason === null ? [{ item, price }] : [];
  });
}

/** Yayınlama reddi formun yerini alıyor mu? Ötekiler düğmenin yanında yazar. */
function takesThePage(code: string): boolean {
  return (
    isSellerBlocker(code) ||
    [
      "ACCOUNT_SUSPENDED",
      "MARKETPLACE_CLOSED",
      "INVENTORY_PRIVATE",
      "INVENTORY_NOT_FOUND",
    ].includes(code)
  );
}

/** Form yerine kutu (04 §7.12 "Engeller"): neden, varsa kalan süre, tek yol. */
function RefusalBox({
  refusal,
  waitHours,
  busy,
  onRetry,
}: {
  refusal: Refusal;
  waitHours: number;
  busy: boolean;
  onRetry: (refresh?: boolean) => void;
}) {
  const t = useTranslations("marketSell");
  const tRefusal = useTranslations("marketSell.refusal");
  const tCommon = useTranslations("common");
  const locale = useLocale();
  const waiting = useSecondsLeft(refusal.until) > 0;
  useWhenOver(refusal.until, () => onRetry());
  const link = (path: string, text: ReactNode, track?: string) => (
    <Link
      href={`/${locale}${path}`}
      className={buttonClasses({ variant: "secondary", className: "max-lg:h-11" })}
      data-track={track}
    >
      {text}
    </Link>
  );
  const isPrivate = refusal.code === "INVENTORY_PRIVATE";
  const actions: Record<string, ReactNode> = {
    SELLER_REVIEW_REJECTED: link("/support", t("support")),
    ACCOUNT_FLAGGED: link("/support", t("support")),
    LISTING_LIMIT_REACHED: link(MARKET_PATHS.selling, t("sellerPanel"), "MARKET_SELLING_OPEN"),
    SELLER_WALLET_ADDRESS_MISSING: link("/profile", t("addAddress")),
    MOBILE_AUTHENTICATOR_REQUIRED: link("/settings", t("settings")),
    INVENTORY_PRIVATE: (
      <a
        href={STEAM_PRIVACY}
        target="_blank"
        rel="noopener noreferrer"
        className={buttonClasses({ variant: "secondary", className: "max-lg:h-11" })}
      >
        {t("steamPrivacy")}
      </a>
    ),
  };
  return (
    <StatusBox
      action={
        <span className="flex flex-wrap gap-2">
          {actions[refusal.code]}
          <Button
            variant="secondary"
            onClick={() => onRetry(isPrivate)}
            disabled={busy || waiting}
            className="max-lg:h-11"
            data-track="MARKET_INVENTORY_REFRESH"
          >
            {isPrivate ? t("readAgain") : tCommon("retry")}
          </Button>
        </span>
      }
    >
      <RefusalText t={tRefusal} refusal={refusal} />
      {refusal.code === "SELLER_WALLET_ADDRESS_MISSING" && waitHours > 0 && (
        <> {t("networks.newAddressWait", { hours: waitHours })}</>
      )}
    </StatusBox>
  );
}
