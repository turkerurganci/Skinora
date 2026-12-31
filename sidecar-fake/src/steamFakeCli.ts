/**
 * T172d — operator CLI of the trial Steam simulation. Runs INSIDE the
 * container (`docker compose … exec -T skinora-steam-fake node dist/steamFakeCli.js …`;
 * host wrapper `scripts/trial/steam-fake.sh`) and talks to the control
 * listener on 127.0.0.1:5199, which nothing outside the container can reach.
 *
 *   state [<steamId>]                       catalog
 *   journal [--tail N]
 *   seed|add <steamId> <catalogKey>...      remove <steamId> --asset <id>
 *   visibility <steamId> public|private|unavailable|no-inventory|not-complete
 *   hold <steamId> --ma on|off|unavailable [--seconds N]
 *   limited <steamId> on|off|unavailable
 *   deliver --seller S --buyer B --asset A [--protection-days N]
 *   send-elsewhere --seller S --asset A --to T [--protection-days N]
 *   reverse --seller S --buyer B --asset A [--delivered D | --class C] [--rotate]
 *           [--seller-context 2|16]
 *   sell-on --buyer B --to T [--delivered D | --class C] [--protection-days N]
 *   wrong-item --seller S --buyer B --asset A --catalog K [--protection-days N]
 *   reset --confirm
 * T172g (trade protection + the platform account's partner reads):
 *   seed|add <steamId> <catalogKey>... [--untraceable]
 *   twin <steamId> --asset <assetId of the item to copy>
 *   expire-protection --steamId S --asset A
 *   link-invalid --steamId S --token T     link-valid --steamId S [--token T]
 *   partner-unavailable <steamId> on|off
 *   rate-limit --seconds N                 session-down on|off
 * Every writing command needs --note "<scenario id>".
 */

export const CONTROL_URL = 'http://127.0.0.1:5199/control';

export interface ParsedCommand {
  command: string;
  args: Record<string, unknown>;
  note?: string;
}

/** Positional arguments per command, in order (the rest are --flags). */
const POSITIONAL: Readonly<Record<string, readonly string[]>> = {
  state: ['steamId'],
  seed: ['steamId', 'catalog...'],
  add: ['steamId', 'catalog...'],
  remove: ['steamId'],
  visibility: ['steamId', 'value'],
  hold: ['steamId'],
  limited: ['steamId', 'value'],
  twin: ['steamId'],
  'expire-protection': ['steamId'],
  'link-invalid': ['steamId'],
  'link-valid': ['steamId'],
  'partner-unavailable': ['steamId', 'value'],
  'rate-limit': ['seconds'],
  'session-down': ['value'],
};

const BOOLEAN_FLAGS = new Set(['rotate', 'confirm', 'untraceable']);

export function parseArgs(argv: readonly string[]): ParsedCommand {
  const [command, ...rest] = argv;
  if (!command) throw new Error('usage: steamFakeCli <command> [args] --note "<scenario id>"');
  const args: Record<string, unknown> = {};
  let note: string | undefined;
  const positional: string[] = [];
  for (let i = 0; i < rest.length; i++) {
    const token = rest[i];
    if (token.startsWith('--')) {
      const name = token.slice(2);
      if (BOOLEAN_FLAGS.has(name)) {
        args[name] = true;
        continue;
      }
      const value = rest[i + 1];
      if (value === undefined || value.startsWith('--')) throw new Error(`--${name} needs a value`);
      i++;
      if (name === 'note') note = value;
      else if (name === 'catalog' && args.catalog !== undefined) {
        args.catalog = [...(args.catalog as string[]), value];
      } else if (name === 'catalog') args.catalog = [value];
      else args[name] = value;
    } else {
      positional.push(token);
    }
  }
  // A name already given as a --flag takes no positional (T172g:
  // `partner-unavailable --steamId S on` → steamId S, value on).
  const names = (POSITIONAL[command] ?? []).filter(
    (name) => args[name.replace(/\.\.\.$/, '')] === undefined,
  );
  for (let i = 0; i < names.length && positional.length > 0; i++) {
    const name = names[i];
    if (name.endsWith('...')) {
      args[name.slice(0, -3)] = positional.splice(0);
    } else {
      args[name] = positional.shift();
    }
  }
  if (positional.length > 0) throw new Error(`unexpected argument(s): ${positional.join(' ')}`);
  return note === undefined ? { command, args } : { command, args, note };
}

async function main(): Promise<number> {
  let parsed: ParsedCommand;
  try {
    parsed = parseArgs(process.argv.slice(2));
  } catch (err) {
    process.stderr.write(`${(err as Error).message}\n`);
    return 2;
  }
  let response: Response;
  try {
    response = await fetch(CONTROL_URL, {
      method: 'POST',
      headers: { 'content-type': 'application/json' },
      body: JSON.stringify(parsed),
    });
  } catch (err) {
    process.stderr.write(`control listener unreachable (${(err as Error).message})\n`);
    return 3;
  }
  const text = await response.text();
  process.stdout.write(text.endsWith('\n') ? text : `${text}\n`);
  return response.ok ? 0 : 1;
}

if (require.main === module) {
  void main().then((code) => process.exit(code));
}
