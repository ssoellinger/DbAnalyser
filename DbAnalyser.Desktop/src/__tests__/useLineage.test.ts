import { describe, it, expect } from 'vitest';
import { computeLineage } from '../hooks/useLineage';
import type { ObjectDependency, TableDependency } from '../api/types';

describe('computeLineage', () => {
  it('lists each object once when names are qualified with a database', () => {
    const dependencies = [
      { fullName: 'Shop.dbo.Orders', dependsOn: [] },
      { fullName: 'Shop.dbo.vOrders', dependsOn: ['Shop.dbo.Orders'] },
    ] as unknown as TableDependency[];
    const objectDependencies = [
      { fromSchema: 'dbo', fromName: 'vOrders', fromFullName: 'Shop.dbo.vOrders', toFullName: 'Shop.dbo.Orders' },
    ] as unknown as ObjectDependency[];

    const { downstream } = computeLineage('Shop.dbo.Orders', dependencies, objectDependencies);

    expect([...downstream.values()].flat()).toEqual(['Shop.dbo.vOrders']);
  });
});
