import { describe, expect, it, vi } from 'vitest';
import { parseDbaFile } from '../api/dbaFile';
import { readAnthropicStream, readOpenAiStream } from '../../electron/aiStream';

vi.stubGlobal('window', {}); // the module looks for the API of Electron
const { parseConnectionString } = await import('../components/connect/ConnectionForm');

const file = (changes: object) => JSON.stringify({ version: 1, metadata: { databaseName: 'shop' }, result: { schema: { tables: [] } }, ...changes });

describe('parseDbaFile', () => {
  it('reads a file and fills in what older versions did not save', () => {
    const { metadata, result } = parseDbaFile(file({ metadata: { analyzerStatus: { schema: 'loaded', usage: 'loading' } } }));
    expect(result.schema?.views).toEqual([]);
    expect(result.failedDatabases).toEqual([]);
    expect(metadata.analyzerStatus).toMatchObject({ schema: 'loaded', usage: 'idle' });
  });

  it.each([
    ['no json', 'damaged'],
    ['[]', 'not a .dba file'],
    ['null', 'not a .dba file'],
    [file({ version: 2 }), 'newer version'],
    [file({ metadata: undefined }), 'damaged'],
    [file({ result: { schema: { tables: 5 } } }), 'schema.tables'],
    [file({ result: { qualityIssues: {} } }), 'qualityIssues'],
  ])('refuses %s', (content, message) => expect(() => parseDbaFile(content)).toThrow(message));
});

describe('parseConnectionString', () => {
  it.each(['TrustServerCertificate=true', 'Trust Server Certificate=True', 'trustservercertificate=yes'])('reads %s', (setting) =>
    expect(parseConnectionString(`Server=a;${setting}`).trustCertificate).toBe(true));
  it('trusts no certificate by itself', () => expect(parseConnectionString('Server=a').trustCertificate).toBe(false));
});

/** Cut into pieces of 7 bytes, because the network does not care about lines or characters. */
function stream(...events: unknown[]) {
  const bytes = new TextEncoder().encode(events.map((e) => `event: x\ndata: ${JSON.stringify(e)}\n\n`).join(''));
  return new ReadableStream<Uint8Array>({
    start(controller) {
      for (let i = 0; i < bytes.length; i += 7) controller.enqueue(bytes.slice(i, i + 7));
      controller.close();
    },
  });
}
const text = (value: string) => ({ type: 'content_block_delta', delta: { type: 'text_delta', text: value } });
const stop = (reason: string) => ({ type: 'message_delta', delta: { stop_reason: reason } });

describe('AI answers', () => {
  it('shows the text and leaves out thinking', async () => {
    let answer = '';
    await readAnthropicStream(stream({ type: 'content_block_delta', delta: { type: 'thinking_delta', thinking: 'hm' } }, text('Grüße '), text('✓'), stop('end_turn')), (t) => { answer += t; });
    expect(answer).toBe('Grüße ✓');
  });

  it.each([
    [stop('refusal'), 'declined'],
    [stop('max_tokens'), 'cut off'],
    [{ type: 'error', error: { message: 'Overloaded' } }, 'Overloaded'],
  ])('says why an answer is not complete: %j', async (event, message) => {
    await expect(readAnthropicStream(stream(text('a'), event), () => {})).rejects.toThrow(message);
  });

  it('reads the format of OpenAI', async () => {
    let answer = '';
    await readOpenAiStream(stream({ choices: [{ delta: { content: 'a' } }] }, { choices: [] }, { choices: [{ delta: { content: 'b' } }] }), (t) => { answer += t; });
    expect(answer).toBe('ab');
  });
});
