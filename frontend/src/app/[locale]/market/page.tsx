import { MarketHome } from "@/components/market";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { parseMarketHomeQuery } from "@/lib/market/access";
import { readMarketHome } from "@/lib/market/server/marketServer";

export const generateMetadata = titleMetadata("market");

/** S24 — `/market`. İlk HTML ziyaretçinin kendi yanıtından çizilir. */
export default async function MarketPage({
  searchParams,
}: {
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}) {
  const query = parseMarketHomeQuery(await searchParams);
  return <MarketHome access={await readMarketHome(query)} query={query} />;
}
