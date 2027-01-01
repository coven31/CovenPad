import { afterEach, expect, it, vi } from 'vitest';
import { api, desktopFrame } from './apiClient';
import { usePreferences } from '../stores/preferences';

afterEach(() => {
  vi.unstubAllGlobals();
  usePreferences.setState({ language: 'ru' });
});

it('localizes a failed request from its stable error code without displaying server details', async () => {
  vi.stubGlobal('fetch', vi.fn(async () => Response.json({
    type: 'resume_mismatch', title: 'server detail', traceId: 'ref',
  }, { status: 409 })));
  await expect(api.post('/test')).rejects.toMatchObject({
    message: expect.stringContaining('Принятые данные отличаются'), code: 'resume_mismatch', correlationId: 'ref',
  });
  usePreferences.setState({ language: 'en' });
  await expect(api.post('/test')).rejects.toMatchObject({
    message: expect.stringContaining('The received data differs'), status: 409,
  });
});

it('distinguishes a cursor-only update from a missing or invalidated frame', async () => {
  const headers = { 'X-CovenPad-Width': '1920', 'X-CovenPad-Height': '1080', 'X-CovenPad-Monitor': 'main',
    'X-CovenPad-Frame-Id': 'one', 'X-CovenPad-Cursor-X': '53', 'X-CovenPad-Cursor-Y': '112' };
  const fetch = vi.fn().mockResolvedValueOnce(new Response(null, { status: 204 }))
    .mockResolvedValueOnce(new Response(null, { status: 204, headers: { 'X-CovenPad-Throttled': '1' } }))
    .mockResolvedValueOnce(new Response(null, { status: 204, headers }))
    .mockResolvedValueOnce(new Response(null, { status: 204, headers }));
  vi.stubGlobal('fetch', fetch);
  const signal = new AbortController().signal;
  expect(await desktopFrame(signal, 960, { since: 'one' })).toBeNull();
  expect(await desktopFrame(signal, 960, { since: 'one' })).toBe('throttled');
  expect(await desktopFrame(signal, 960, { since: 'different' })).toBeNull();
  expect(await desktopFrame(signal, 960, { since: 'one' })).toEqual({
    image: null, frameId: 'one', monitor: 'main', width: 1920, height: 1080, cursor: { x: 53, y: 112 }, stream: false,
  });
});

it('reports connection loss without exposing an internal exception', async () => {
  usePreferences.setState({ language: 'en' });
  vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new Error('raw exception')));
  await expect(api.get('/test')).rejects.toMatchObject({ code: 'network_error', message: 'PC unavailable. Check your connection.' });
});
