import { MarketSell } from "@/components/market";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { readMarketAccess } from "@/lib/market/server/marketServer";

export const generateMetadata = titleMetadata("marketSell");

/** S27 — `/market/sell`. Envanter kişiseldir; ilk HTML'de yoktur. */
export default async function MarketSellPage() {
  return <MarketSell access={await readMarketAccess()} />;
}
