import {
  columnFilteringFeature,
  columnResizingFeature,
  columnSizingFeature,
  columnVisibilityFeature,
  createFilteredRowModel,
  createPaginatedRowModel,
  createSortedRowModel,
  globalFilteringFeature,
  rowPaginationFeature,
  rowSortingFeature,
  sortFn_alphanumeric,
  sortFn_datetime,
  sortFn_text,
  tableFeatures,
  type CellData,
  type ColumnDef as TanStackColumnDef,
  type RowData,
} from '@tanstack/react-table';

const baseFeatures = {
  columnFilteringFeature,
  globalFilteringFeature,
  columnVisibilityFeature,
  columnSizingFeature,
  columnResizingFeature,
  rowSortingFeature,
  // Always registered so both tables share one ColumnDef type; pagination only
  // takes effect when the paginatedRowModel slot below is present.
  rowPaginationFeature,
  filteredRowModel: createFilteredRowModel(),
  sortedRowModel: createSortedRowModel(),
  // The functions automatic sorting picks from; unregistered ones silently
  // fall back to a basic comparison.
  sortFns: {
    alphanumeric: sortFn_alphanumeric,
    datetime: sortFn_datetime,
    text: sortFn_text,
  },
};

export const features = tableFeatures(baseFeatures);

export const paginatedFeatures = tableFeatures({
  ...baseFeatures,
  paginatedRowModel: createPaginatedRowModel(),
});

export type ColumnDef<TData extends RowData, TValue extends CellData = CellData> =
  TanStackColumnDef<typeof features, TData, TValue>;
