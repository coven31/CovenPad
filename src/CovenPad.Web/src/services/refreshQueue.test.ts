import { afterEach, expect, it, vi } from 'vitest';
import { refreshQueue } from './refreshQueue';

afterEach(() => vi.useRealTimers());

it('combines a burst and makes exactly one follow-up during a slow request', async () => {
  vi.useFakeTimers();
  let finish!: () => void;
  const request = vi.fn().mockReturnValueOnce(new Promise<void>(resolve => { finish = resolve; })).mockResolvedValue(undefined);
  const queue = refreshQueue(request);
  for (let i = 0; i < 30; i++) queue.schedule();
  await vi.advanceTimersByTimeAsync(150);
  for (let i = 0; i < 30; i++) queue.schedule();
  await vi.advanceTimersByTimeAsync(500);
  expect(request).toHaveBeenCalledTimes(1);
  finish();
  await vi.advanceTimersByTimeAsync(151);
  expect(request).toHaveBeenCalledTimes(2);
});

it('drops scheduled requests when a session ends', async () => {
  vi.useFakeTimers();
  const load = vi.fn();
  const queue = refreshQueue(load);
  queue.schedule();
  queue.cancel();
  await vi.runAllTimersAsync();
  expect(load).not.toHaveBeenCalled();
});
