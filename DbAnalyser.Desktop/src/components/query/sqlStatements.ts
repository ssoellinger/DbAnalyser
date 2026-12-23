interface Token {
  /** In upper case. Texts and quoted names are left out, a separator between batches is "\n". */
  text: string;
  start: number;
  end: number;
}

interface Part {
  start: number;
  end: number;
  /** Up to here the cursor belongs to it: a comment behind the semicolon is still about this statement. */
  reach: number;
  hasCode: boolean;
}

const DOLLAR_QUOTE = /\$(?:[A-Za-z_]\w*)?\$/y;
const WORD = /[\p{L}_@#][\p{L}\p{N}_@#$]*/uy;
/** Alone on a line, these end a batch: GO for SQL Server, "/" for Oracle. */
const GO_LINE = /[ \t]*GO(?:[ \t]+\d+)?[ \t]*(?:--[^\n]*)?\r?(?=\n|$)/iy;
const REST_OF_LINE = /(?:[ \t]|\/\*[^\n]*?\*\/)*(?:--[^\n]*)?\r?(?=\n|$)/y;
const SLASH_LINE = /[ \t]*\/[ \t]*\r?(?=\n|$)/y;

function endOfQuote(text: string, start: number, close: string, backslash = false): number {
  for (let i = start + 1; i < text.length; i++) {
    if (backslash && text[i] === '\\') i++;
    else if (text[i] === close) {
      if (text[i + 1] !== close) return i + 1;
      i++; // doubled, so part of the text
    }
  }
  return text.length;
}

function endOfComment(text: string, start: number, nested: boolean): number {
  let open = 1;
  let i = start + 2;
  while (i < text.length && open > 0) {
    if (text.startsWith('*/', i)) { open--; i += 2; }
    else if (nested && text.startsWith('/*', i)) { open++; i += 2; }
    else i++;
  }
  return i;
}

/** Everything that counts as code, so that a semicolon in a text or comment is not taken for the end of a statement. */
function tokenize(text: string, provider: string): Token[] {
  const tokens: Token[] = [];
  const batchLine = provider === 'oracle' ? SLASH_LINE : provider === 'sqlserver' ? GO_LINE : null;
  let i = 0;
  while (i < text.length) {
    if (batchLine && (i === 0 || text[i - 1] === '\n')) {
      batchLine.lastIndex = i;
      const line = batchLine.exec(text);
      if (line) {
        tokens.push({ text: '\n', start: i, end: i + line[0].length });
        i += line[0].length;
        continue;
      }
    }
    const c = text[i];
    const start = i;
    if (/\s/.test(c)) { i++; continue; }
    if (text.startsWith('--', i)) {
      const end = text.indexOf('\n', i);
      i = end < 0 ? text.length : end;
      continue;
    }
    if (text.startsWith('/*', i)) { i = endOfComment(text, i, provider !== 'oracle'); continue; }

    if (c === '\'') i = endOfQuote(text, i, '\'');
    else if (c === '"') i = endOfQuote(text, i, '"');
    else if (c === '[' && provider === 'sqlserver') i = endOfQuote(text, i, ']');
    else if (c === '$' && provider === 'postgresql' && (DOLLAR_QUOTE.lastIndex = i, DOLLAR_QUOTE.test(text))) {
      const quote = text.slice(i, DOLLAR_QUOTE.lastIndex);
      const end = text.indexOf(quote, i + quote.length);
      i = end < 0 ? text.length : end + quote.length;
    } else {
      WORD.lastIndex = i;
      const word = WORD.exec(text)?.[0].toUpperCase();
      i += word?.length ?? 1;
      // E'it\'s' of PostgreSQL and q'[it's]' of Oracle
      if (text[i] === '\'' && provider === 'postgresql' && word === 'E') i = endOfQuote(text, i, '\'', true);
      else if (text[i] === '\'' && provider === 'oracle' && (word === 'Q' || word === 'NQ')) {
        const open = text[i + 1];
        const close = ({ '[': ']', '(': ')', '{': '}', '<': '>' } as Record<string, string>)[open] ?? open;
        const end = text.indexOf(`${close}'`, i + 2);
        i = end < 0 ? text.length : end + 2;
      } else {
        tokens.push({ text: word ?? c, start, end: i });
        continue;
      }
    }
    tokens.push({ text: '\'', start, end: i });
  }
  return tokens;
}

/** Whether the statement that starts here contains semicolons of its own up to the end of the batch. */
function isProgram(tokens: Token[], at: number, provider: string): boolean {
  const words = tokens.slice(at, at + 6).map((t) => t.text);
  if (provider === 'oracle') {
    if (words[0] === 'BEGIN' || words[0] === 'DECLARE' || (words[0] === '<' && words[1] === '<')) return true;
    if (words[0] === 'WITH' && (words[1] === 'FUNCTION' || words[1] === 'PROCEDURE')) return true;
    return words[0] === 'CREATE' && ['PROCEDURE', 'FUNCTION', 'PACKAGE', 'TRIGGER', 'TYPE']
      .includes(words.slice(1).find((w) => !['OR', 'REPLACE', 'EDITIONABLE', 'NONEDITIONABLE'].includes(w)) ?? '');
  }
  if (provider !== 'sqlserver' || (words[0] !== 'CREATE' && words[0] !== 'ALTER')) return false;
  return ['PROC', 'PROCEDURE', 'FUNCTION', 'TRIGGER'].includes(words.slice(1).find((w) => w !== 'OR' && w !== 'ALTER') ?? '');
}

function split(text: string, provider: string): Part[] {
  const tokens = tokenize(text, provider);
  const parts: Part[] = [];
  let start = 0;
  let first = 0; // token that the current part starts with
  let blocks: ('CASE' | 'BEGIN')[] = [];
  let program = isProgram(tokens, 0, provider);

  const endAt = (index: number, end: number, next: number) => {
    REST_OF_LINE.lastIndex = next;
    const reach = next + (REST_OF_LINE.exec(text)?.[0].length ?? 0);
    parts.push({ start, end, reach, hasCode: index > first });
    start = reach;
    first = index + 1;
    blocks = [];
    program = isProgram(tokens, first, provider);
  };

  tokens.forEach((token, i) => {
    const next = tokens[i + 1]?.text;
    if (token.text === '\n') endAt(i, token.start, token.end);
    else if (program) return;
    else if (token.text === 'CASE') blocks.push('CASE');
    else if (token.text === 'BEGIN') {
      // BEGIN TRANSACTION, and BEGIN alone in PostgreSQL, start a transaction and not a block
      const isBlock = provider === 'postgresql' ? next === 'ATOMIC'
        : !['TRAN', 'TRANSACTION', 'DISTRIBUTED', 'DIALOG', 'CONVERSATION'].includes(next ?? '');
      if (isBlock) blocks.push('BEGIN');
    } else if (token.text === 'END') {
      if (next === 'CONVERSATION') return;
      // T-SQL needs no semicolon after a block
      const closed = blocks.pop();
      if (closed === 'BEGIN' && blocks.length === 0 && provider === 'sqlserver'
        && !['ELSE', ';', 'TRY', 'CATCH'].includes(next ?? ';')) endAt(i, token.end, token.end);
    } else if (token.text === 'CATCH' && tokens[i - 1]?.text === 'END' && blocks.length === 0 && next !== ';') {
      endAt(i, token.end, token.end);
    } else if (token.text === ';' && blocks.length === 0 && next !== 'ELSE') endAt(i, token.end, token.end);
  });
  endAt(tokens.length, text.length, text.length);
  return parts;
}

/**
 * The statement at the cursor, which ends at a semicolon or at the end of the batch. Between two statements it is the one before.
 */
export function getStatementAtCursor(text: string, cursorPos: number, provider = 'sqlserver'): string {
  const parts = split(text, provider).filter((p) => p.hasCode);
  let index = parts.findIndex((p) => cursorPos <= p.reach);
  if (index < 0) index = parts.length - 1;
  else if (index > 0) {
    // The indentation of a line belongs to what is written on it
    const endOfLine = text.indexOf('\n', cursorPos);
    if (!text.slice(parts[index].start, endOfLine < 0 ? text.length : endOfLine).trim()) index--;
  }
  const part = parts[index];
  return part ? text.slice(part.start, part.end).trim() : '';
}
