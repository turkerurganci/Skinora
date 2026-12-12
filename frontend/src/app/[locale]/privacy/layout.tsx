import { titleMetadata } from "@/lib/i18n/pageMetadata";

export const generateMetadata = titleMetadata("privacy");

export default function Layout({ children }: { children: React.ReactNode }) {
  return children;
}
