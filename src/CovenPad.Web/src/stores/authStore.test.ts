import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api } from '../services/apiClient';
import { listenForLogout, useAuthStore } from './authStore';
import { useTextStore } from './textStore';

const me = { deviceId: 'phone', displayName: 'Phone', permissions: ['FileSend'], serverVersion: 'test' };

beforeEach(() => useAuthStore.setState(useAuthStore.getInitialState()));
afterEach(() => { vi.restoreAllMocks(); vi.unstubAllGlobals(); });

it('shares overlapping session checks and restores a paired browser', async () => {
  const fetchMe = vi.spyOn(api, 'get').mockResolvedValue(me);
  const { checkSession } = useAuthStore.getState();
  expect(await Promise.all([checkSession(), checkSession()])).toEqual([true, true]);
  expect(fetchMe).toHaveBeenCalledTimes(1);
  expect(useAuthStore.getState().currentDevice?.deviceId).toBe('phone');
});

it('refreshes overlapping Windows permission changes without applying a superseded keyboard grant', async () => {
  const { checkSession, setAuthenticated } = useAuthStore.getState();
  setAuthenticated(me, me.permissions);
  const fetchMe = vi.spyOn(api, 'get')
    .mockResolvedValueOnce({ ...me, permissions: ['DesktopControl', 'DesktopKeyboard'] })
    .mockResolvedValueOnce({ ...me, permissions: ['DesktopControl'] });
  const changes: string[][] = [];
  const unsubscribe = useAuthStore.subscribe(state => changes.push(state.permissions));
  try {
    const current = checkSession();
    const changed = () => checkSession({ permissionsChanged: true });
    expect(await Promise.all([current, changed(), changed()])).toEqual([true, true, true]);
    expect(fetchMe).toHaveBeenCalledTimes(2);
    expect(changes).toEqual([['DesktopControl']]);
  } finally { unsubscribe(); }
});

it('reconnects after a network error without forgetting the paired device', async () => {
  useAuthStore.getState().setAuthenticated(me, me.permissions);
  vi.spyOn(api, 'get').mockRejectedValueOnce(new Error('offline')).mockResolvedValueOnce(me);
  expect(await useAuthStore.getState().checkSession()).toBe(false);
  expect(useAuthStore.getState().status).toBe('connection-error');
  expect(useAuthStore.getState().currentDevice?.deviceId).toBe('phone');
  expect(await useAuthStore.getState().checkSession()).toBe(true);
  expect(useAuthStore.getState().status).toBe('authenticated');
});

it('does not report logout as successful when the server could not delete the cookie', async () => {
  useAuthStore.getState().setAuthenticated(me, me.permissions);
  vi.spyOn(api, 'post').mockRejectedValue(new Error('offline'));
  await expect(useAuthStore.getState().logout()).rejects.toThrow('offline');
  expect(useAuthStore.getState().currentDevice?.deviceId).toBe('phone');
});

it('discards late checks on a matching logout while ignoring other device IDs', async () => {
  const channel: { onmessage?: (event: { data: string }) => void; close: () => void } = { close: vi.fn() };
  vi.stubGlobal('BroadcastChannel', class { constructor() { return channel; } });
  const close = listenForLogout();
  try {
    useAuthStore.getState().setAuthenticated(me, me.permissions);
    vi.spyOn(api, 'get').mockResolvedValue(me);
    const pending = useAuthStore.getState().checkSession();
    channel.onmessage?.({ data: 'other' });
    expect(useAuthStore.getState().status).toBe('authenticated');
    channel.onmessage?.({ data: me.deviceId });
    expect(await pending).toBe(false);
    expect(useAuthStore.getState().status).toBe('pairing-required');
    expect(useAuthStore.getState().currentDevice).toBeNull();
    expect(useAuthStore.getState().permissions).toEqual([]);
  } finally { close?.(); }
  expect(channel.close).toHaveBeenCalledOnce();
});

it('keeps an explicit revocation even when an earlier session check finishes late', async () => {
  useAuthStore.getState().setAuthenticated(me, me.permissions);
  vi.spyOn(api, 'get').mockResolvedValue(me);
  const pending = useAuthStore.getState().checkSession();
  useAuthStore.getState().accessRevoked();
  expect(await pending).toBe(false);
  expect(useAuthStore.getState().status).toBe('revoked');
  expect(useAuthStore.getState().currentDevice).toBeNull();
  expect(useAuthStore.getState().permissions).toEqual([]);
});

it('does not restore private state after access has been revoked', async () => {
  useAuthStore.getState().setAuthenticated(me, me.permissions);
  let resolve!: (response: Response) => void;
  const pending = new Promise<Response>(done => { resolve = done; });
  vi.stubGlobal('fetch', vi.fn().mockReturnValueOnce(pending)
    .mockResolvedValueOnce(new Response('{}', { status: 401 })));
  const loading = useTextStore.getState().fetchMessages();
  await useAuthStore.getState().checkSession();
  resolve(Response.json([{ content: 'from an old session' }]));
  await loading;
  expect(useAuthStore.getState().currentDevice).toBeNull();
  expect(useAuthStore.getState().permissions).toEqual([]);
  expect(useTextStore.getState().messages).toEqual([]);
});
