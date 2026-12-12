import { LegalPage } from "@/components/legal";
import { MasakHelpSection } from "@/components/masak";
import { SupportContactCard } from "@/components/legal/SupportContactCard";
import { SUPPORT_SECTIONS } from "@/lib/legal/sections";

export default function SupportPage() {
  return (
    <LegalPage
      namespace="legal.support"
      sectionKeys={SUPPORT_SECTIONS}
      sectionExtras={{ masak: <MasakHelpSection /> }}
      topSlot={<SupportContactCard />}
    />
  );
}
