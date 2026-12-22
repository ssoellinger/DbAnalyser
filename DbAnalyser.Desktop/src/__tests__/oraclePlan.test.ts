import { describe, it, expect } from 'vitest';
import { parseOraclePlan } from '../components/query/oraclePlan';

const PLAN = `Plan hash value: 277914806
 
----------------------------------------------------------------------------------------------------
| Id  | Operation                    | Name                | Rows  | Bytes | Cost (%CPU)| Time     |
----------------------------------------------------------------------------------------------------
|   0 | SELECT STATEMENT             |                     |     4 |   308 |     6  (17)| 00:00:01 |
|   1 |  MERGE JOIN                  |                     |     4 |   308 |     6  (17)| 00:00:01 |
|   2 |   TABLE ACCESS BY INDEX ROWID| ORDERS              |  1200K|   116 |     2   (0)| 00:00:01 |
|   3 |    INDEX FULL SCAN           | IDX_ORDERS_CUSTOMER |     4 |       |     1   (0)| 00:00:01 |
|*  4 |   SORT JOIN                  |                     |     4 |   192 |     4  (25)| 00:00:01 |
|*  5 |    TABLE ACCESS FULL         | CUSTOMERS           |     4 |   192 |     3   (0)| 00:00:01 |
----------------------------------------------------------------------------------------------------
 
Predicate Information (identified by operation id):
---------------------------------------------------
 
   4 - access("C"."ID"="O"."CUSTOMER_ID")
       filter("C"."ID"="O"."CUSTOMER_ID")
   5 - filter("C"."NAME"='A' AND
              "C"."ACTIVE"=1)
 
Note
-----
   - dynamic statistics used: dynamic sampling (level=2)`;

describe('parseOraclePlan', () => {
  const [root] = parseOraclePlan(PLAN);

  it('builds the tree from the indentation', () => {
    expect(parseOraclePlan(PLAN)).toHaveLength(1);
    expect(root.operator).toBe('SELECT STATEMENT');
    const join = root.children[0];
    expect(join.children.map((c) => c.operator)).toEqual(['TABLE ACCESS BY INDEX ROWID', 'SORT JOIN']);
    expect(join.children[0].children[0]).toMatchObject({ operator: 'INDEX FULL SCAN', detail: 'IDX_ORDERS_CUSTOMER', cost: '1 (0)' });
  });

  it('expands shortened row counts', () => {
    expect(root.children[0].children[0].rows).toBe('1200000');
  });

  it('adds the conditions to their operation', () => {
    const sort = root.children[0].children[1];
    expect(sort.detail).toBe('access("C"."ID"="O"."CUSTOMER_ID") | filter("C"."ID"="O"."CUSTOMER_ID")');
    expect(sort.children[0].detail).toBe('CUSTOMERS | filter("C"."NAME"=\'A\' AND "C"."ACTIVE"=1)');
  });

  it('returns nothing for text without a plan table', () => {
    expect(parseOraclePlan('Error: cannot fetch plan')).toEqual([]);
  });
});
