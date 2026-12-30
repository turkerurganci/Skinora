"use client";

import { useState } from "react";
import {
  AvailabilitySwitch,
  MarketTag,
  NetworkChoice,
  OfferBox,
  OrderProgress,
  ProductCard,
  ProductRow,
  SellerMetrics,
  SellerName,
  StatusBox,
  WearBar,
  type MarketTagKind,
} from "@/components/market";
import type { MarketProductSummary } from "@/lib/market/types";

const PRODUCTS: MarketProductSummary[] = [
  {
    itemSlug: "demo-1",
    name: "AK-47 | Redline",
    exterior: "FIELD_TESTED",
    isStatTrak: true,
    isSouvenir: false,
    rarity: "Classified",
    imageUrl: null,
    lowestPrice: "33.75",
    sellerCount: 4,
  },
  {
    itemSlug: "demo-2",
    name: "★ Karambit | Doppler (a very long name that cannot fit on one line)",
    exterior: "FACTORY_NEW",
    isStatTrak: false,
    isSouvenir: false,
    rarity: "Covert",
    imageUrl: null,
    lowestPrice: "1240.00",
    sellerCount: 12,
  },
];

const TAGS: MarketTagKind[] = [
  "cheapest",
  "hasOrder",
  "ownCheapest",
  "published",
  "inReview",
  "hidden",
  "rejected",
  "removed",
];

const SELLER = { displayName: "Örnek", initial: "Ö", completedSaleCount: 48 };

/** T208 — the marketplace components (04 §11.9) in one place, for T209–T213. */
export function MarketGallery() {
  const [on, setOn] = useState(true);
  const [network, setNetwork] = useState<string | null>("TRON");
  const tron = { network: "TRON", acceptsNewOrders: true };
  const ethereum = { network: "ETHEREUM", acceptsNewOrders: false };

  return (
    <div className="space-y-6">
      <div className="grid grid-cols-2 gap-3 md:grid-cols-4">
        {PRODUCTS.map((product) => (
          <ProductCard key={product.itemSlug} product={product} />
        ))}
      </div>
      {PRODUCTS.map((product) => (
        <ProductRow key={product.itemSlug} product={product} />
      ))}
      <OfferBox className="max-w-md space-y-4">
        <SellerName seller={SELLER} />
        <SellerMetrics
          seller={{
            ...SELLER,
            reputationScore: 4.8,
            averageApprovalSeconds: 420,
            deliveryRate: 0.985,
          }}
        />
        <SellerMetrics
          seller={{
            completedSaleCount: 0,
            reputationScore: null,
            averageApprovalSeconds: null,
            deliveryRate: null,
          }}
        />
        <WearBar wear={0.06999} exterior="FACTORY_NEW" />
        <NetworkChoice networks={[tron]} value="TRON" onChange={setNetwork} />
        <NetworkChoice networks={[tron, ethereum]} value={network} onChange={setNetwork} />
      </OfferBox>
      <div className="flex flex-wrap gap-2">
        {TAGS.map((kind) => (
          <MarketTag key={kind} kind={kind} />
        ))}
      </div>
      <OrderProgress step="payment" remaining="12:40" />
      <OrderProgress step="approval" stopped />
      <OrderProgress step="completed" />
      <AvailabilitySwitch on={on} onChange={setOn} />
      <StatusBox>Demo: one sentence, one action.</StatusBox>
    </div>
  );
}
