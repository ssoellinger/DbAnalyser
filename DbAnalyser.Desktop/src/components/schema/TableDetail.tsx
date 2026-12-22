import { useState, useMemo } from 'react';
import { DataTable } from '../shared/DataTable';
import { OpenInCodeButton } from '../code/OpenInCodeButton';
import type { ColumnDef } from '../shared/tableFeatures';
import type { TableInfo, ColumnInfo, IndexInfo, ForeignKeyInfo } from '../../api/types';
import { generateTableDdl } from '../code/tableDdlGenerator';
import { formatColumnType } from '../shared/formatColumnType';

export function TableDetail({ table }: { table: TableInfo }) {
  const [showDdl, setShowDdl] = useState(false);
  const [copied, setCopied] = useState(false);
  const ddl = useMemo(() => generateTableDdl(table), [table]);
  const columnCols: ColumnDef<ColumnInfo, any>[] = [
    { header: '#', accessorKey: 'ordinalPosition', size: 40 },
    {
      header: 'Name',
      accessorKey: 'name',
      cell: ({ row }) => (
        <span className="flex items-center gap-1.5">
          {row.original.name}
          {row.original.isPrimaryKey && (
            <span className="text-[10px] px-1 rounded bg-accent/20 text-accent">PK</span>
          )}
          {row.original.isIdentity && (
            <span className="text-[10px] px-1 rounded bg-node-function/20 text-node-function">ID</span>
          )}
        </span>
      ),
    },
    { header: 'Type', accessorFn: (r) => formatColumnType(r) },
    { header: 'Nullable', accessorKey: 'isNullable', cell: ({ getValue }) => getValue() ? 'Yes' : 'No' },
    { header: 'Computed', accessorKey: 'isComputed', cell: ({ getValue }) => getValue() ? 'Yes' : '' },
    { header: 'Default', accessorKey: 'defaultValue', cell: ({ getValue }) => getValue() ?? '' },
  ];

  const indexCols: ColumnDef<IndexInfo, any>[] = [
    { header: 'Index', accessorKey: 'name' },
    { header: 'Type', accessorKey: 'type' },
    { header: 'Unique', accessorKey: 'isUnique', cell: ({ getValue }) => getValue() ? 'Yes' : 'No' },
    { header: 'Clustered', accessorKey: 'isClustered', cell: ({ getValue }) => getValue() ? 'Yes' : 'No' },
    { header: 'Columns', accessorFn: (r) => r.columns.join(', ') + (r.includedColumns ? ` (includes ${r.includedColumns.join(', ')})` : '') },
  ];

  const fkCols: ColumnDef<ForeignKeyInfo, any>[] = [
    { header: 'Name', accessorKey: 'name' },
    { header: 'Column', accessorKey: 'fromColumn' },
    { header: 'References', accessorFn: (r) => `${r.toSchema}.${r.toTable}.${r.toColumn}` },
    { header: 'Delete', accessorKey: 'deleteRule' },
    { header: 'Update', accessorKey: 'updateRule' },
  ];

  return (
    <div className="space-y-6">
      <div className="flex items-center gap-3">
        <h3 className="text-base font-semibold text-text-primary">{table.fullName}</h3>
        <OpenInCodeButton fullName={table.fullName} objectType="Table" label={table.tableName} variant="button" />
      </div>

      <div>
        <h4 className="text-sm font-medium text-text-secondary mb-2">
          Columns ({table.columns.length})
        </h4>
        <DataTable data={table.columns} columns={columnCols} searchable={false} pageSize={100} />
      </div>

      {table.indexes.length > 0 && (
        <div>
          <h4 className="text-sm font-medium text-text-secondary mb-2">
            Indexes ({table.indexes.length})
          </h4>
          <DataTable data={table.indexes} columns={indexCols} searchable={false} pageSize={50} />
        </div>
      )}

      {table.foreignKeys.length > 0 && (
        <div>
          <h4 className="text-sm font-medium text-text-secondary mb-2">
            Foreign Keys ({table.foreignKeys.length})
          </h4>
          <DataTable data={table.foreignKeys} columns={fkCols} searchable={false} pageSize={50} />
        </div>
      )}

      <div>
        <button
          onClick={() => setShowDdl(!showDdl)}
          className="text-sm font-medium text-text-secondary hover:text-text-primary transition-colors flex items-center gap-1.5"
        >
          <span className={`text-[10px] transition-transform inline-block ${showDdl ? 'rotate-90' : ''}`}>&#9654;</span>
          SQL Definition
        </button>
        {showDdl && (
          <div className="relative group/code mt-2 rounded border border-border bg-bg-secondary">
            <button
              onClick={() => {
                navigator.clipboard.writeText(ddl);
                setCopied(true);
                setTimeout(() => setCopied(false), 2000);
              }}
              className="absolute top-2 right-2 px-2 py-1 rounded text-[10px] bg-bg-card border border-border text-text-muted hover:text-text-primary hover:border-accent/50 transition-colors opacity-0 group-hover/code:opacity-100"
            >
              {copied ? 'Copied!' : 'Copy'}
            </button>
            <pre className="px-4 py-3 text-[11px] font-mono text-text-secondary overflow-x-auto whitespace-pre leading-relaxed max-h-[50vh] overflow-y-auto select-text">
              {ddl}
            </pre>
          </div>
        )}
      </div>
    </div>
  );
}
