import { MarketReadAbandonedError } from './PriorityRateLimitedQueue.js';

interface Flight<T> {
  result: Promise<T>;
  callers: number;
  stop: AbortController;
}

/** `joined` — the read was started by another caller; this one only got its result. */
export interface FlightOutcome<T> {
  value: T;
  joined: boolean;
}

/**
 * T185 — at most one running read per key; later callers get its result
 * (08 §11.2 "Tek okuma"). The read is stopped only when every caller has gone.
 */
export class SingleFlight<T> {
  private readonly flights = new Map<string, Flight<T>>();

  async run(
    key: string,
    start: (signal: AbortSignal) => Promise<T>,
    callerGone?: AbortSignal,
  ): Promise<FlightOutcome<T>> {
    if (callerGone?.aborted) throw new MarketReadAbandonedError('client_closed');

    const running = this.flights.get(key);
    const flight = running ?? this.launch(key, start);
    flight.callers += 1;

    let onGone!: () => void;
    const gone = new Promise<never>((_, reject) => {
      onGone = () => {
        flight.callers -= 1;
        if (flight.callers === 0) {
          // Nobody may join a read that is being stopped.
          this.forget(key, flight);
          flight.stop.abort();
        }
        reject(new MarketReadAbandonedError('client_closed'));
      };
    });
    callerGone?.addEventListener('abort', onGone);
    try {
      const value = await Promise.race([flight.result, gone]);
      return { value, joined: running !== undefined };
    } finally {
      callerGone?.removeEventListener('abort', onGone);
    }
  }

  private launch(key: string, start: (signal: AbortSignal) => Promise<T>): Flight<T> {
    const stop = new AbortController();
    const flight: Flight<T> = { result: start(stop.signal), callers: 0, stop };
    this.flights.set(key, flight);
    const done = (): void => this.forget(key, flight);
    flight.result.then(done, done);
    return flight;
  }

  private forget(key: string, flight: Flight<T>): void {
    if (this.flights.get(key) === flight) this.flights.delete(key);
  }
}
