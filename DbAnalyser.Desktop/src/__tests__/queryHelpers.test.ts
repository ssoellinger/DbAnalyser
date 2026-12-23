import type { QueryResultSet } from '../api/types';
import { describe, it, expect } from 'vitest';
import {
  generateSelectTop, generateSelectCount,
  generateInsertTemplate, generateColumnList, generateTableRef, generateExec, generateRunJob, groupByDatabase, quoteName, resultSetToInsert, compareNumbers,
} from '../components/query/queryHelpers';
import { getStatementAtCursor } from '../components/query/sqlStatements';
import type { TableInfo } from '../api/types';

// Helper to create a minimal TableInfo
function table(schema = 'dbo', name = 'Orders', columns: { name: string; dataType: string; isIdentity?: boolean; isComputed?: boolean; isNullable?: boolean }[] = []): TableInfo {
  return {
    schemaName: schema,
    tableName: name,
    fullName: `${schema}.${name}`,
    columns: columns.map((c, i) => ({
      name: c.name,
      dataType: c.dataType,
      maxLength: null,
      precision: null,
      scale: null,
      isNullable: c.isNullable ?? false,
      isPrimaryKey: false,
      isIdentity: c.isIdentity ?? false,
      isComputed: c.isComputed ?? false,
      defaultValue: null,
      ordinalPosition: i + 1,
    })),
    indexes: [],
    foreignKeys: [],
  };
}

describe('getStatementAtCursor', () => {
  it('copes with many blanks before an Oracle statement', () => {
    const start = performance.now();
    expect(getStatementAtCursor(' '.repeat(26) + 'SELECT 1 FROM dual', 30, 'oracle')).toBe('SELECT 1 FROM dual');
    expect(performance.now() - start).toBeLessThan(100);
  });

  it('returns full text when no delimiters', () => {
    expect(getStatementAtCursor('SELECT * FROM Orders', 5)).toBe('SELECT * FROM Orders');
  });

  it('finds statement at cursor with semicolons', () => {
    const sql = 'SELECT 1;\nSELECT 2;\nSELECT 3;';
    expect(getStatementAtCursor(sql, 0)).toBe('SELECT 1;');
    expect(getStatementAtCursor(sql, 12)).toBe('SELECT 2;');
    expect(getStatementAtCursor(sql, 22)).toBe('SELECT 3;');
  });

  it('finds statement with GO delimiters', () => {
    const sql = 'SELECT 1\nGO\nSELECT 2\nGO\n';
    expect(getStatementAtCursor(sql, 0)).toBe('SELECT 1');
    expect(getStatementAtCursor(sql, 14)).toBe('SELECT 2');
  });

  it('handles cursor at end', () => {
    const sql = 'SELECT * FROM Orders';
    expect(getStatementAtCursor(sql, sql.length)).toBe('SELECT * FROM Orders');
  });
});

describe('generateSelectTop', () => {
  it('generates SELECT TOP with default 1000', () => {
    const result = generateSelectTop(table());
    expect(result).toContain('SELECT TOP 1000 *');
    expect(result).toContain('[dbo].[Orders]');
  });

  it('generates SELECT TOP with custom count', () => {
    const result = generateSelectTop(table(), 100);
    expect(result).toContain('SELECT TOP 100 *');
  });
});

describe('generateSelectCount', () => {
  it('generates COUNT query', () => {
    const result = generateSelectCount(table());
    expect(result).toContain('SELECT COUNT(*)');
    expect(result).toContain('[dbo].[Orders]');
  });
});

