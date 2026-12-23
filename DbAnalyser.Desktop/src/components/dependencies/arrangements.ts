import type { Point } from './dependencyWalk';

/** Objects that were moved by hand, by name. All others keep their automatic place. */
export type Arrangement = Record<string, Point>;

const KEY = 'dbanalyser-3d-arrangements';

function readAll(): Record<string, Record<string, Arrangement>> {
  try {
    return JSON.parse(localStorage.getItem(KEY) ?? '{}');
  } catch {
    return {};
  }
}

export function loadArrangement(database: string, centre: string): Arrangement {
  return readAll()[database]?.[centre] ?? {};
}

export function saveArrangement(database: string, centre: string, arrangement: Arrangement) {
  const all = readAll();
  const ofDatabase = { ...all[database], [centre]: arrangement };
  if (Object.keys(arrangement).length === 0) delete ofDatabase[centre];
  try {
    localStorage.setItem(KEY, JSON.stringify({ ...all, [database]: ofDatabase }));
  } catch { /* storage is full, the arrangement only lasts until the next walk */ }
}
