/**
 * T172d — the simulation's Prometheus text, hand-written (three series; no
 * prom-client in this package). `skinora_steam_fake_active` is the constant 1
 * that says "this process is the simulation", next to the backend's own
 * `skinora_backend_steam_simulated` gauge (the one the dashboard reads).
 */
export class TrialMetrics {
  private readonly control = new Map<string, number>();
  private readonly api = new Map<string, number>();

  incControl(command: string): void {
    this.control.set(command, (this.control.get(command) ?? 0) + 1);
  }

  incApi(route: string, status: number): void {
    const key = `${route}\u0000${status}`;
    this.api.set(key, (this.api.get(key) ?? 0) + 1);
  }

  render(): string {
    const esc = (v: string) => v.replace(/\\/g, '\\\\').replace(/"/g, '\\"').replace(/\n/g, '\\n');
    const lines: string[] = [
      '# HELP skinora_steam_fake_active 1 while the trial Steam simulation is running',
      '# TYPE skinora_steam_fake_active gauge',
      'skinora_steam_fake_active 1',
      '# HELP skinora_steam_fake_control_commands_total Control commands executed, by command',
      '# TYPE skinora_steam_fake_control_commands_total counter',
    ];
    for (const [command, n] of [...this.control].sort()) {
      lines.push(`skinora_steam_fake_control_commands_total{command="${esc(command)}"} ${n}`);
    }
    lines.push(
      '# HELP skinora_steam_fake_api_requests_total Backend requests answered, by route and status',
      '# TYPE skinora_steam_fake_api_requests_total counter',
    );
    for (const [key, n] of [...this.api].sort()) {
      const [route, status] = key.split('\u0000');
      lines.push(
        `skinora_steam_fake_api_requests_total{route="${esc(route)}",status="${status}"} ${n}`,
      );
    }
    return lines.join('\n') + '\n';
  }
}
