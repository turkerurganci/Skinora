import { getTranslations } from "next-intl/server";
import { MainShell } from "@/components/layout/MainShell";
import { NotFoundContent } from "@/components/common/NotFoundContent";

export async function generateMetadata() {
  const t = await getTranslations("notFoundPage");
  return { title: t("metaTitle") };
}

export default function LocaleNotFound() {
  return (
    <MainShell>
      <NotFoundContent />
    </MainShell>
  );
}
