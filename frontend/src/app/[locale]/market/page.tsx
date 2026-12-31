import { cookies } from "next/headers";
import { MarketHome } from "@/components/market";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { parseMarketHomeQuery } from "@/lib/market/homeQuery";
import { readMarketHome } from "@/lib/market/server/marketServer";
import { MARKET_VIEW_COOKIE, parseMarketView } from "@/lib/market/view";

export const generateMetadata = titleMetadata("market");

/** S24 — `/market`. İlk HTML ziyaretçinin kendi yanıtından çizilir. */
export default async function MarketPage({
  searchParams,
}: {
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}) {
  const query = parseMarketHomeQuery(await searchParams);
  const view = parseMarketView((await cookies()).get(MARKET_VIEW_COOKIE)?.value);
  return <MarketHome access={await readMarketHome(query)} query={query} initialView={view} />;
}