describe('generateInsertTemplate', () => {
  it('generates INSERT with columns', () => {
    const t = table('dbo', 'Users', [
      { name: 'Name', dataType: 'nvarchar' },
      { name: 'Age', dataType: 'int' },
    ]);
    const result = generateInsertTemplate(t);
    expect(result).toContain('INSERT INTO [dbo].[Users]');
    expect(result).toContain('[Name]');
    expect(result).toContain('[Age]');
  });

  it('skips identity columns', () => {
    const t = table('dbo', 'Users', [
      { name: 'Id', dataType: 'int', isIdentity: true },
      { name: 'Name', dataType: 'nvarchar' },
    ]);
    const result = generateInsertTemplate(t);
    expect(result).not.toContain('[Id]');
    expect(result).toContain('[Name]');
  });

  it('skips computed columns', () => {
    const t = table('dbo', 'Users', [
      { name: 'FullName', dataType: 'nvarchar', isComputed: true },
      { name: 'FirstName', dataType: 'nvarchar' },
    ]);
    const result = generateInsertTemplate(t);
    expect(result).not.toContain('[FullName]');
    expect(result).toContain('[FirstName]');
  });

  it('uses NULL for nullable columns', () => {
    const t = table('dbo', 'Users', [
      { name: 'MiddleName', dataType: 'int', isNullable: true },
    ]);
    const result = generateInsertTemplate(t);
    expect(result).toContain('NULL');
  });
});

describe('generateColumnList', () => {
  it('generates comma-separated column list', () => {
    const t = table('dbo', 'Users', [
      { name: 'Id', dataType: 'int' },
      { name: 'Name', dataType: 'nvarchar' },
    ]);
    expect(generateColumnList(t)).toBe('[Id], [Name]');
  });
});

describe('generateTableRef', () => {
  it('generates [schema].[table] reference for SQL Server', () => {
    expect(generateTableRef(table())).toBe('[dbo].[Orders]');
  });

  it('generates "schema"."table" reference for Oracle', () => {
    expect(generateTableRef(table(), 'oracle')).toBe('"dbo"."Orders"');
  });

  it('generates "schema"."table" reference for PostgreSQL', () => {
    expect(generateTableRef(table(), 'postgresql')).toBe('"dbo"."Orders"');
  });
});

// ── Oracle-specific tests ──

describe('Oracle SQL generation', () => {
  it('generateSelectTop uses FETCH FIRST for Oracle', () => {
    const result = generateSelectTop(table(), 1000, 'oracle');
    expect(result).toContain('FETCH');
    expect(result).toContain('1000 ROWS ONLY');
    expect(result).not.toContain('TOP');
    expect(result).toContain('"dbo"."Orders"');
  });

  it('generateSelectTop uses LIMIT for PostgreSQL', () => {
    const result = generateSelectTop(table(), 500, 'postgresql');
    expect(result).toContain('LIMIT 500');
    expect(result).not.toContain('TOP');
  });

  it('generateSelectCount uses double quotes for Oracle', () => {
    const result = generateSelectCount(table(), 'oracle');
    expect(result).toContain('"dbo"."Orders"');
    expect(result).not.toContain('[');
  });

  it('generateInsertTemplate uses SYSDATE for Oracle', () => {
    const t = table('dbo', 'Users', [
      { name: 'CreatedAt', dataType: 'timestamp' },
    ]);
    const result = generateInsertTemplate(t, 'oracle');
    expect(result).toContain('SYSDATE');
    expect(result).not.toContain('GETDATE');
  });

  it('generateInsertTemplate uses NOW() for PostgreSQL', () => {
    const t = table('dbo', 'Users', [
      { name: 'CreatedAt', dataType: 'date' },
    ]);
    const result = generateInsertTemplate(t, 'postgresql');
    expect(result).toContain('NOW()');
  });

  it('generateColumnList uses double quotes for Oracle', () => {
    const t = table('dbo', 'Users', [
      { name: 'Id', dataType: 'int' },
      { name: 'Name', dataType: 'varchar' },
    ]);
    expect(generateColumnList(t, 'oracle')).toBe('"Id", "Name"');
  });
});

describe('generateExec', () => {
  it('runs a procedure', () => {
    expect(generateExec('[dbo].[P]', 'sqlserver')).toBe('EXEC [dbo].[P];\n');
    expect(generateExec('"HR"."P"', 'oracle', 'PROCEDURE P AS')).toContain('BEGIN "HR"."P"; END;');
  });

  it('leaves room for the member of an Oracle package', () => {
    expect(generateExec('"HR"."K"', 'oracle', 'PACKAGE K AS')).toContain('BEGIN "HR"."K".; END;');
    expect(generateExec('"HR"."K"', 'oracle', 'CREATE OR REPLACE PACKAGE K AS')).toContain('BEGIN "HR"."K".; END;');
  });
});

