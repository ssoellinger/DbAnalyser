import type { ObjectDependency, TableDependency } from '../../api/types';

export interface Adjacency {
  types: Map<string, string>;
  uses: Map<string, Set<string>>;
  usedBy: Map<string, Set<string>>;
  /** The part of usedBy that comes from code, without tables that only have a foreign key. */
  usedInCode: Map<string, Set<string>>;
}

export interface WalkNode {
  id: string;
  type: string;
  /** Steps from the centre: positive for what it uses, negative for what depends on it. */
  level: number;
  /** The centre uses it and also depends on it. */
  inCycle: boolean;
  /** Only linked by a foreign key, see buildImpact. */
  onlyKey?: boolean;
}

export interface Walk {
  nodes: WalkNode[];
  /** From the object that uses to the one that is used. */
  links: { from: string; to: string; inCycle: boolean }[];
  /** Objects within the depth that are left out because there are too many. */
  hidden: number;
}

export interface Impact extends Walk {
  /** Everything that uses the centre in its code, directly or through others, nearest first. */
  mayBreak: WalkNode[];
  /** Tables with a foreign key to the centre that do not use it in code. */
  onlyKey: WalkNode[];
}

export const MAX_NODES = 300;

export function buildAdjacency(dependencies: TableDependency[], objectDependencies: ObjectDependency[]): Adjacency {
  const adjacency: Adjacency = { types: new Map(), uses: new Map(), usedBy: new Map(), usedInCode: new Map() };
  const add = (map: Map<string, Set<string>>, key: string, value: string) => {
    const values = map.get(key);
    if (values) values.add(value);
    else map.set(key, new Set([value]));
  };
  // Code may write a name in another case than the database does. Exact names win, because some databases
  // allow two names that only differ in case
  const exact = new Set(dependencies.map((d) => d.fullName));
  const anyCase = new Map(dependencies.map((d) => [d.fullName.toLowerCase(), d.fullName]));
  const known = (name: string) => exact.has(name) ? name : anyCase.get(name.toLowerCase()) ?? name;
  const connect = (from: string, to: string, inCode: boolean) => {
    if (from === to) return;
    add(adjacency.uses, from, to);
    add(adjacency.usedBy, to, from);
    if (inCode) add(adjacency.usedInCode, to, from);
  };

  for (const d of dependencies) {
    adjacency.types.set(d.fullName, d.objectType);
    // The code of a table, if it has any, is among the object dependencies
    d.dependsOn.forEach((to) => connect(d.fullName, known(to), d.objectType !== 'Table'));
  }
  for (const d of objectDependencies) {
    const [from, to] = [known(d.fromFullName), known(d.toFullName)];
    if (!adjacency.types.has(from)) adjacency.types.set(from, d.fromType);
    if (!adjacency.types.has(to)) adjacency.types.set(to, d.toType);
    connect(from, to, true);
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

export function buildWalk(adjacency: Adjacency, centre: string, depth: number, maxNodes = MAX_NODES): Walk {
  const { types, uses, usedBy } = adjacency;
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
  return pickNearest(adjacency, all, maxNodes);
}

/** What a change of the centre can reach, however many steps away. */
export function buildImpact(adjacency: Adjacency, centre: string, maxNodes = MAX_NODES): Impact {
  const { types, uses, usedBy, usedInCode } = adjacency;
  const node = (id: string, level: number): WalkNode => ({
    id,
    type: types.get(id) ?? 'Unknown',
    level,
    inCycle: level !== 0 && !!uses.get(centre)?.has(id),
  });
  const steps = reach(usedInCode, centre, Infinity);
  const [root, ...mayBreak] = [...steps].map(([id, step]) => node(id, step && -step));
  // A key only concerns the table that has it, not what in turn uses that table
  const onlyKey = [...(usedBy.get(centre) ?? [])]
    .filter((id) => !steps.has(id))
    .map((id): WalkNode => ({ ...node(id, -1), onlyKey: true }));
  return { ...pickNearest(adjacency, [root, ...mayBreak, ...onlyKey], maxNodes), mayBreak, onlyKey };
}

function pickNearest({ uses }: Adjacency, all: WalkNode[], maxNodes: number): Walk {
  const nodes = [...all].sort((a, b) => Math.abs(a.level) - Math.abs(b.level)).slice(0, maxNodes);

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
/** Wide rings use the width of the picture and leave space for the names. */
const SPACING = 65;

/** Every level is a flat disc of rings around the axis through the centre, with linked objects close together. */
export function placeNodes(nodes: WalkNode[], links: Walk['links'] = []): Map<string, Point> {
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
  shortenLinks([...levels.values()], links, places);
  return places;
}

/** Swaps objects of the same level as long as that makes the links shorter. */
function shortenLinks(levels: WalkNode[][], links: Walk['links'], places: Map<string, Point>) {
  // Numbers instead of names, because this compares every pair of a level several times
  const ids = [...places.keys()];
  const at = ids.map((id) => places.get(id)!);
  const index = new Map(ids.map((id, i) => [id, i]));
  const linked: number[][] = ids.map(() => []);
  for (const { from, to } of links) {
    linked[index.get(from)!].push(index.get(to)!);
    linked[index.get(to)!].push(index.get(from)!);
  }
  /** Length of all links of an object if it was at this place, except the one to its swap partner. */
  const length = (object: number, place: Point, partner: number) => {
    let sum = 0;
    for (const other of linked[object]) {
      if (other === partner) continue;
      const x = at[other].x - place.x;
      const z = at[other].z - place.z;
      sum += Math.sqrt(x * x + z * z);
    }
    return sum;
  };

  const groups = levels.map((members) => members.map((n) => index.get(n.id)!));
  let swapped = true;
  for (let pass = 0; swapped && pass < 8; pass++) {
    swapped = false;
    for (const group of groups) {
      for (const a of group) {
        for (const b of group) {
          if (b <= a) continue;
          const now = length(a, at[a], b) + length(b, at[b], a);
          if (length(a, at[b], b) + length(b, at[a], a) < now - 0.01) {
            [at[a], at[b]] = [at[b], at[a]];
            swapped = true;
          }
        }
      }
    }
  }
  ids.forEach((id, i) => places.set(id, at[i]));
}

/** How far the camera looks down, in radians. Flat enough to tell the levels apart, steep enough to see into the rings. */
const CAMERA_ANGLE = 0.42;

/** Camera that looks slightly down on the points and is just far enough away to see them all. */
export function frame(points: Point[], fieldOfView: number, aspect: number): { position: Point; target: Point } {
  const heights = points.map((p) => p.y);
  const middle = (Math.min(...heights) + Math.max(...heights)) / 2;
  const [up, back] = [Math.sin(CAMERA_ANGLE), Math.cos(CAMERA_ANGLE)];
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
