import { describe, expect, it, vi } from 'vitest';
import { desktopFrame, desktopKeyboard, desktopPointer, type PointerCommand } from './apiClient';
import { desktopLayout, enqueueKeyboard, enqueuePointer, followCursor, frameInterval, type DesktopCommand } from './desktop';

describe('desktop layout', () => {
  const hd = { width: 1920, height: 1080 };

  it('fits a portrait iPhone, reserves a pad, and requests detail for the device pixel density', () => {
    const area = { width: 370, height: 605, portrait: true };
    const fit = desktopLayout(area, hd, 1, 3);
    expect(fit.width).toBe(370);
    expect(fit.height).toBeCloseTo(208.125);
    expect(fit.maxEdge).toBe(1110);
    const zoomed = desktopLayout(area, hd, 3, 3);
    expect(zoomed.viewWidth).toBe(area.width);
    expect(zoomed.viewHeight).toBeLessThan(area.height - 100);
    expect(zoomed.width / zoomed.height).toBeCloseTo(16 / 9);
    expect(zoomed.maxEdge).toBe(1920);
  });

  it('preserves portrait, landscape and ultrawide desktops when the phone turns', () => {
    const area = { width: 670, height: 375, portrait: false };
    for (const display of [hd, { width: 1440, height: 2560 }, { width: 3440, height: 1440 }]) {
      const fit = desktopLayout(area, display, 1, 2);
      expect(fit.width).toBeCloseTo(fit.viewWidth);
      expect(fit.height).toBeCloseTo(fit.viewHeight);
      expect(fit.width / fit.height).toBeCloseTo(display.width / display.height);
      expect(Math.max(fit.width / area.width, fit.height / area.height)).toBeCloseTo(1);
    }
  });

  it('keeps the cursor in view, holds still near the centre, and stops at image edges', () => {
    expect(followCursor(600, 1200, 400)).toBe(400);
    expect(followCursor(625, 1200, 400, 400)).toBe(400);
    expect(followCursor(1199, 1200, 400, 400)).toBe(800);
    expect(followCursor(0, 1200, 400, 400)).toBe(0);
    expect(followCursor(199, 200, 400)).toBe(0);
  });
});

it('slows down only after a sustained run of unchanged images', () => {
  expect(frameInterval(10, 0)).toBe(100);
  expect(frameInterval(10, 10)).toBe(250);
  expect(frameInterval(10, 20)).toBe(600);
  expect(frameInterval(3, 5)).toBeGreaterThanOrEqual(1000 / 3);
  expect(frameInterval(30, 29)).toBeCloseTo(33.333);
  expect(frameInterval(60, 59)).toBeCloseTo(16.667);
  expect(frameInterval(60, 60)).toBe(250);
  expect(frameInterval(60, 66)).toBe(600);
});

it('merges only adjacent text on the same display and preserves focus and key order', () => {
  const queue: DesktopCommand[] = [];
  const click = { action: 'left', dx: 0, dy: 0, monitor: 'A' } as const;
  const type = (text: string, monitor = 'A') => enqueueKeyboard(queue, { text, monitor });
  enqueuePointer(queue, click);
  type('Привет');
  type('!');
  enqueueKeyboard(queue, { key: 'Tab', monitor: 'A' });
  type('next');
  type('x'.repeat(256));
  type('side', 'B');
  expect(enqueueKeyboard(queue, { key: 'Enter', monitor: 'B' })).toBe(false);
  expect(queue).toEqual([click, { text: 'Привет!', monitor: 'A' }, { key: 'Tab', monitor: 'A' },
    { text: 'next', monitor: 'A' }, { text: 'x'.repeat(256), monitor: 'A' }, { text: 'side', monitor: 'B' }]);
});

it('sends keyboard input only in the body of a private desktop request', async () => {
  const mock = vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(new Response(null, { status: 204 }));
  try {
    const command = { monitor: 'B', text: 'Русский English 🌍' };
    await desktopKeyboard(command, new AbortController().signal);
    const [url, options] = mock.mock.calls[0];
    expect(url).toBe('/api/v1/desktop/keyboard');
    expect(options).toMatchObject({ method: 'POST', credentials: 'same-origin' });
    expect((options?.headers as Headers).get('X-CovenPad-Desktop')).toBe('1');
    expect(options?.keepalive).toBeFalsy();
    expect(JSON.parse(String(options?.body))).toEqual(command);
  } finally { mock.mockRestore(); }
});

