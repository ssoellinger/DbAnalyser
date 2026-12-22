import { describe, it, expect } from 'vitest';
import { formatCount, formatSize } from '../components/indexing/indexFormat';

describe('index numbers', () => {
  it('tells an unknown count from zero', () => {
    expect(formatCount(0)).toBe('0');
    expect(formatCount(null)).toBe('not available');
    expect(formatCount(undefined)).toBe('not available'); // the API leaves out empty values
  });

  it('formats sizes', () => {
    expect(formatSize(0)).toBe('—');
    expect(formatSize(64)).toBe('64 KB');
    expect(formatSize(1536)).toBe('1.5 MB');
  });
});
