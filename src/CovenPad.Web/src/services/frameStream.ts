import type { DesktopPoint } from './apiClient';

export type StreamFrame = { frameId: string; cursor: DesktopPoint | null; image: Blob | null };
export type FrameHandler = (frame: StreamFrame) => Promise<boolean>;

/** Match DesktopFrameStream v1. A fetch chunk may contain part of a header or several frames. */
export async function readFrameStream(response: Response, since: string, receive: FrameHandler, renew: () => void) {
  if (!response.body || response.headers.get('Content-Type') !== 'application/vnd.covenpad.frames')
    throw new Error('Unsupported frame stream');
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let chunk = new Uint8Array();
  const read = async (size: number) => {
    const data = new Uint8Array(size);
    for (let offset = 0; offset < size;) {
      if (!chunk.length) {
        const next = await reader.read();
        if (next.done) {
          if (offset) throw new Error('Truncated frame');
          return null;
        }
        chunk = next.value;
      }
      const count = Math.min(chunk.length, size - offset);
      data.set(chunk.subarray(0, count), offset);
      chunk = chunk.subarray(count);
      offset += count;
    }
    return data;
  };
  let baseline = Infinity;
  try {
    for (;;) {
      const header = await read(52);
      if (!header) return;
      const view = new DataView(header.buffer);
      const length = view.getUint32(0, true);
      const x = view.getInt32(4, true), y = view.getInt32(8, true);
      const elapsed = view.getUint32(12, true);
      const frameId = decoder.decode(header.subarray(16));
      if (length > 16 * 1024 * 1024 || !/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/.test(frameId) ||
          (!length && since !== frameId)) throw new Error('Invalid frame header');
      const jpeg = length ? await read(length) : null;
      if (length && !jpeg) throw new Error('Missing JPEG');
      // Do not play a growing backlog of old frames if Wi-Fi or decoding falls behind.
      const lag = performance.now() - elapsed;
      baseline = Math.min(baseline, lag);
      if (lag - baseline > 300) throw new Error('Slow frame stream');
      renew();
      const image = jpeg && new Blob([jpeg], { type: 'image/jpeg' });
      if (!await receive({ image, frameId, cursor: x < 0 || y < 0 ? null : { x, y } })) return;
      since = frameId;
    }
  } finally { await reader.cancel().catch(() => {}); }
}
