import { appendFileSync, existsSync, mkdirSync, readFileSync } from 'fs';
import path from 'path';

/**
 * T172d — append-only journal of every control command that writes (and of
 * every refused write attempt). One JSON object per line in the state volume;
 * nothing ever truncates it — `reset` clears the Steam state, not the journal.
 * Holds no secret: steamIds, asset ids, classes, the command, the time and the
 * operator's note.
 */
export interface JournalEntry {
  ts: string;
  command: string;
  args: Record<string, unknown>;
  note: string | null;
  ok: boolean;
  result?: unknown;
  error?: string;
  before?: unknown;
  after?: unknown;
}

export class Journal {
  readonly file: string;

  constructor(readonly dir: string) {
    this.file = path.join(dir, 'journal.jsonl');
  }

  append(entry: JournalEntry): void {
    mkdirSync(this.dir, { recursive: true });
    appendFileSync(this.file, JSON.stringify(entry) + '\n', { encoding: 'utf8', mode: 0o600 });
  }

  /** Last `n` entries (oldest first). A line that does not parse is skipped. */
  tail(n: number): JournalEntry[] {
    if (!existsSync(this.file)) return [];
    const lines = readFileSync(this.file, 'utf8')
      .split('\n')
      .filter((l) => l.trim() !== '');
    const out: JournalEntry[] = [];
    for (const line of lines.slice(-Math.max(0, n))) {
      try {
        out.push(JSON.parse(line) as JournalEntry);
      } catch {
        // A torn last line after a crash; the earlier lines stay readable.
      }
    }
    return out;
  }

  lineCount(): number {
    if (!existsSync(this.file)) return 0;
    return readFileSync(this.file, 'utf8')
      .split('\n')
      .filter((l) => l.trim() !== '').length;
  }
}
