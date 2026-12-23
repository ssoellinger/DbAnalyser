import { describe, it, expect } from 'vitest';
import { buildAdjacency, buildImpact, buildWalk, frame, placeNodes } from '../components/dependencies/dependencyWalk';
import type { ObjectDependency, TableDependency } from '../api/types';

const object = (fullName: string, dependsOn: string[] = [], objectType = 'Table') =>
  ({ fullName, dependsOn, objectType }) as unknown as TableDependency;
const levels = (walk: ReturnType<typeof buildWalk>) => Object.fromEntries(walk.nodes.map((n) => [n.id, n.level]));

describe('buildWalk', () => {
  const adjacency = buildAdjacency(
    [object('Orders', ['Customers']), object('Customers'), object('vOrders', ['Orders'], 'View'), object('Other', ['Customers'])],
    [{ fromFullName: 'pReport', fromType: 'Procedure', toFullName: 'vOrders', toType: 'View' }] as unknown as ObjectDependency[],
  );

  it('puts what the object uses above it and what depends on it below', () => {
    expect(levels(buildWalk(adjacency, 'Orders', 2))).toEqual({ Orders: 0, Customers: 1, vOrders: -1, pReport: -2 });
  });

  it('stops at the depth', () => {
    expect(levels(buildWalk(adjacency, 'Orders', 1))).toEqual({ Orders: 0, Customers: 1, vOrders: -1 });
  });

  it('keeps the type of objects that are only known from a reference', () => {
    expect(buildWalk(adjacency, 'vOrders', 1).nodes.find((n) => n.id === 'pReport')?.type).toBe('Procedure');
  });

  it('shows each object of a cycle once and marks it', () => {
    const cycle = buildAdjacency([object('A', ['B', 'A']), object('B', ['A']), object('C', ['A'])], []);
    const walk = buildWalk(cycle, 'A', 3);
    expect(walk.nodes.map((n) => [n.id, n.inCycle])).toEqual([['A', false], ['B', true], ['C', false]]);
    // A->A is left out
    expect(walk.links.map((l) => [l.from, l.to, l.inCycle])).toEqual([['A', 'B', true], ['B', 'A', true], ['C', 'A', false]]);
  });

  it('marks two objects that use each other, also when the centre is not one of them', () => {
    const adjacency = buildAdjacency([object('A'), object('B', ['A', 'C']), object('C', ['A', 'B'])], []);
    expect(buildWalk(adjacency, 'A', 1).links.filter((l) => l.inCycle).map((l) => l.from)).toEqual(['B', 'C']);
  });

  it('keeps the nearest objects when there are too many, and counts the rest', () => {
    const chain = buildAdjacency([object('A', ['B1', 'B2']), object('B1', ['C1', 'C2']), object('B2'), object('C1'), object('C2')], []);
    const walk = buildWalk(chain, 'A', 2, 3);
    expect(walk.nodes.map((n) => n.id)).toEqual(['A', 'B1', 'B2']);
    expect(walk.hidden).toBe(2);
    expect(walk.links).toHaveLength(2);
  });
});

