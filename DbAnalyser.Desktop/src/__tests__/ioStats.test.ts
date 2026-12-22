import { describe, it, expect } from 'vitest';
import { hasIoStats, parseOracleIoStats } from '../components/query/IoStatsView';

describe('IO statistics', () => {
  it('reads Oracle statistics and ignores other messages', () => {
    expect(parseOracleIoStats(['5 rows affected', 'IO: physical reads = 12', 'IO: other = 3'])).toEqual([
      { label: 'Blocks read from disk (physical reads)', value: 12 },
      { label: 'other', value: 3 },
    ]);
  });

  it('recognizes when there is something to show', () => {
    expect(hasIoStats(['5 rows affected'])).toBe(false);
    expect(hasIoStats(['IO: physical reads = 0'])).toBe(true);
    expect(hasIoStats(['IO statistics are not available: no access'])).toBe(true);
    expect(hasIoStats(["Table 'T'. Scan count 1, logical reads 5"])).toBe(true);
  });
});
