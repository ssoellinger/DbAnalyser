import { afterEach, beforeEach, describe, it, expect, vi } from 'vitest';
import { loadArrangement, saveArrangement } from '../components/dependencies/arrangements';

describe('arrangements', () => {
  let stored: Record<string, string>;
  beforeEach(() => {
    stored = {};
    vi.stubGlobal('localStorage', {
      getItem: (key: string) => stored[key] ?? null,
      setItem: (key: string, value: string) => { stored[key] = value; },
    });
  });
  afterEach(() => vi.unstubAllGlobals());

  it('keeps the moved objects for each database and centre', () => {
    saveArrangement('Shop', 'dbo.Orders', { 'dbo.Customers': { x: 1, y: 2, z: 3 } });
    saveArrangement('Shop', 'dbo.Customers', { 'dbo.Orders': { x: 4, y: 5, z: 6 } });

    expect(loadArrangement('Shop', 'dbo.Orders')).toEqual({ 'dbo.Customers': { x: 1, y: 2, z: 3 } });
    expect(loadArrangement('Shop', 'dbo.Customers')).toEqual({ 'dbo.Orders': { x: 4, y: 5, z: 6 } });
    expect(loadArrangement('Other', 'dbo.Orders')).toEqual({});
  });

  it('forgets a centre that has no moved objects any more', () => {
    saveArrangement('Shop', 'dbo.Orders', { 'dbo.Customers': { x: 1, y: 2, z: 3 } });
    saveArrangement('Shop', 'dbo.Orders', {});
    expect(Object.values(stored).join()).not.toContain('dbo.Orders');
  });

  it('starts empty when the stored data is damaged', () => {
    saveArrangement('Shop', 'a', { b: { x: 1, y: 2, z: 3 } });
    for (const key of Object.keys(stored)) stored[key] = '{';
    expect(loadArrangement('Shop', 'a')).toEqual({});
  });
});
