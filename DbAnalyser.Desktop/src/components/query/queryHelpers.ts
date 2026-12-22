import type { SQLNamespace } from '@codemirror/lang-sql';
import type { QueryHistoryEntry, DatabaseSchema } from '../../api/types';

// ── Constants ──

export const MAX_ROWS_OPTIONS = [100, 500, 1000, 5000, 10000, 0];
const QUERY_TABS_KEY_PREFIX = 'dbanalyser-query-tabs';
export const MAX_HISTORY = 50;
export const MIN_EDITOR_HEIGHT = 80;
export const MIN_RESULTS_HEIGHT = 80;

// ── Types ──

export interface QueryTab {
  id: string;
  title: string;
  sql: string;
  database?: string;
}

export interface SavedQuery {
  name: string;
  sql: string;
  savedAt: string;
}

export type ResultsView = 'results' | 'messages' | 'plan' | 'statistics' | 'performance' | 'chart';

// ── Storage key helpers ──

const HISTORY_KEY_PREFIX = 'dbanalyser-query-history';
const SAVED_QUERIES_KEY_PREFIX = 'dbanalyser-saved-queries';

export function historyKey(server: string | null): string {
  const suffix = server ? `-${server.replace(/[^a-zA-Z0-9]/g, '_')}` : '';
  return `${HISTORY_KEY_PREFIX}${suffix}`;
}

export function savedQueriesKey(server: string | null): string {
  const suffix = server ? `-${server.replace(/[^a-zA-Z0-9]/g, '_')}` : '';
  return `${SAVED_QUERIES_KEY_PREFIX}${suffix}`;
}

// ── Persistence helpers ──

export function loadHistory(key: string): QueryHistoryEntry[] {
  try {
    const raw = localStorage.getItem(key);
    return raw ? JSON.parse(raw) : [];
  } catch { return []; }
}

export function saveHistory(key: string, entries: QueryHistoryEntry[]) {
  try { localStorage.setItem(key, JSON.stringify(entries.slice(0, MAX_HISTORY))); } catch {}
}

export function loadSavedQueries(key: string): SavedQuery[] {
  try {
    const raw = localStorage.getItem(key);
    return raw ? JSON.parse(raw) : [];
  } catch { return []; }
}

export function saveSavedQueries(key: string, queries: SavedQuery[]) {
  try { localStorage.setItem(key, JSON.stringify(queries)); } catch {}
}

// ── Query tab persistence ──

export function queryTabsKey(server: string | null): string {
  const suffix = server ? `-${server.replace(/[^a-zA-Z0-9]/g, '_')}` : '';
  return `${QUERY_TABS_KEY_PREFIX}${suffix}`;
}

export function loadQueryTabs(key: string): { tabs: QueryTab[]; activeTabId: string } | null {
  try {
    const raw = localStorage.getItem(key);
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    if (parsed?.tabs?.length > 0) return parsed;
    return null;
  } catch { return null; }
}

export function saveQueryTabs(key: string, tabs: QueryTab[], activeTabId: string) {
  try { localStorage.setItem(key, JSON.stringify({ tabs, activeTabId })); } catch {}
}

// ── SQL statement splitting ──

// A single \s, because \s+ inside the repetition takes forever for many blanks
const PLSQL_BLOCK = /^(?:\s|--[^\n]*(?:\n|$)|\/\*[\s\S]*?\*\/)*(?:BEGIN\b|DECLARE\b|<<|CREATE\s+(?:OR\s+REPLACE\s+)?(?:(?:NON)?EDITIONABLE\s+)?(?:PROCEDURE|FUNCTION|PACKAGE|TRIGGER|TYPE)\b)/i;

/**
 * Find the SQL statement at the cursor position, delimited by GO or semicolons.
 * Oracle uses "/" on its own line instead of GO, and semicolons inside PL/SQL blocks don't end them.
 */