describe('buildImpact', () => {
  const uses = (from: string, to: string, fromType = 'View') =>
    ({ fromFullName: from, fromType, toFullName: to, toType: 'Table' }) as unknown as ObjectDependency;

  it('follows the code over any number of steps', () => {
    const chain = Array.from({ length: 9 }, (_, i) => uses(`v${i + 1}`, i === 0 ? 'T' : `v${i}`));
    const impact = buildImpact(buildAdjacency([object('T', ['Above']), object('Above')], chain), 'T');
    expect(impact.mayBreak.map((n) => n.id)).toEqual(['v1', 'v2', 'v3', 'v4', 'v5', 'v6', 'v7', 'v8', 'v9']);
    expect(impact.nodes.map((n) => n.level)).toEqual([0, -1, -2, -3, -4, -5, -6, -7, -8, -9]);
  });

  it('keeps tables that only have a foreign key apart and does not go on from them', () => {
    const adjacency = buildAdjacency(
      [object('Customers'), object('Orders', ['Customers']), object('Lines', ['Orders']), object('vOrders', ['Orders'], 'View')],
      [uses('vOrders', 'Orders'), uses('vCustomers', 'Customers')],
    );
    const impact = buildImpact(adjacency, 'Customers');
    expect(impact.mayBreak.map((n) => n.id)).toEqual(['vCustomers']);
    expect(impact.onlyKey.map((n) => n.id)).toEqual(['Orders']);
    expect(impact.nodes).toHaveLength(3);
  });

  it('counts a table with a foreign key and code as one that may break', () => {
    const impact = buildImpact(buildAdjacency([object('A'), object('B', ['A'])], [uses('B', 'A', 'Table')]), 'A');
    expect(impact.mayBreak.map((n) => n.id)).toEqual(['B']);
    expect(impact.onlyKey).toEqual([]);
  });

  it('finds objects that write the name in another case', () => {
    const adjacency = buildAdjacency([object('dbo.Orders'), object('dbo.v', ['DBO.orders'], 'View')], [uses('dbo.p', 'dbo.ORDERS', 'Procedure')]);
    expect(buildImpact(adjacency, 'dbo.Orders').mayBreak.map((n) => n.id).sort()).toEqual(['dbo.p', 'dbo.v']);
    expect([...adjacency.types.keys()]).toHaveLength(3);
  });

  it('does not mix up two objects that only differ in case', () => {
    const adjacency = buildAdjacency([object('s.a'), object('s.A')], [uses('s.v', 's.a'), uses('s.w', 's.A')]);
    expect(buildImpact(adjacency, 's.a').mayBreak.map((n) => n.id)).toEqual(['s.v']);
  });

  it('ends in a cycle and reports all objects even if not all are shown', () => {
    const adjacency = buildAdjacency([], [uses('A', 'B'), uses('B', 'A'), uses('C', 'B'), uses('D', 'C')]);
    const impact = buildImpact(adjacency, 'A', 2);
    expect(impact.mayBreak.map((n) => [n.id, n.inCycle])).toEqual([['B', true], ['C', false], ['D', false]]);
    expect([impact.nodes.length, impact.hidden]).toEqual([2, 2]);
  });
});

describe('placeNodes', () => {
  it('puts linked objects close together without moving any level or using a place twice', () => {
    // 12 tables with 4 views each, listed in an order that has nothing to do with the tables
    const tables = Array.from({ length: 12 }, (_, i) => object(`T${i}`, ['A']));
    const views = Array.from({ length: 48 }, (_, i) => object(`V${i}`, [`T${(i * 7) % 12}`], 'View'));
    const { nodes, links } = buildWalk(buildAdjacency([object('A'), ...tables, ...views], []), 'A', 2);
    const [before, after] = [placeNodes(nodes), placeNodes(nodes, links)];
    const length = (places: typeof before) => links.reduce((sum, l) => {
      const [a, b] = [places.get(l.from)!, places.get(l.to)!];
      return sum + Math.hypot(a.x - b.x, a.z - b.z);
    }, 0);

    expect(length(after)).toBeLessThan(length(before) * 0.75);
    expect(new Set([...after.values()].map((p) => `${p.x} ${p.y} ${p.z}`)).size).toBe(nodes.length);
    expect(nodes.every((n) => after.get(n.id)!.y === before.get(n.id)!.y)).toBe(true);
  });

  it('separates the levels and leaves space between all objects', () => {
    const names = Array.from({ length: 40 }, (_, i) => `T${i}`);
    const { nodes } = buildWalk(buildAdjacency([object('A', names), ...names.map((n) => object(n))], []), 'A', 1);
    const places = [...placeNodes(nodes).values()];

    expect(places[0]).toEqual({ x: 0, y: 0, z: 0 });
    expect(places.slice(1).every((p) => p.y > 0)).toBe(true);
    const distances = places.flatMap((a, i) => places.slice(i + 1).map((b) => Math.hypot(a.x - b.x, a.y - b.y, a.z - b.z)));
    expect(Math.min(...distances)).toBeGreaterThan(30);
  });
});

describe('frame', () => {
  it.each([[0.6], [1.7]])('keeps every object in the picture at an aspect ratio of %s', (aspect) => {
    const points = [{ x: 0, y: 0, z: 0 }, { x: 0, y: 160, z: 0 }, { x: 200, y: -80, z: 0 }, { x: -90, y: -160, z: 120 }];
    const { position, target } = frame(points, 50, aspect);

    const depthAxis = { y: position.y - target.y, z: position.z - target.z };
    const distance = Math.hypot(depthAxis.y, depthAxis.z);
    const [dy, dz] = [depthAxis.y / distance, depthAxis.z / distance];
    const tan = Math.tan((25 * Math.PI) / 180);
    for (const p of points) {
      const y = p.y - target.y;
      const away = distance - (y * dy + p.z * dz);
      expect(Math.abs(y * dz - p.z * dy) / (away * tan)).toBeLessThan(1);
      expect(Math.abs(p.x) / (away * tan * aspect)).toBeLessThan(1);
    }
  });
});
