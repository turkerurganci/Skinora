import { notFound } from "next/navigation";
import { MarketProduct } from "@/components/market";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { parseItemSlug, parseOffersQuery } from "@/lib/market/pageQuery";
import { readMarketProduct } from "@/lib/market/server/marketServer";

export const generateMetadata = titleMetadata("marketProduct");

/** S25 — `/market/items/:itemSlug`. Ürün yoksa gerçek 404 döner. */
export default async function MarketProductPage({
  params,
  searchParams,
}: {
  params: Promise<{ itemSlug: string }>;
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}) {
  const itemSlug = parseItemSlug((await params).itemSlug);
  const query = parseOffersQuery(await searchParams);
  const access = await readMarketProduct(itemSlug, query);
  if (access.kind === "notFound") notFound();
  return <MarketProduct itemSlug={itemSlug} access={access} query={query} />;
}
