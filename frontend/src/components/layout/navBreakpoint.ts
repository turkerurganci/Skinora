/**
 * T208 — P2P başlığındaki bağlantı satırı hangi genişlikte görünür, hesap
 * menüsündeki karşılığı hangi genişlikte kaybolur. İkisi hep aynı eşiktir.
 * Pazar yeri açıkken satır bir bağlantı uzar ve 768 px'te "Yeni işlem"
 * düğmesinin altına girer; o hâlde eşik 1024 px'tir. Kapalıyken bugünkü gibi.
 */
export function navBreakpoint(marketplaceOpen: boolean): { row: string; menu: string } {
  return marketplaceOpen
    ? { row: "lg:flex", menu: "lg:hidden" }
    : { row: "md:flex", menu: "md:hidden" };
}
