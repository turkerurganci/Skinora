import { LandingPage } from "@/components/landing/LandingPage";
import { MarketHome } from "@/components/market";
import { parseMarketHomeQuery } from "@/lib/market/access";
import { isMarketplaceOpen, readMarketHome } from "@/lib/market/server/marketServer";

/**
 * `/` — pazar yeri kapalıyken S01 (bugünkü hâli), açıkken S24; adres `/` kalır
 * (T208, 04 §7.17). Giriş yapmış kullanıcı ikisinde de panele gider.
 */
export default async function HomePage({
  searchParams,
}: {
  searchParams: Promise<Record<string, string | string[] | undefined>>;
}) {
  if (!(await isMarketplaceOpen())) return <LandingPage />;
  const query = parseMarketHomeQuery(await searchParams);
  const access = await readMarketHome(query);
  if (access.kind === "closed") return <LandingPage />;
  return <MarketHome access={access} query={query} redirectSignedIn />;
}
