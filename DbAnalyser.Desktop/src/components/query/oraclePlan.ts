import type { PlanNode } from './ExecutionPlanView';

const UNITS: Record<string, number> = { K: 1e3, M: 1e6, G: 1e9, T: 1e12 };

/** Oracle shortens large numbers, e.g. "1200K". */
function expandNumber(text: string | undefined): string | null {
  const match = text?.trim().match(/^(\d+)([KMGT])?$/);
  return match ? String(Number(match[1]) * (UNITS[match[2]] ?? 1)) : null;
}

/** Parses the table printed by DBMS_XPLAN.DISPLAY, where the indentation of the operation is the tree. */
export function parseOraclePlan(text: string): PlanNode[] {
  const roots: PlanNode[] = [];
  const stack: PlanNode[] = [];
  const byId = new Map<string, PlanNode>();
  let columns: string[] | null = null;
  let conditions: string[] | null = null; // conditions of the operation being read, once past the table

  const lines = text.split(/\r?\n/);
  for (const line of lines) {
    if (line.startsWith('|')) {
      const cells = line.split('|').slice(1, -1);
      if (!columns) {
        columns = cells.map((c) => c.trim());
        continue;
      }
      const cell = (name: string) => cells[columns!.findIndex((c) => c.startsWith(name))];
      const id = cell('Id')?.replace('*', '').trim() ?? '';
      const operation = cell('Operation') ?? '';
      // One leading blank separates the text from the "|"
      const depth = operation.length - operation.trimStart().length - 1;
      const node: PlanNode = {
        operator: operation.trim(),
        detail: cell('Name')?.trim() ?? '',
        cost: cell('Cost')?.replace(/\s+/g, ' ').trim() || null,
        rows: expandNumber(cell('Rows')),
        executions: null,
        depth,
        children: [],
        raw: line,
      };
      byId.set(id, node);

      while (stack.length > 0 && stack[stack.length - 1].depth >= depth) stack.pop();
      (stack.length > 0 ? stack[stack.length - 1].children : roots).push(node);
      stack.push(node);
      continue;
    }

    if (/^Predicate Information/.test(line)) {
      conditions = [];
      continue;
    }
    if (!conditions) continue;
    if (/^\S/.test(line) && !line.startsWith('---')) break; // next section, e.g. "Note"

    const start = line.match(/^\s+(\d+) - (.*)/);
    const node = start && byId.get(start[1]);
    if (node) {
      conditions = [start[2].trim()];
      node.detail = [node.detail, conditions[0]].filter(Boolean).join(' | ');
      stack.length = 0;
      stack.push(node);
    } else if (line.trim() && !line.startsWith('---') && conditions.length > 0 && stack.length > 0) {
      // Long conditions wrap; access(...) and filter(...) each start a new one
      const separator = /^\s+(access|filter|storage)\(/.test(line) ? ' | ' : ' ';
      stack[0].detail += separator + line.trim();
    }
  }

  return roots;
}
