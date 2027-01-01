import { create } from 'zustand';
import * as signalR from '@microsoft/signalr';
import type { AudioSnapshot, ConnectionStatus, MediaSnapshot } from '../types/api';
import { api } from '../services/apiClient';
import { refreshQueue } from '../services/refreshQueue';
import { useAuthStore } from './authStore';
import { useMediaStore } from './mediaStore';
import { useAudioStore } from './audioStore';
import { useTextStore } from './textStore';

interface ConnectionState {
  status: ConnectionStatus;
  revision: number;
  connection: signalR.HubConnection | null;
  setStatus: (s: ConnectionStatus) => void;
  connect: () => Promise<void>;
  disconnect: () => Promise<void>;
}

const reconnectDelays = [0, 1000, 2000, 5000, 10000, 30000];
let connectPromise: Promise<void> | null = null;

/** Full synchronization is used after connect/reconnect only. */
async function syncState() {
  const { currentDevice, permissions } = useAuthStore.getState();
  if (!currentDevice) return;
  try {
    const state = await api.get<{ revision: number; media: MediaSnapshot | null; audio: AudioSnapshot | null }>('/state');
    const auth = useAuthStore.getState();
    if (auth.status !== 'authenticated' || auth.currentDevice?.deviceId !== currentDevice.deviceId) return;
    useConnectionStore.setState({ revision: state.revision });
    useMediaStore.getState().setSnapshot(auth.permissions.includes('MediaRead') ? state.media : null);
    useAudioStore.getState().setSnapshot(auth.permissions.includes('AudioRead') ? state.audio : null);
    await Promise.allSettled([
      permissions.includes('MediaRead') && useMediaStore.getState().fetchSessions(),
      permissions.includes('AudioRead') && useAudioStore.getState().fetchSessions(),
      permissions.some(p => p === 'TextSend' || p === 'TextReceive') && useTextStore.getState().fetchMessages(),
    ]);
  } catch { /* not authenticated or network error */ }
}

function onPush(permission: string, fetch: () => Promise<void>) {
  return refreshQueue(async () => {
    const auth = useAuthStore.getState();
    if (!document.hidden && auth.status === 'authenticated' && auth.permissions.includes(permission)) await fetch();
  });
}

const pushes = {
  MediaChanged: onPush('MediaRead', () => useMediaStore.getState().fetchSnapshot()),
  MediaSessionsChanged: onPush('MediaRead', () => useMediaStore.getState().fetchSessions()),
  AudioChanged: onPush('AudioRead', () => useAudioStore.getState().fetchSnapshot()),
  AudioSessionsChanged: onPush('AudioRead', () => useAudioStore.getState().fetchSessions()),
};

/** Collapse timeline and audio bursts. Permission and revocation events stay immediate. */
function syncEvent(type: string) {
  if (Object.hasOwn(pushes, type)) {
    pushes[type as keyof typeof pushes].schedule();
    return;
  }
  switch (type) {
    case 'TextRemoved':
    case 'TextReceived': {
      const { permissions, status } = useAuthStore.getState();
      if (status === 'authenticated' && permissions.some(p => p === 'TextSend' || p === 'TextReceive'))
        void useTextStore.getState().fetchMessages();
      break;
    }
    case 'PermissionsChanged':
      void useAuthStore.getState().checkSession({ permissionsChanged: true }); break;
    // useTransferHistory handles transfer notifications without a full resync.
    default: break;
  }
}

export const useConnectionStore = create<ConnectionState>((set, get) => ({
  status: 'disconnected',
  revision: 0,
  connection: null,
  setStatus: (status) => set({ status }),
  connect: () => {
    if (useAuthStore.getState().status !== 'authenticated') return Promise.resolve();
    if (get().connection) return Promise.resolve();
    if (connectPromise) return connectPromise;

    set({ status: 'connecting' });
    connectPromise = (async () => {
      const deviceId = useAuthStore.getState().currentDevice?.deviceId;
      const conn = new signalR.HubConnectionBuilder()
        .withUrl('/hubs/state')
        .withAutomaticReconnect(reconnectDelays)
        .build();
      const revoke = () => {
        const auth = useAuthStore.getState();
        if (deviceId && auth.currentDevice?.deviceId === deviceId) auth.accessRevoked();
      };
      conn.on('state', (evt: { revision: number; type: string }) => {
        if (useAuthStore.getState().currentDevice?.deviceId !== deviceId) return;
        if (evt.type === 'ConnectionTerminated') { revoke(); return; }
        useConnectionStore.setState({ revision: evt.revision });
        void syncEvent(evt.type);
      });
      conn.on('terminate', revoke);
      conn.onclose(() => set({ status: 'disconnected', connection: null }));
      conn.onreconnecting(() => set({ status: 'connecting' }));
      conn.onreconnected(() => {
        set({ status: 'connected' });
        void useAuthStore.getState().checkSession().then(ok => { if (ok) void syncState(); });
      });
      await conn.start();
      if (useAuthStore.getState().status !== 'authenticated' || useAuthStore.getState().currentDevice?.deviceId !== deviceId) {
        await conn.stop();
        set({ status: 'disconnected', connection: null });
        return;
      }
      set({ connection: conn, status: 'connected' });
      await syncState();
    })()
      .catch(() => set({ status: 'disconnected', connection: null }))
      .finally(() => { connectPromise = null; });
    return connectPromise;
  },
  disconnect: async () => {
    if (connectPromise) await connectPromise;
    const conn = get().connection;
    if (conn) await conn.stop();
    set({ connection: null, status: 'disconnected', revision: 0 });
  },
}));

useAuthStore.subscribe((auth, previous) => {
  const changedDevice = auth.currentDevice?.deviceId !== previous.currentDevice?.deviceId;
  if (changedDevice || auth.status !== 'authenticated')
    Object.values(pushes).forEach(push => push.cancel());
  if (previous.permissions.includes('MediaRead') && !auth.permissions.includes('MediaRead')) useMediaStore.getState().reset();
  if (previous.permissions.includes('AudioRead') && !auth.permissions.includes('AudioRead')) useAudioStore.getState().reset();
  if (['TextSend', 'TextReceive'].some(p => previous.permissions.includes(p) && !auth.permissions.includes(p)))
    useTextStore.getState().clear();
  if (previous.status === 'authenticated' && (changedDevice || auth.status !== 'authenticated')) {
    // A pairing completed in another tab can replace the cookie while this page sleeps.
    const { disconnect, connect } = useConnectionStore.getState();
    void disconnect().then(() => { if (changedDevice && auth.status === 'authenticated') void connect(); });
  }
});

if (typeof document !== 'undefined') {
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState !== 'visible' || useAuthStore.getState().status !== 'authenticated') return;
    if (!useConnectionStore.getState().connection) void useConnectionStore.getState().connect();
    else void syncState();
  });
}
