/** Sends the text of an answer in Anthropic's stream format to onText. Throws when the answer is not complete. */
export async function readAnthropicStream(body: ReadableStream<Uint8Array>, onText: (text: string) => void) {
  let stopReason: string | undefined;
  await readEvents(body, (event) => {
    if (event.type === 'content_block_delta' && event.delta?.type === 'text_delta') onText(event.delta.text);
    else if (event.type === 'message_delta' && event.delta?.stop_reason) stopReason = event.delta.stop_reason;
    else if (event.type === 'error') throw new Error(event.error?.message ?? 'The AI provider reported an error.');
  });
  if (stopReason === 'refusal') throw new Error('The model declined to answer this request.');
  if (stopReason === 'max_tokens') throw new Error('The answer is cut off, because it reached the maximum length.');
}

/** The same for the format of OpenAI, which Ollama and LM Studio use too. */
export async function readOpenAiStream(body: ReadableStream<Uint8Array>, onText: (text: string) => void) {
  await readEvents(body, (event) => {
    if (event.error) throw new Error(event.error.message ?? String(event.error));
    const content = event.choices?.[0]?.delta?.content;
    if (content) onText(content);
  });
}

async function readEvents(body: ReadableStream<Uint8Array>, onEvent: (event: any) => void) {
  const reader = body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';
  for (;;) {
    const { done, value } = await reader.read();
    buffer += done ? '\n' : decoder.decode(value, { stream: true });
    const lines = buffer.split('\n');
    buffer = lines.pop() ?? '';
    for (const line of lines) {
      const json = line.startsWith('data:') ? line.slice(5).trim() : '';
      if (!json || json === '[DONE]') continue;
      let event;
      try { event = JSON.parse(json); } catch { continue; }
      onEvent(event);
    }
    if (done) return;
  }
}
