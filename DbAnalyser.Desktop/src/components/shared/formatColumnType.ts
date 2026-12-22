import type { ColumnInfo } from '../../api/types';

// For other types the database reports the storage size, which is not part of the type
const LENGTH_TYPES = /char|binary|^raw$|^bit varying$/i;

export function formatColumnType(c: ColumnInfo): string {
  const type = c.dataType.toLowerCase();
  if (c.maxLength && (LENGTH_TYPES.test(type) || (type === 'bit' && c.maxLength > 1)))
    return `${c.dataType}(${c.maxLength === -1 ? 'max' : c.maxLength})`;
  if (['decimal', 'numeric', 'number'].includes(type) && c.scale != null && (c.precision != null || type === 'number'))
    return `${c.dataType}(${c.precision ?? '*'},${c.scale})`;
  return c.dataType;
}
