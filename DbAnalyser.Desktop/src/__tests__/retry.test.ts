import { describe, expect, it, vi } from 'vitest';
import { retryUntilReady } from '../api/retry';

describe('retryUntilReady', () => {
  it('asks again until the API answers', async () => {
    const ask = vi.fn()
      .mockRejectedValueOnce(new Error('refused'))
      .mockRejectedValueOnce(new Error('refused'))
      .mockResolvedValue(['sqlserver', 'postgresql', 'oracle']);
    const answer = await new Promise((resolve) => retryUntilReady(ask, resolve, 1));
    expect(answer).toEqual(['sqlserver', 'postgresql', 'oracle']);
    expect(ask).toHaveBeenCalledTimes(3);
  });

  it('stops asking when the page is left', async () => {
    const ask = vi.fn().mockRejectedValue(new Error('refused'));
    const onReady = vi.fn();
    const stop = retryUntilReady(ask, onReady, 1);
    stop();
    await new Promise((resolve) => setTimeout(resolve, 20));
    expect(ask).toHaveBeenCalledTimes(1);
    expect(onReady).not.toHaveBeenCalled();
  });
});