it('always queues a release, coalesces wheel deltas and separates different drags', () => {
  const queue: PointerCommand[] = [];
  enqueuePointer(queue, { action: 'wheel', wheel: -120, dx: 0, dy: 0 });
  enqueuePointer(queue, { action: 'wheel', wheel: -240, dx: 0, dy: 0 });
  expect(queue[0].wheel).toBe(-360);
  enqueuePointer(queue, { action: 'move', dx: 2, dy: 0, dragId: 'a' });
  enqueuePointer(queue, { action: 'move', dx: 2, dy: 0, dragId: 'b' });
  expect(queue).toHaveLength(3);
  for (let i = 0; i < 10; i++) enqueuePointer(queue, { action: 'left', dx: 0, dy: 0 });
  expect(enqueuePointer(queue, { action: 'up', dx: 0, dy: 0, dragId: 'b' })).toBe(true);
  expect(queue.at(-1)?.action).toBe('up');
});

it('accepts a metadata-only response only for a matching frame ID', async () => {
  const signal = new AbortController().signal;
  const mock = vi.spyOn(globalThis, 'fetch').mockImplementation(async () => new Response(null, { status: 204, headers: {
    'X-CovenPad-Frame-Id': 'one', 'X-CovenPad-Width': '800', 'X-CovenPad-Height': '600',
    'X-CovenPad-Cursor-X': '5', 'X-CovenPad-Cursor-Y': '4', 'X-CovenPad-Monitor': 'B',
  } }));
  try {
    expect(await desktopFrame(signal, 800, { since: 'other' })).toBeNull();
    expect(await desktopFrame(signal, 800, { since: 'one', monitor: 'B', quality: 45 }))
      .toMatchObject({ image: null, monitor: 'B', cursor: { x: 5, y: 4 } });
  } finally { mock.mockRestore(); }
});

it('preserves click ordering and never mixes relative and direct moves', () => {
  const queue: PointerCommand[] = [];
  enqueuePointer(queue, { x: .1, y: .2, action: 'move' });
  enqueuePointer(queue, { x: .8, y: .3, action: 'move' });
  enqueuePointer(queue, { dx: 17, dy: 5, action: 'move' });
  enqueuePointer(queue, { dx: -5, dy: -2, action: 'move' });
  enqueuePointer(queue, { dx: 0, dy: 0, action: 'left' });
  enqueuePointer(queue, { dx: 8, dy: 1, action: 'move' });
  expect(queue).toEqual([
    { x: .8, y: .3, action: 'move' },
    { dx: 12, dy: 3, action: 'move' },
    { dx: 0, dy: 0, action: 'left' },
    { dx: 8, dy: 1, action: 'move' },
  ]);
});

it('reads physical monitor metadata and sends touchpad deltas without absolute coordinates', async () => {
  const mock = vi.spyOn(globalThis, 'fetch')
    .mockResolvedValueOnce(new Response('jpg', { headers: {
      'X-CovenPad-Width': '3840', 'X-CovenPad-Height': '2160',
      'X-CovenPad-Cursor-X': '2879', 'X-CovenPad-Cursor-Y': '0',
    } }))
    .mockResolvedValueOnce(new Response(null, { status: 204 }));
  try {
    const signal = new AbortController().signal;
    const result = await desktopFrame(signal, 1110);
    expect(result).toMatchObject({ width: 3840, height: 2160, cursor: { x: 2879, y: 0 } });
    expect(mock.mock.calls[0][0]).toBe('/api/v1/desktop/frame?maxEdge=1110');
    const move = { action: 'move', dx: 77, dy: -53 } as const;
    await desktopPointer(move, signal);
    const [url, init] = mock.mock.calls[1];
    expect(url).toBe('/api/v1/desktop/pointer');
    expect((init?.headers as Headers).get('X-CovenPad-Desktop')).toBe('1');
    expect(JSON.parse(String(init?.body))).toEqual(move);
  } finally { mock.mockRestore(); }
});