describe('quoteName', () => {
  it('uses the quotes of the database', () => {
    expect(quoteName('Id', 'sqlserver')).toBe('[Id]');
    expect(quoteName('Id', 'oracle')).toBe('"Id"');
    expect(quoteName('Id', 'postgresql')).toBe('"Id"');
  });

  it('allows quotes in the name', () => {
    expect(quoteName('a]b', 'sqlserver')).toBe('[a]]b]');
    expect(quoteName('a"b', 'oracle')).toBe('"a""b"');
  });
});

describe('resultSetToInsert', () => {
  const resultSet = { columns: ['Id', 'Ok', 'N'], rows: [[1, true, "it's"]] } as unknown as QueryResultSet;

  it('uses the names and boolean values of the database', () => {
    expect(resultSetToInsert(resultSet, 'sqlserver')).toBe(`INSERT INTO [TableName] ([Id], [Ok], [N]) VALUES (1, 1, 'it''s');`);
    expect(resultSetToInsert(resultSet, 'oracle')).toBe(`INSERT INTO "TableName" ("Id", "Ok", "N") VALUES (1, 1, 'it''s');`);
    expect(resultSetToInsert(resultSet, 'postgresql')).toBe(`INSERT INTO "TableName" ("Id", "Ok", "N") VALUES (1, TRUE, 'it''s');`);
  });

  it('writes dates in a way every date column accepts', () => {
    const insert = (value: string, provider: string) =>
      resultSetToInsert({ columns: ['d'], rows: [[value]] } as unknown as QueryResultSet, provider).match(/VALUES \((.*)\);/)![1];
    expect(insert('2026-12-22T10:00:00.1234567', 'oracle')).toBe(`TIMESTAMP '2026-12-22 10:00:00.1234567'`);
    expect(insert('2026-12-22T10:00:00.0000000Z', 'oracle')).toBe(`TIMESTAMP '2026-12-22 10:00:00 +00:00'`);
    expect(insert('2026-12-22T10:00:00.5000000+01:00', 'oracle')).toBe(`TIMESTAMP '2026-12-22 10:00:00.5 +01:00'`);
    expect(insert('2026-12-22T10:00:00.0000000', 'sqlserver')).toBe(`'2026-12-22T10:00:00'`);
    expect(insert('2026-12-22T10:00:00.1233333', 'sqlserver')).toBe(`CAST('2026-12-22T10:00:00.1233333' AS datetime2)`);
    expect(insert('2026-12-22T10:00:00.5000000+01:00', 'sqlserver')).toBe(`'2026-12-22T10:00:00.5+01:00'`);
    expect(insert('2026-12-22', 'oracle')).toBe(`'2026-12-22'`);
  });

  it('writes binary values the way each database reads them', () => {
    const insert = (value: string, provider: string, binaryColumns?: number[]) =>
      resultSetToInsert({ columns: ['b'], rows: [[value]], binaryColumns } as unknown as QueryResultSet, provider);
    expect(insert('0x00FF', 'sqlserver', [0])).toContain('VALUES (0x00FF);');
    expect(insert('0x00FF', 'postgresql', [0])).toContain(`VALUES ('\\x00FF'::bytea);`);
    expect(insert('0x00FF', 'oracle', [0])).toContain(`VALUES (HEXTORAW('00FF'));`);
    expect(insert('0x', 'oracle', [0])).toContain('VALUES (EMPTY_BLOB());');
    // Text that only looks like a binary value stays text
    expect(insert('0x00FF', 'sqlserver')).toContain(`VALUES ('0x00FF');`);
  });

  it('says when a binary value is too large to be written', () => {
    const insert = (value: string, provider: string) =>
      resultSetToInsert({ columns: ['b'], rows: [[value]], binaryColumns: [0] } as unknown as QueryResultSet, provider);
    const script = insert('(binary, 9000 bytes)', 'sqlserver');
    expect(script).toMatch(/^-- 1 binary value is too large and was replaced by NULL\n/);
    expect(script).toContain('VALUES (NULL /* binary, 9000 bytes */);');
    // Oracle accepts at most 4000 characters in one text
    expect(insert('0x' + 'AB'.repeat(2000), 'oracle')).toContain('HEXTORAW');
    expect(insert('0x' + 'AB'.repeat(2001), 'oracle')).toContain('NULL /* binary, 2001 bytes */');
  });

  it('accepts values that are no strings', () => {
    const arrays = { columns: ['a'], rows: [[['x', 'y']]] } as unknown as QueryResultSet;
    expect(resultSetToInsert(arrays, 'postgresql')).toContain(`VALUES ('x,y')`);
  });
});

