import { MonitoringView } from "@/components/admin/monitoring/MonitoringView";

/**
 * S23 — Admin Monitoring (04 §8.12, T172s). The backend enforces
 * VIEW_MONITORING; a refusal is shown as a sentence, not as an empty page.
 */
export default function AdminMonitoringPage() {
  return <MonitoringView />;
}
