import { describe, expect, it } from 'vitest';
import { parseArgs } from './steamFakeCli.js';

/** T172d — the CLI's argument parsing (the transport is a plain POST). */
describe('steamFakeCli parseArgs', () => {
  it('maps positionals and flags per command', () => {
    expect(
      parseArgs([
        'seed',
        '76561198000000101',
        'AK47_REDLINE_FT',
        'AWP_ASIIMOV_FT',
        '--note',
        'S5.1',
      ]),
    ).toEqual({
      command: 'seed',
      args: { steamId: '76561198000000101', catalog: ['AK47_REDLINE_FT', 'AWP_ASIIMOV_FT'] },
      note: 'S5.1',
    });
    expect(parseArgs(['hold', '76561198000000101', '--ma', 'off', '--note', 'S5.2'])).toEqual({
      command: 'hold',
      args: { steamId: '76561198000000101', ma: 'off' },
      note: 'S5.2',
    });
    expect(
      parseArgs(['reverse', '--seller', 'S', '--buyer', 'B', '--asset', 'A', '--rotate']),
    ).toEqual({
      command: 'reverse',
      args: { seller: 'S', buyer: 'B', asset: 'A', rotate: true },
    });
    expect(
      parseArgs(['visibility', '76561198000000101', 'no-inventory', '--note', 'x']).args,
    ).toEqual({
      steamId: '76561198000000101',
      value: 'no-inventory',
    });
  });

  it('rejects a flag without a value and stray arguments', () => {
    expect(() => parseArgs(['deliver', '--seller'])).toThrow(/needs a value/);
    expect(() => parseArgs(['deliver', 'oops'])).toThrow(/unexpected/);
    expect(() => parseArgs([])).toThrow(/usage/);
  });
});
