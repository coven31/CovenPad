import { create } from 'zustand';
import { api, ApiError, setUnauthorizedHandler } from '../services/apiClient';
import { useMediaStore } from './mediaStore';
import { useAudioStore } from './audioStore';
import { useTextStore } from './textStore';
import { text } from './preferences';

export type AuthStatus =
  | 'initializing'
  | 'configuration-required'
  | 'pairing-required'
  | 'waiting-for-approval'
  | 'authenticated'
  | 'session-expired'
  | 'revoked'
  | 'connection-error';

export interface CurrentDevice {
  deviceId: string;
  displayName: string;
  clientPlatform?: string | null;
  installationShortId?: string;
}

interface MeResponse {
  deviceId: string;
  displayName: string;
  clientPlatform?: string | null;
  installationShortId?: string;
  permissions: string[];
  serverVersion: string;
}

interface AuthState {
  status: AuthStatus;
  currentDevice: CurrentDevice | null;
  permissions: string[];
  lastError: string | null;
  serverVersion: string | null;
  initialized: boolean;
  checkSession: (options?: { permissionsChanged: boolean }) => Promise<boolean>;
  setAuthenticated: (device: CurrentDevice, permissions: string[]) => void;
  sessionExpired: () => void;
  accessRevoked: () => void;
  connectionError: (message: string) => void;
  logout: () => Promise<void>;
  clearPrivate: () => void;
}

let sessionCheck: Promise<boolean> | null = null;
let sessionVersion = 0;
let permissionRevision = 0;
let logoutChannel: BroadcastChannel | undefined;

async function readSession(version: number) {
  // Two Windows toggles can arrive while /me is in flight. Discard the superseded
  // response before it can restore a revoked permission or hide a new grant.
  for (;;) {
    const revision = permissionRevision;
    const me = await api.get<MeResponse>('/me');
    if (revision === permissionRevision || version !== sessionVersion) return me;
  }
}

function forgetPairing(deviceId: string) {
  const auth = useAuthStore.getState();
  if (auth.currentDevice?.deviceId !== deviceId) return;
  sessionVersion++;
  auth.clearPrivate();
  useAuthStore.setState({
    status: 'pairing-required', currentDevice: null, permissions: [], lastError: null, serverVersion: null,
  });
}

// A logout removes the shared cookie, but other tabs may still have an open
// SignalR connection, a draft or files in memory. Broadcast only the device ID.
export function listenForLogout() {
  let channel: BroadcastChannel;
  try { channel = new BroadcastChannel('covenpad.logout'); }
  catch { return; } // If disabled, the normal session check still runs on return.
  logoutChannel = channel;
  channel.onmessage = ({ data }) => { if (typeof data === 'string') forgetPairing(data); };
  return () => {
    if (logoutChannel === channel) logoutChannel = undefined;
    channel.close();
  };
}

export const useAuthStore = create<AuthState>((set, get) => ({
  status: 'initializing',
  currentDevice: null,
  permissions: [],
  lastError: null,
  serverVersion: null,
  initialized: false,

  checkSession: options => {
    if (options?.permissionsChanged) permissionRevision++;
    if (sessionCheck) return sessionCheck;
    const version = sessionVersion;
    const hadDevice = get().currentDevice !== null;
    sessionCheck = readSession(version).then(me => {
      if (version !== sessionVersion) return false;
      if (hadDevice && me.deviceId !== get().currentDevice?.deviceId) get().clearPrivate();
      set({
        status: 'authenticated',
        currentDevice: {
          deviceId: me.deviceId,
          displayName: me.displayName,
          clientPlatform: me.clientPlatform,
          installationShortId: me.installationShortId,
        },
        permissions: me.permissions,
        lastError: null,
        serverVersion: me.serverVersion,
        initialized: true,
      });
      return true;
    }).catch(err => {
      if (version !== sessionVersion) return false;
      if (err instanceof ApiError) {
        if (err.status === 401) {
          // No valid session: distinguish first-time (pairing) from expired.
          get().clearPrivate();
          set({
            status: hadDevice ? 'session-expired' : 'pairing-required',
            currentDevice: null,
            permissions: [],
            lastError: err.message,
            initialized: true,
          });
        } else if (err.status === 403) {
          get().clearPrivate();
          set({ status: 'revoked', currentDevice: null, permissions: [], lastError: err.message, initialized: true });
        } else {
          set({ status: 'connection-error', lastError: err.message, initialized: true });
        }
      } else {
        set({ status: 'connection-error', lastError: text('Неизвестная ошибка', 'Unknown error'), initialized: true });
      }
      return false;
    }).finally(() => { sessionCheck = null; });
    return sessionCheck;
  },

  setAuthenticated: (currentDevice, permissions) =>
    set({ status: 'authenticated', currentDevice, permissions, lastError: null, initialized: true }),

  sessionExpired: () => {
    // Invoked globally by apiClient on any 401 during normal operation.
    if (get().status === 'authenticated') {
      sessionVersion++;
      set({ status: 'session-expired', currentDevice: null, permissions: [], lastError: text('Сессия истекла', 'Session expired') });
      get().clearPrivate();
    }
  },

  accessRevoked: () => {
    sessionVersion++;
    set({ status: 'revoked', currentDevice: null, permissions: [], lastError: text('Доступ отозван на компьютере', 'Access revoked on the PC') });
    get().clearPrivate();
  },

  connectionError: (message) => set({ status: 'connection-error', lastError: message }),

  logout: async () => {
    const id = get().currentDevice?.deviceId;
    if (!id) return;
    sessionVersion++;
    await api.post('/logout');
    forgetPairing(id);
    logoutChannel?.postMessage(id);
  },

  clearPrivate: () => {
    useMediaStore.getState().reset();
    useAudioStore.getState().reset();
    useTextStore.getState().clear();
  },
}));

// Register the global 401 handler so any API call transitions the auth state.
setUnauthorizedHandler(() => useAuthStore.getState().sessionExpired());
