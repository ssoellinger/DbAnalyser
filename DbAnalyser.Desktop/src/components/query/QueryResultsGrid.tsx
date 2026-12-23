import { useMemo, useCallback, useState, type ReactNode } from 'react';
import type { ColumnDef } from '../shared/tableFeatures';
import { DataTable } from '../shared/DataTable';
import type { QueryResultSet } from '../../api/types';
import { useStore } from '../../hooks/useStore';
import { compareNumbers, resultSetToInsert } from './queryHelpers';

interface QueryResultsGridProps {
  resultSet: QueryResultSet;
}

type RowData = unknown[];

function cellToString(val: unknown): string {
  if (val === null || val === undefined) return 'NULL';
  return String(val);
}

/** Highlight matching text segments */
function highlightText(text: string, filter: string): ReactNode {
  if (!filter) return text;
  const idx = text.toLowerCase().indexOf(filter.toLowerCase());
  if (idx === -1) return text;
  return (
    <>
      {text.slice(0, idx)}
      <mark className="bg-accent/30 text-text-primary rounded-sm px-0.5">{text.slice(idx, idx + filter.length)}</mark>
      {text.slice(idx + filter.length)}
    </>
  );
}

function resultSetToCsv(resultSet: QueryResultSet): string {
  const escape = (v: string) => {
    if (v.includes(',') || v.includes('"') || v.includes('\n')) {
      return `"${v.replace(/"/g, '""')}"`;
    }
    return v;
  };
  const header = resultSet.columns.map(escape).join(',');
  const rows = resultSet.rows.map((row) =>
    row.map((v) => escape(cellToString(v))).join(','),
  );
  return [header, ...rows].join('\n');
}

function resultSetToJson(resultSet: QueryResultSet): string {
  const objects = resultSet.rows.map((row) => {
    const obj: Record<string, unknown> = {};
    resultSet.columns.forEach((col, i) => {
      obj[col] = row[i];
    });
    return obj;
  });
  return JSON.stringify(objects, null, 2);
}

function resultSetToMarkdown(resultSet: QueryResultSet): string {
  const header = '| ' + resultSet.columns.join(' | ') + ' |';
  const separator = '| ' + resultSet.columns.map(() => '---').join(' | ') + ' |';
  const rows = resultSet.rows.map((row) =>
    '| ' + row.map((v) => cellToString(v).replace(/\|/g, '\\|')).join(' | ') + ' |'
  );
  return [header, separator, ...rows].join('\n');
}

function downloadFile(content: string, filename: string, mimeType: string) {
  const blob = new Blob([content], { type: `${mimeType};charset=utf-8;` });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  a.click();
  URL.revokeObjectURL(url);
}

function timestamp(): string {
  return new Date().toISOString().slice(0, 19).replace(/:/g, '-');
}

