import { LegalPage } from "@/components/legal";
import { TERMS_SECTIONS, visibleSections } from "@/lib/legal/sections";
import { isMarketplaceOpen } from "@/lib/market/server/marketServer";

export default async function TermsPage() {
  const sectionKeys = visibleSections(TERMS_SECTIONS, await isMarketplaceOpen());
  return <LegalPage namespace="legal.terms" sectionKeys={sectionKeys} showContents />;
}