export function getStatementAtCursor(text: string, cursorPos: number, provider?: string): string {
  const parts: { start: number; end: number; text: string }[] = [];
  const goRegex = provider === 'oracle' ? /^[ \t]*\/[ \t]*$/gm : /^GO\s*$/gim;
  let lastEnd = 0;

  let match;
  while ((match = goRegex.exec(text)) !== null) {
    if (match.index > lastEnd) {
      const chunk = text.slice(lastEnd, match.index);
      parts.push({ start: lastEnd, end: match.index, text: chunk });
    }
    lastEnd = match.index + match[0].length;
  }
  if (lastEnd < text.length) {
    parts.push({ start: lastEnd, end: text.length, text: text.slice(lastEnd) });
  }

  if (provider === 'oracle') {
    const part = parts.find((p) => cursorPos >= p.start && cursorPos <= p.end && p.text.trim());
    if (part && PLSQL_BLOCK.test(part.text)) return part.text.trim();
    // Statements without a "/" between them are still separated by semicolons
    if (part && parts.length > 1) return getStatementAtCursor(part.text, cursorPos - part.start, provider);
  }

  if (parts.length <= 1) {
    const semiParts: { start: number; end: number; text: string }[] = [];
    let semiLast = 0;
    for (let i = 0; i < text.length; i++) {
      if (text[i] === ';') {
        semiParts.push({ start: semiLast, end: i + 1, text: text.slice(semiLast, i + 1) });
        semiLast = i + 1;
      }
    }
    if (semiLast < text.length) {
      semiParts.push({ start: semiLast, end: text.length, text: text.slice(semiLast) });
    }
    if (semiParts.length > 1) {
      for (const part of semiParts) {
        if (cursorPos >= part.start && cursorPos <= part.end && part.text.trim()) {
          return part.text.trim();
        }
      }
    }
  }

  for (const part of parts) {
    if (cursorPos >= part.start && cursorPos <= part.end && part.text.trim()) {
      return part.text.trim();
    }
  }

  return text.trim();
}

// ── Schema builder for autocomplete ──

export function buildSqlSchema(schema: DatabaseSchema | null | undefined, database?: string): SQLNamespace {
  if (!schema) return {};
  const matchesDb = (objDb?: string) => !database || !objDb || objDb.toLowerCase() === database.toLowerCase();
  const ns: Record<string, Record<string, string[]>> = {};

  for (const table of schema.tables) {
    if (!matchesDb(table.databaseName)) continue;
    const s = table.schemaName || 'dbo';
    if (!ns[s]) ns[s] = {};
    ns[s][table.tableName] = table.columns.map((c) => c.name);
  }
  for (const view of schema.views) {
    if (!matchesDb(view.databaseName)) continue;
    const s = view.schemaName || 'dbo';
    if (!ns[s]) ns[s] = {};
    ns[s][view.viewName] = view.columns.map((c) => c.name);
  }
  for (const proc of schema.storedProcedures) {
    if (!matchesDb(proc.databaseName)) continue;
    const s = proc.schemaName || 'dbo';
    if (!ns[s]) ns[s] = {};
    ns[s][proc.procedureName] = [];
  }
  for (const func of schema.functions) {
    if (!matchesDb(func.databaseName)) continue;
    const s = func.schemaName || 'dbo';
    if (!ns[s]) ns[s] = {};
    ns[s][func.functionName] = [];
  }
  return ns;
}

// ── SQL generation helpers for Query Explorer ──

import type { QueryResultSet, TableInfo } from '../../api/types';
import { formatColumnType } from '../shared/formatColumnType';

// Provider-aware identifier quoting
export function quoteName(name: string, provider?: string): string {
  if (provider === 'oracle' || provider === 'postgresql') return `"${name.replace(/"/g, '""')}"`;
  return `[${name.replace(/]/g, ']]')}]`;
}

// The API sends dates with seven decimals, such as 2026-12-22T10:00:00.1230000+01:00
const DATE_VALUE = /^(\d{4}-\d\d-\d\d)T(\d\d:\d\d:\d\d)\.(\d{7})(Z|[+-]\d\d:\d\d)?$/;

/** A date as every date type of the database accepts it, or null if the text is no date. */
function dateToSql(text: string, provider: string): string | null {
  const match = DATE_VALUE.exec(text);
  if (!match || provider === 'postgresql') return null;
  const [, date, time, decimals, zone] = match;
  const digits = decimals.replace(/0+$/, '');
  const exact = digits ? `${time}.${digits}` : time;
  if (provider === 'oracle') return `TIMESTAMP '${date} ${exact}${zone ? ` ${zone === 'Z' ? '+00:00' : zone}` : ''}'`;
  const literal = `'${date}T${exact}${zone ?? ''}'`;
  // The type datetime rejects text with more than three decimals
  return digits.length > 3 && !zone ? `CAST(${literal} AS datetime2)` : literal;
}

/** A binary value such as 0x00FF as each database reads it. Values that are too large become NULL with a comment. */
function binaryToSql(text: string, provider: string): string {
  const leftOut = (bytes: string | number) => `NULL /* binary, ${bytes} bytes */`;
  if (!text.startsWith('0x')) return leftOut(text.match(/\d+/)?.[0] ?? 'unknown');

  const hex = text.slice(2);
  if (provider === 'postgresql') return `'\\x${hex}'::bytea`;
  if (provider !== 'oracle') return text;
  if (!hex) return 'EMPTY_BLOB()';
  // Oracle accepts at most 4000 characters in one text
  return hex.length > 4000 ? leftOut(hex.length / 2) : `HEXTORAW('${hex}')`;
}