export function QueryResultsGrid({ resultSet }: QueryResultsGridProps) {
  const providerType = useStore((s) => s.providerType);
  const { columns: colNames, rows, binaryColumns } = resultSet;
  const [copiedCell, setCopiedCell] = useState<string | null>(null);
  const [showExportMenu, setShowExportMenu] = useState(false);
  const [filterTerm, setFilterTerm] = useState('');

  const handleCellClick = useCallback((text: string, cellId: string) => {
    navigator.clipboard.writeText(text).catch(() => {});
    setCopiedCell(cellId);
    setTimeout(() => setCopiedCell(null), 800);
  }, []);

  const columns = useMemo<ColumnDef<RowData, unknown>[]>(
    () => [
      // Row number column
      {
        id: '_rowNum',
        header: '#',
        cell: ({ row }) => (
          <span className="text-text-muted text-xs">{row.index + 1}</span>
        ),
        size: 50,
        enableSorting: false,
      },
      ...colNames.map((col, colIdx) => ({
        // Not by name: a dot in it, as in Orders.Id, would be taken for a path
        id: String(colIdx),
        accessorFn: (row: RowData) => row[colIdx],
        // Long numbers are texts, next to shorter ones that are not
        ...(resultSet.longNumberColumns?.includes(colIdx) && {
          sortFn: (a: { original: RowData }, b: { original: RowData }) => compareNumbers(a.original[colIdx], b.original[colIdx]),
        }),
        header: col,
        cell: ({ getValue, row }: { getValue: () => unknown; row: { index: number } }) => {
          const val = getValue();
          const text = cellToString(val);
          // A long binary value is only shown in part, but copied as a whole
          const shown = binaryColumns?.includes(colIdx) && text.length > 66 ? `${text.slice(0, 66)}… (${text.length / 2 - 1} bytes)` : text;
          const cellId = `${row.index}-${colIdx}`;
          const isCopied = copiedCell === cellId;
          return (
            <span
              onClick={() => handleCellClick(text, cellId)}
              className={`cursor-pointer rounded px-0.5 -mx-0.5 transition-colors hover:bg-white/5 ${isCopied ? 'bg-green-500/20 text-green-400' : ''}`}
              title="Click to copy"
            >
              {val === null || val === undefined
                ? <span className="italic text-text-muted">NULL</span>
                : highlightText(shown, filterTerm)}
            </span>
          );
        },
      })),
    ],
    [colNames, binaryColumns, copiedCell, handleCellClick, filterTerm],
  );

  const [copyFeedback, setCopyFeedback] = useState('');

  const showFeedback = useCallback((msg: string) => {
    setCopyFeedback(msg);
    setTimeout(() => setCopyFeedback(''), 1500);
  }, []);

  const copyAllResults = useCallback(() => {
    const csv = resultSetToCsv(resultSet);
    navigator.clipboard.writeText(csv)
      .then(() => showFeedback('Copied all rows'))
      .catch(() => showFeedback('Copy failed'));
  }, [resultSet, showFeedback]);

  const exportCsv = useCallback(() => {
    downloadFile(resultSetToCsv(resultSet), `query-results-${timestamp()}.csv`, 'text/csv');
  }, [resultSet]);

  const exportJson = useCallback(() => {
    downloadFile(resultSetToJson(resultSet), `query-results-${timestamp()}.json`, 'application/json');
    setShowExportMenu(false);
  }, [resultSet]);

  const exportInsert = useCallback(() => {
    downloadFile(resultSetToInsert(resultSet, providerType), `query-results-${timestamp()}.sql`, 'text/sql');
    setShowExportMenu(false);
  }, [resultSet, providerType]);

  const copyAsJson = useCallback(() => {
    navigator.clipboard.writeText(resultSetToJson(resultSet))
      .then(() => showFeedback('Copied as JSON'))
      .catch(() => showFeedback('Copy failed'));
    setShowExportMenu(false);
  }, [resultSet, showFeedback]);

  const copyAsInsert = useCallback(() => {
    navigator.clipboard.writeText(resultSetToInsert(resultSet, providerType))
      .then(() => showFeedback('Copied as INSERT'))
      .catch(() => showFeedback('Copy failed'));
    setShowExportMenu(false);
  }, [resultSet, providerType, showFeedback]);

  const copyAsMarkdown = useCallback(() => {
    navigator.clipboard.writeText(resultSetToMarkdown(resultSet))
      .then(() => showFeedback('Copied as Markdown'))
      .catch(() => showFeedback('Copy failed'));
    setShowExportMenu(false);
  }, [resultSet, showFeedback]);

  return (
    <div className="flex flex-col gap-2 flex-1 min-h-0">
      <div className="flex items-center gap-2 flex-shrink-0">
        <button
          onClick={copyAllResults}
          className="px-2 py-1 text-xs rounded border border-border text-text-secondary hover:text-text-primary hover:bg-bg-hover transition-colors"
          title="Copy all results as CSV to clipboard"
        >
          Copy All
        </button>
        <button
          onClick={exportCsv}
          className="px-2 py-1 text-xs rounded border border-border text-text-secondary hover:text-text-primary hover:bg-bg-hover transition-colors"
          title="Download as CSV file"
        >
          Export CSV
        </button>

        {/* Export dropdown */}
        <div className="relative">
          <button
            onClick={() => setShowExportMenu(!showExportMenu)}
            className="px-2 py-1 text-xs rounded border border-border text-text-secondary hover:text-text-primary hover:bg-bg-hover transition-colors"
            title="More export options"
          >
            Export &#9662;
          </button>
          {showExportMenu && (
            <>
              <div className="fixed inset-0 z-40" onClick={() => setShowExportMenu(false)} />
              <div className="absolute top-full left-0 mt-1 w-44 bg-bg-secondary border border-border rounded shadow-lg z-50">
                <button onClick={exportJson}
                  className="w-full text-left px-3 py-2 text-xs hover:bg-bg-hover transition-colors text-text-primary">
                  Export JSON
                </button>
                <button onClick={exportInsert}
                  className="w-full text-left px-3 py-2 text-xs hover:bg-bg-hover transition-colors text-text-primary">
                  Export SQL INSERT
                </button>
                <div className="border-t border-border" />
                <button onClick={copyAsJson}
                  className="w-full text-left px-3 py-2 text-xs hover:bg-bg-hover transition-colors text-text-primary">
                  Copy as JSON
                </button>
                <button onClick={copyAsInsert}
                  className="w-full text-left px-3 py-2 text-xs hover:bg-bg-hover transition-colors text-text-primary">
                  Copy as INSERT
                </button>
                <button onClick={copyAsMarkdown}
                  className="w-full text-left px-3 py-2 text-xs hover:bg-bg-hover transition-colors text-text-primary">
                  Copy as Markdown
                </button>
              </div>
            </>
          )}
        </div>

        {copyFeedback && (
          <span className="text-xs text-green-400">{copyFeedback}</span>
        )}

        {/* Row count */}
        <span className="ml-auto text-xs text-text-muted">
          {resultSet.totalRowsReturned.toLocaleString()} row{resultSet.totalRowsReturned !== 1 ? 's' : ''}
          {resultSet.truncated && <span className="text-amber-400 ml-1">(truncated)</span>}
        </span>
      </div>
      <DataTable
        data={rows}
        columns={columns}
        searchable={rows.length > 10}
        searchPlaceholder="Filter results..."
        enableColumnResizing
        onFilterChange={setFilterTerm}
      />
    </div>
  );
}
