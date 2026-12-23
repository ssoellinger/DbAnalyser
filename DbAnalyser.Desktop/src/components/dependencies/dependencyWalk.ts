import type { ObjectDependency, TableDependency } from '../../api/types';

export interface Adjacency {
  types: Map<string, string>;
  uses: Map<string, Set<string>>;
  usedBy: Map<string, Set<string>>;
}

export interface WalkNode {
  id: string;
  type: string;
  /** Steps from the centre: positive for what it uses, negative for what depends on it. */
  level: number;
  /** The centre uses it and also depends on it. */
  inCycle: boolean;
}

export interface Walk {
  nodes: WalkNode[];
  /** From the object that uses to the one that is used. */
  links: { from: string; to: string; inCycle: boolean }[];
  /** Objects within the depth that are left out because there are too many. */
  hidden: number;
}

export const MAX_NODES = 300;

export function buildAdjacency(dependencies: TableDependency[], objectDependencies: ObjectDependency[]): Adjacency {
  const adjacency: Adjacency = { types: new Map(), uses: new Map(), usedBy: new Map() };
  const add = (map: Map<string, Set<string>>, key: string, value: string) => {
    const values = map.get(key);
    if (values) values.add(value);
    else map.set(key, new Set([value]));
  };
  const connect = (from: string, to: string) => {
    if (from === to) return;
    add(adjacency.uses, from, to);
    add(adjacency.usedBy, to, from);
  };

  for (const d of dependencies) {
    adjacency.types.set(d.fullName, d.objectType);
    d.dependsOn.forEach((to) => connect(d.fullName, to));
  }
  for (const d of objectDependencies) {
    if (!adjacency.types.has(d.fromFullName)) adjacency.types.set(d.fromFullName, d.fromType);
    if (!adjacency.types.has(d.toFullName)) adjacency.types.set(d.toFullName, d.toType);
    connect(d.fromFullName, d.toFullName);
  }
  return adjacency;
}

/** Steps to everything that can be reached in one direction, nearest first. */
function reach(neighbours: Map<string, Set<string>>, start: string, depth: number): Map<string, number> {
  const steps = new Map([[start, 0]]);
  for (const [name, step] of steps) {
    // A Map also visits the entries that are added meanwhile
    if (step === depth) continue;
    for (const next of neighbours.get(name) ?? []) if (!steps.has(next)) steps.set(next, step + 1);
  }
  return steps;
}

export function buildWalk({ types, uses, usedBy }: Adjacency, centre: string, depth: number, maxNodes = MAX_NODES): Walk {
  const up = reach(uses, centre, depth);
  const down = reach(usedBy, centre, depth);

  const all = [...new Set([...up.keys(), ...down.keys()])].map((id): WalkNode => {
    const above = up.get(id) ?? Infinity;
    const below = down.get(id) ?? Infinity;
    return {
      id,
      type: types.get(id) ?? 'Unknown',
      level: above <= below ? above : -below,
      inCycle: id !== centre && above < Infinity && below < Infinity,
    };
  });
  const nodes = all.sort((a, b) => Math.abs(a.level) - Math.abs(b.level)).slice(0, maxNodes);

  const visible = new Set(nodes.map((n) => n.id));
  const cyclic = new Set(nodes.filter((n) => n.inCycle || n.level === 0).map((n) => n.id));
  const links = nodes.flatMap((n) => [...(uses.get(n.id) ?? [])].filter((to) => visible.has(to)).map((to) => ({
    from: n.id,
    to,
    inCycle: (cyclic.has(n.id) && cyclic.has(to)) || !!uses.get(to)?.has(n.id),
  })));
  return { nodes, links, hidden: all.length - nodes.length };
}

export interface Point { x: number; y: number; z: number }

const LEVEL_HEIGHT = 80;
const SPACING = 45;

/** Every level is a flat disc of rings around the axis through the centre. */
export function placeNodes(nodes: WalkNode[]): Map<string, Point> {
  const levels = new Map<number, WalkNode[]>();
  for (const node of nodes) levels.set(node.level, [...(levels.get(node.level) ?? []), node]);

  const places = new Map<string, Point>();
  for (const [level, members] of levels) {
    let placed = 0;
    // A single object sits on the axis. Several start with the first ring, so that none hides the centre
    for (let ring = members.length === 1 ? 0 : 1; placed < members.length; ring++) {
      const count = ring === 0 ? 1 : Math.min(6 * ring, members.length - placed);
      for (let i = 0; i < count; i++) {
        const angle = (2 * Math.PI * i) / count + level;
        places.set(members[placed + i].id, {
          x: ring * SPACING * Math.cos(angle),
          y: level * LEVEL_HEIGHT,
          z: ring * SPACING * Math.sin(angle),
        });
      }
      placed += count;
    }
  }
  return places;
}

/** Camera that looks slightly down on the points and is just far enough away to see them all. */
export function frame(points: Point[], fieldOfView: number, aspect: number): { position: Point; target: Point } {
  const heights = points.map((p) => p.y);
  const middle = (Math.min(...heights) + Math.max(...heights)) / 2;
  const [up, back] = [Math.sin(0.3), Math.cos(0.3)];
  const tan = Math.tan((fieldOfView * Math.PI) / 360);
  const margin = 30; // for the objects themselves and their names

  const distance = Math.max(200, ...points.map((p) => {
    const y = p.y - middle;
    const vertical = (Math.abs(y * back - p.z * up) + margin) / tan;
    const horizontal = (Math.abs(p.x) + margin) / (tan * aspect);
    return y * up + p.z * back + Math.max(vertical, horizontal);
  }));
  return { position: { x: 0, y: middle + distance * up, z: distance * back }, target: { x: 0, y: middle, z: 0 } };
}
