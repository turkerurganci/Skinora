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

  it('T172g — maps the protection / partner-read commands', () => {
    const S = '76561198000000101';
    expect(parseArgs(['partner-unavailable', S, 'on', '--note', 'x'])).toEqual({
      command: 'partner-unavailable',
      args: { steamId: S, value: 'on' },
      note: 'x',
    });
    // A name given as a flag takes no positional.
    expect(parseArgs(['partner-unavailable', '--steamId', S, 'off']).args).toEqual({
      steamId: S,
      value: 'off',
    });
    expect(parseArgs(['session-down', 'on']).args).toEqual({ value: 'on' });
    expect(parseArgs(['rate-limit', '--seconds', '90']).args).toEqual({ seconds: '90' });
    expect(parseArgs(['expire-protection', '--steamId', S, '--asset', '12']).args).toEqual({
      steamId: S,
      asset: '12',
    });
    expect(parseArgs(['link-invalid', S, '--token', 'Ab_1']).args).toEqual({
      steamId: S,
      token: 'Ab_1',
    });
    expect(parseArgs(['add', S, 'USP_CORTEX_FT', '--untraceable']).args).toEqual({
      steamId: S,
      catalog: ['USP_CORTEX_FT'],
      untraceable: true,
    });
    expect(parseArgs(['twin', S, '--asset', '77']).args).toEqual({ steamId: S, asset: '77' });
    expect(
      parseArgs([
        'reverse',
        '--seller',
        'S',
        '--buyer',
        'B',
        '--asset',
        'A',
        '--seller-context',
        '16',
      ]).args,
    ).toEqual({ seller: 'S', buyer: 'B', asset: 'A', 'seller-context': '16' });
    expect(
      parseArgs([
        'deliver',
        '--seller',
        'S',
        '--buyer',
        'B',
        '--asset',
        'A',
        '--protection-days',
        '0',
      ]).args,
    ).toMatchObject({ 'protection-days': '0' });
  });

  it('rejects a flag without a value and stray arguments', () => {
    expect(() => parseArgs(['deliver', '--seller'])).toThrow(/needs a value/);
    expect(() => parseArgs(['deliver', 'oops'])).toThrow(/unexpected/);
    expect(() => parseArgs([])).toThrow(/usage/);
  });
});
