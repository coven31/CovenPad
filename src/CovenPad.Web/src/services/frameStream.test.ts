import { afterEach, expect, it, vi } from 'vitest';
import { desktopFrames } from './apiClient';
import { readFrameStream, type StreamFrame } from './frameStream';

const since = '7c57f8f2-4c64-4367-a974-9d19066b0966';
const next = '96546088-90b3-478f-98bd-a799b0bcc09c';
const contentType = 'application/vnd.covenpad.frames';
const options = { since, monitor: 'B', fps: 60, quality: 45 } as const;

function packet(id: string, jpeg: number[] = [], x = 0, y = 0) {
  const data = new Uint8Array(52 + jpeg.length);
  const view = new DataView(data.buffer);
  view.setUint32(0, jpeg.length, true);
  view.setInt32(4, x, true);
  view.setInt32(8, y, true);
  data.set(new TextEncoder().encode(id), 16);
  data.set(jpeg, 52);
  return data;
}

function stream(...parts: Uint8Array[]) {
  return new Response(new ReadableStream({
    start(controller) {
      for (const part of parts) controller.enqueue(part);
      controller.close();
    },
  }), { headers: { 'Content-Type': contentType } });
}

afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

it('reads fragmented headers and JPEGs and orders cursor-only updates in a shared chunk', async () => {
  const jpeg = packet(next, [255, 216, 255, 217], 0, 410);
  const last = new Uint8Array([...jpeg.subarray(54), ...packet(next, [], -1, -1)]);
  const response = stream(packet(since), jpeg.subarray(0, 7), jpeg.subarray(7, 54), last);
  const received: StreamFrame[] = [];
  const renew = vi.fn();
  await readFrameStream(response, since, async frame => { received.push(frame); return true; }, renew);
  expect(renew).toHaveBeenCalledTimes(3);
  expect(received[0]).toEqual({ image: null, frameId: since, cursor: { x: 0, y: 0 } });
  expect(received[1]).toMatchObject({ frameId: next, cursor: { x: 0, y: 410 } });
  expect(received[1].image?.type).toBe('image/jpeg');
  expect(new Uint8Array(await received[1].image!.arrayBuffer())).toEqual(jpeg.subarray(52));
  expect(received[2]).toEqual({ image: null, frameId: next, cursor: null });
});

it('validates the stream type, length, ID and current image before dispatch', async () => {
  const oversized = packet(next);
  new DataView(oversized.buffer).setUint32(0, 0xffffffff, true);
  const receive = vi.fn(async () => true);
  for (const response of [
    new Response('unavailable'), stream(oversized), stream(packet(next)), stream(packet('invalid', [1])),
    stream(packet(next).slice(0, 51)), stream(packet(next, [1]).slice(0, 52)), stream(packet(next, [1, 2]).slice(0, 53)),
  ]) await expect(readFrameStream(response, since, receive, vi.fn())).rejects.toThrow();
  expect(receive).not.toHaveBeenCalled();
});

it('cancels the response immediately when a frame is declined and never dispatches the next one', async () => {
  const cancel = vi.fn();
  const response = new Response(new ReadableStream({
    start(controller) { controller.enqueue(new Uint8Array([...packet(since), ...packet(next, [1])])); },
    cancel,
  }), { headers: { 'Content-Type': contentType } });
  const fetch = vi.fn<typeof globalThis.fetch>().mockResolvedValue(response);
  vi.stubGlobal('fetch', fetch);
  const receive = vi.fn(async () => false);
  await desktopFrames(new AbortController().signal, 960, options, receive);
  expect(fetch.mock.calls[0][0]).toBe(`/api/v1/desktop/stream?monitor=B&maxEdge=960&quality=45&fps=60&since=${since}`);
  const init = fetch.mock.calls[0][1]!;
  expect(init).toMatchObject({ cache: 'no-store', credentials: 'same-origin' });
  expect(new Headers(init.headers).get('X-CovenPad-Desktop')).toBe('1');
  expect(receive).toHaveBeenCalledOnce();
  expect(cancel).toHaveBeenCalledOnce();
});

it('stops reading an accumulating backlog instead of replaying old images', async () => {
  const response = stream(packet(since), packet(next, [1]));
  const receive = vi.fn(async () => true);
  vi.spyOn(performance, 'now').mockReturnValueOnce(20).mockReturnValue(350);
  await expect(readFrameStream(response, since, receive, vi.fn())).rejects.toThrow('Slow frame stream');
  expect(receive).toHaveBeenCalledOnce();
});