export function resultSetToInsert(resultSet: QueryResultSet, provider: string, tableName = 'TableName'): string {
  const table = quoteName(tableName, provider);
  if (resultSet.rows.length === 0) return `-- No rows to insert into ${table}`;

  let leftOut = 0;
  const toSql = (value: string | number | boolean | null, column: number): string => {
    if (value === null) return 'NULL';
    if (resultSet.binaryColumns?.includes(column)) {
      const binary = binaryToSql(String(value), provider);
      if (binary.startsWith('NULL')) leftOut++;
      return binary;
    }
    if (typeof value === 'number') return String(value);
    if (typeof value === 'boolean') return provider === 'postgresql' ? (value ? 'TRUE' : 'FALSE') : value ? '1' : '0';
    const text = String(value); // arrays, for example, are no strings
    return dateToSql(text, provider) ?? `'${text.replace(/'/g, "''")}'`;
  };

  const columns = resultSet.columns.map((name) => quoteName(name, provider)).join(', ');
  const inserts = resultSet.rows
    .map((row) => `INSERT INTO ${table} (${columns}) VALUES (${row.map(toSql).join(', ')});`)
    .join('\n');
  if (leftOut === 0) return inserts;
  return `-- ${leftOut} binary value${leftOut === 1 ? ' is too large and was' : 's are too large and were'} replaced by NULL\n${inserts}`;
}

function tableRef(table: TableInfo, provider?: string): string {
  return `${quoteName(table.schemaName, provider)}.${quoteName(table.tableName, provider)}`;
}

/** Statement that runs a procedure or function. A package cannot be run itself, only what it contains. */
export function generateExec(ref: string, provider: string, definition?: string): string {
  if (provider !== 'oracle') return `EXEC ${ref};\n`;
  const member = /^\s*(create or replace\s+)?package\b/i.test(definition ?? '') ? '.' : '';
  return `BEGIN ${ref}${member}; END;\n/\n`;
}

/** Statement that starts a job. Oracle takes the quoted name including the schema. */
export function generateRunJob(ref: string, jobName: string, provider: string): string {
  const text = (value: string) => `'${value.replace(/'/g, "''")}'`;
  return provider === 'oracle'
    ? `BEGIN DBMS_SCHEDULER.RUN_JOB(${text(ref)}); END;\n/\n`
    : `EXEC msdb.dbo.sp_start_job @job_name = ${text(jobName)};\n`;
}

/** Objects of the server itself, such as SQL Server jobs, belong to no database and are left out. */
export function groupByDatabase<T extends { databaseName?: string }>(items: T[]): Map<string, T[]> {
  const byDatabase = new Map<string, T[]>();
  for (const item of items) {
    if (!item.databaseName) continue;
    const group = byDatabase.get(item.databaseName);
    if (group) group.push(item);
    else byDatabase.set(item.databaseName, [item]);
  }
  return byDatabase;
}

export function generateSelectTop(table: TableInfo, n = 1000, provider?: string): string {
  const ref = tableRef(table, provider);
  if (provider === 'oracle') return `SELECT *\nFROM ${ref}\nOFFSET 0 ROWS FETCH NEXT ${n} ROWS ONLY\n`;
  if (provider === 'postgresql') return `SELECT *\nFROM ${ref}\nLIMIT ${n};\n`;
  return `SELECT TOP ${n} *\nFROM ${ref};\n`;
}

export function generateSelectCount(table: TableInfo, provider?: string): string {
  return `SELECT COUNT(*) AS "Count"\nFROM ${tableRef(table, provider)};\n`;
}

export function generateInsertTemplate(table: TableInfo, provider?: string): string {
  const cols = table.columns.filter((c) => !c.isIdentity && !c.isComputed);
  const colNames = cols.map((c) => quoteName(c.name, provider)).join(', ');
  const dateFn = provider === 'oracle' ? 'SYSDATE' : provider === 'postgresql' ? 'NOW()' : 'GETDATE()';
  const values = cols.map((c) => {
    if (c.dataType.toLowerCase().includes('char') || c.dataType.toLowerCase().includes('text')) return `''`;
    if (c.dataType.toLowerCase().includes('date') || c.dataType.toLowerCase().includes('timestamp')) return dateFn;
    if (c.isNullable) return 'NULL';
    return '0';
  }).join(', ');
  return `INSERT INTO ${tableRef(table, provider)} (${colNames})\nVALUES (${values});\n`;
}

export function generateColumnList(table: TableInfo, provider?: string): string {
  return table.columns.map((c) => quoteName(c.name, provider)).join(', ');
}

export function generateTableRef(table: TableInfo, provider?: string): string {
  return tableRef(table, provider);
}