describe('generateRunJob', () => {
  it('starts a job by its name', () => {
    expect(generateRunJob('"HR"."NIGHTLY"', 'NIGHTLY', 'oracle')).toBe(`BEGIN DBMS_SCHEDULER.RUN_JOB('"HR"."NIGHTLY"'); END;\n/\n`);
    expect(generateRunJob('', 'Nightly', 'sqlserver')).toBe(`EXEC msdb.dbo.sp_start_job @job_name = 'Nightly';\n`);
  });

  it('allows quotes in the name', () => {
    expect(generateRunJob(`"HR"."Bob's"`, `Bob's`, 'oracle')).toContain(`('"HR"."Bob''s"')`);
    expect(generateRunJob('', `Bob's`, 'sqlserver')).toContain(`'Bob''s'`);
  });
});

describe('groupByDatabase', () => {
  it('leaves out objects of the server, which are listed on their own', () => {
    const table = { databaseName: 'A' }, job = { databaseName: undefined };
    expect([...groupByDatabase([table, job])]).toEqual([['A', [table]]]);
  });
});

describe('getStatementAtCursor for Oracle', () => {
  const text = 'SELECT 1 FROM dual;\nSELECT 2 FROM dual;\n/\nBEGIN\n  a;\n  b;\nEND;\n/\nSELECT 3 FROM dual;';
  const at = (marker: string) => getStatementAtCursor(text, text.indexOf(marker), 'oracle');

  it('keeps a PL/SQL block together', () => {
    expect(at('b;')).toBe('BEGIN\n  a;\n  b;\nEND;');
    expect(getStatementAtCursor('-- run\nBEGIN\n a;\n b;\nEND;', 12, 'oracle')).toContain('b;\nEND;');
  });

  it('splits other statements at semicolons', () => {
    expect(at('2 FROM')).toBe('SELECT 2 FROM dual;');
    expect(at('3 FROM')).toBe('SELECT 3 FROM dual;');
  });

  it('does not treat a division as a separator', () => {
    expect(getStatementAtCursor('SELECT 4 / 2 FROM dual', 3, 'oracle')).toBe('SELECT 4 / 2 FROM dual');
  });
});

