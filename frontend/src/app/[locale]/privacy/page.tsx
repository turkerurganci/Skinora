import { LegalPage } from "@/components/legal";
import { PRIVACY_SECTIONS, visibleSections } from "@/lib/legal/sections";
import { isMarketplaceOpen } from "@/lib/market/server/marketServer";

export default async function PrivacyPage() {
  const sectionKeys = visibleSections(PRIVACY_SECTIONS, await isMarketplaceOpen());
  return <LegalPage namespace="legal.privacy" sectionKeys={sectionKeys} showContents />;
}
