import { notFound } from "next/navigation";
import { MarketCheckout } from "@/components/market";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { parseSellerId } from "@/lib/market/pageQuery";
import { readMarketAccess } from "@/lib/market/server/marketServer";

export const generateMetadata = titleMetadata("marketCheckout");

/** S28 — `/market/checkout/:listingId`. Kimlik biçiminde olmayan değerle hiçbir istek yapılmaz. */
export default async function MarketCheckoutPage({
  params,
}: {
  params: Promise<{ listingId: string }>;
}) {
  const listingId = parseSellerId((await params).listingId);
  const access = await readMarketAccess();
  if (!listingId && access.kind === "open") notFound();
  return <MarketCheckout listingId={listingId} access={access} />;
}