describe('getStatementAtCursor finds the real end of a statement', () => {
  const at = (text: string, marker: string, provider = 'sqlserver') => getStatementAtCursor(text, text.indexOf(marker), provider);

  it('ignores semicolons in comments, texts and names', () => {
    const update = 'UPDATE K SET A = 1 -- old; new\nWHERE Id = 2;';
    expect(at(`${update}\nSELECT 2;`, 'UPDATE')).toBe(update);
    for (const sql of ["DELETE FROM K WHERE A = 'x; y''; z' AND Id = 1;", 'DELETE FROM [a;b]]c] WHERE Id = 1;', 'DELETE FROM K /* a; /* b; */ c; */ WHERE Id = 1;']) {
      expect(at(`${sql} SELECT 2;`, 'DELETE')).toBe(sql);
    }
  });

  it('runs only the statement when there is a GO as well', () => {
    const text = 'SELECT 1; DELETE FROM K;\nGO 5 -- again\nSELECT 2;\ngo\nSELECT 3';
    expect(at(text, '1;')).toBe('SELECT 1;');
    expect(at(text, 'K;')).toBe('DELETE FROM K;');
    expect(at(text, '2;')).toBe('SELECT 2;');
    expect(at(text, '3')).toBe('SELECT 3');
    expect(at("SELECT '\nGO\n'", 'SELECT')).toBe("SELECT '\nGO\n'");
  });

  it('keeps blocks and procedures together', () => {
    const block = 'IF 1 = 1 BEGIN SELECT CASE WHEN 1 = 1 THEN 1 END; SELECT 2; END; ELSE SELECT 3;';
    expect(at(`${block} SELECT 4;`, '2;')).toBe(block);
    const procedure = 'CREATE OR ALTER PROCEDURE p AS\nSELECT 1;\nSELECT 2;';
    expect(at(`${procedure}\nGO\nSELECT 3;`, '1;')).toBe(procedure);
    expect(at('BEGIN TRAN; DELETE FROM K; COMMIT;', 'DELETE')).toBe('DELETE FROM K;');
  });

  it('ends a block without a semicolon', () => {
    const block = 'IF 1 = 1\nBEGIN\n  SELECT 1;\nEND';
    expect(at(`${block}\nDELETE FROM b;`, '1;')).toBe(block);
    expect(at(`${block}\nDELETE FROM b;`, 'DELETE')).toBe('DELETE FROM b;');
    const loop = 'WHILE 1 = 1 BEGIN; UPDATE a SET b = 1; BREAK; END;';
    expect(at(loop, 'UPDATE')).toBe(loop);
    const attempt = 'BEGIN TRY SELECT 1; END TRY BEGIN CATCH ;THROW 50000, \'x\', 1; END CATCH';
    expect(at(`${attempt}\nDELETE FROM b;`, '1;')).toBe(attempt);
    expect(at(`${attempt}\nDELETE FROM b;`, 'DELETE')).toBe('DELETE FROM b;');
    const either = 'IF 1 = 1 BEGIN SELECT 1; END ELSE BEGIN SELECT 2; END';
    expect(at(`${either} SELECT 3;`, '1;')).toBe(either);
  });

  it('stays with the statement before until the next one begins', () => {
    const text = 'DELETE FROM a; -- tidy\n\n-- all of it\nDROP TABLE b;';
    expect(at(text, ' -- tidy')).toBe('DELETE FROM a;');
    expect(at(text, 'dy')).toBe('DELETE FROM a;');
    expect(at(text, '\n\n')).toBe('DELETE FROM a;');
    expect(at(text, '\n-- all')).toBe('DELETE FROM a;');
    expect(at(text, 'l of it')).toContain('DROP TABLE b;');
    expect(getStatementAtCursor('SELECT 1; SELECT 2;', 12)).toBe('SELECT 2;');
    expect(getStatementAtCursor('UPDATE a SET x = 1;\n    SELECT 2;', 20)).toBe('SELECT 2;');
  });

  it('knows the quotes of PostgreSQL and Oracle', () => {
    const fn = 'CREATE FUNCTION f() RETURNS int AS $x$ BEGIN; RETURN 1; END; $x$ LANGUAGE plpgsql;';
    expect(at(`${fn} SELECT 2;`, 'RETURN 1', 'postgresql')).toBe(fn);
    expect(at("SELECT E'it\\'s; x'; SELECT 2;", 'SELECT', 'postgresql')).toBe("SELECT E'it\\'s; x';");
    expect(at('BEGIN; DELETE FROM k; COMMIT;', 'DELETE', 'postgresql')).toBe('DELETE FROM k;');
    expect(at("SELECT q'[it's; x]' FROM dual; SELECT 2 FROM dual;", 'SELECT', 'oracle')).toBe("SELECT q'[it's; x]' FROM dual;");
  });

  it('takes the statement before when the cursor is behind the last one', () => {
    expect(getStatementAtCursor('SELECT 1;\n\n-- end\n', 14)).toBe('SELECT 1;');
    expect(getStatementAtCursor(' \n-- nothing', 3)).toBe('');
  });
});

describe('compareNumbers', () => {
  it('sorts numbers and texts together', () => {
    const values = [2, '0.33333333333333333333', null, 0.5, '-9007199254740993', -5, '9007199254740993', '9007199254740992'];
    expect([...values].sort(compareNumbers)).toEqual([null, '-9007199254740993', -5, '0.33333333333333333333', 0.5, 2, '9007199254740992', '9007199254740993']);
  });
});

describe('resultSetToInsert with long numbers', () => {
  it('does not put quotes around them', () => {
    const sql = resultSetToInsert({ columns: ['Id', 'Code'], rows: [['9007199254740993', '12']], totalRowsReturned: 1, truncated: false, longNumberColumns: [0] }, 'sqlserver');
    expect(sql).toContain("(9007199254740993, '12')");
  });
});
