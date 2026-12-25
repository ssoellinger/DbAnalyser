/** The window is often there before the API is, so ask until it answers. Returns a function that stops asking. */
export function retryUntilReady<T>(ask: () => Promise<T>, onReady: (answer: T) => void, delayMs = 500): () => void {
  let isStopped = false;
  let timer: ReturnType<typeof setTimeout> | undefined;

  const tryOnce = () => {
    ask().then(
      (answer) => { if (!isStopped) onReady(answer); },
      () => { if (!isStopped) timer = setTimeout(tryOnce, delayMs); },
    );
  };
  tryOnce();

  return () => {
    isStopped = true;
    clearTimeout(timer);
  };
}
