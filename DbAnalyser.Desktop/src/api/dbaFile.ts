import type { AnalyzerName, AnalyzerStatus, DbaFile } from './types';

/** The part of the result that each analyzer fills. */
const RESULT_FIELDS: Record<AnalyzerName, string> = {
  schema: 'schema',
  profiling: 'profiles',
  relationships: 'relationships',
  quality: 'qualityIssues',
  usage: 'usageAnalysis',
  indexing: 'indexRecommendations',
};

/** Lists that the pages rely on, by the part they belong to. */
const LISTS: Record<string, string[]> = {
  schema: ['tables', 'views', 'storedProcedures', 'functions', 'triggers', 'synonyms', 'sequences', 'userDefinedTypes', 'jobs'],
  relationships: ['explicitRelationships', 'implicitRelationships', 'viewDependencies', 'dependencies'],
  usageAnalysis: ['objects'],
};

const isObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/** Reads a saved analysis. Throws an error for the user when the file is damaged or something else. */
export function parseDbaFile(content: string): DbaFile {
  let data: unknown;
  try { data = JSON.parse(content); } catch { throw new Error('This is not a .dba file, or it is damaged.'); }
  if (!isObject(data) || typeof data.version !== 'number') throw new Error('This is not a .dba file.');
  if (data.version !== 1) throw new Error('This file was saved by a newer version of DbAnalyser.');
  if (!isObject(data.metadata) || !isObject(data.result)) throw new Error('This .dba file is damaged.');

  const result = data.result;
  for (const field of ['profiles', 'qualityIssues', 'indexRecommendations', 'indexInventory', 'databases', 'failedDatabases'])
    if (result[field] != null && !Array.isArray(result[field])) throw new Error(`This .dba file is damaged (${field}).`);
  for (const [part, lists] of Object.entries(LISTS)) {
    const value = result[part];
    if (value == null) continue;
    if (!isObject(value)) throw new Error(`This .dba file is damaged (${part}).`);
    for (const list of lists) {
      value[list] ??= []; // older versions did not have all of them
      if (!Array.isArray(value[list])) throw new Error(`This .dba file is damaged (${part}.${list}).`);
    }
  }
  result.databases ??= [];
  result.failedDatabases ??= [];

  // Nothing is being loaded any more, whatever was going on when the file was saved
  data.metadata.analyzerStatus = Object.fromEntries(Object.entries(RESULT_FIELDS)
    .map(([analyzer, field]) => [analyzer, (result[field] != null ? 'loaded' : 'idle') satisfies AnalyzerStatus]));
  return data as unknown as DbaFile;
}
