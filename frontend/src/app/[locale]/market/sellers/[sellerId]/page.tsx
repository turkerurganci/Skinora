import { notFound } from "next/navigation";
import { MarketSeller } from "@/components/market";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { parseListingsPage, parseSellerId } from "@/lib/market/pageQuery";
import { readMarketSeller } from "@/lib/market/server/marketServer";

export const generateMetadata = titleMetadata("marketSeller");

/** S26 — `/market/sellers/:sellerId`. Satıcı yoksa gerçek 404 döner. */
export default async function MarketSellerPage({
  params,
  searchParams,
}: {
  params: Promise<{ sellerId: string }>;
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}) {
  const sellerId = parseSellerId((await params).sellerId);
  const page = parseListingsPage(await searchParams);
  const access = await readMarketSeller(sellerId, page);
  if (access.kind === "notFound") notFound();
  return <MarketSeller sellerId={sellerId} access={access} page={page} />;
}
