import { notFound } from "next/navigation";
import { MarketOrder } from "@/components/market";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { parseSellerId } from "@/lib/market/pageQuery";

export const generateMetadata = titleMetadata("marketOrder");

/** `/market/orders/:orderId` — S29'un adresi; ekranı T211 yapar (T210 yalnız yerini tutar). */
export default async function MarketOrderPage({
  params,
}: {
  params: Promise<{ orderId: string }>;
}) {
  const orderId = parseSellerId((await params).orderId);
  if (!orderId) notFound();
  return <MarketOrder orderId={orderId} />;
}
