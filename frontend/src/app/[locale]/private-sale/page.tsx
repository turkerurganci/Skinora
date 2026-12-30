import { redirect } from "next/navigation";
import { LandingPage } from "@/components/landing/LandingPage";
import { titleMetadata } from "@/lib/i18n/pageMetadata";
import { isMarketplaceOpen } from "@/lib/market/server/marketServer";

export const generateMetadata = titleMetadata("privateSale");

/** S01'in pazar yeri açıkkenki adresi; kapalıyken tanıtım `/`'dadır (04 §7.17). */
export default async function PrivateSalePage({ params }: { params: Promise<{ locale: string }> }) {
  if (!(await isMarketplaceOpen())) redirect(`/${(await params).locale}`);
  return <LandingPage redirectSignedIn={false} />;
}
