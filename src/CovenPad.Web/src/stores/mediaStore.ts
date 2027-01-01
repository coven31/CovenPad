import { create } from 'zustand';
import type { MediaSnapshot } from '../types/api';
import { api, ApiError } from '../services/apiClient';

interface MediaState {
  snapshot: MediaSnapshot | null;
  snapshotReceivedAt: number | null;
  sessions: MediaSnapshot[];
  loading: boolean;
  reset: () => void;
  setSnapshot: (s: MediaSnapshot | null) => void;
  fetchSnapshot: () => Promise<void>;
  fetchSessions: () => Promise<void>;
  play: () => Promise<void>;
  pause: () => Promise<void>;
  toggle: () => Promise<void>;
  next: () => Promise<void>;
  previous: () => Promise<void>;
  seek: (positionMs: number) => Promise<void>;
}

let snapshotRequest = 0;
let sessionsRequest = 0;

export const useMediaStore = create<MediaState>((set, get) => ({
  snapshot: null,
  snapshotReceivedAt: null,
  sessions: [],
  loading: false,
  reset: () => {
    snapshotRequest++;
    sessionsRequest++;
    set({ snapshot: null, snapshotReceivedAt: null, sessions: [], loading: false });
  },
  setSnapshot: (snapshot) => set({
    snapshot,
    snapshotReceivedAt: snapshot ? Date.now() : null,
  }),
  fetchSnapshot: async () => {
    const request = ++snapshotRequest;
    set({ loading: true });
    try {
      const snapshot = await api.get<MediaSnapshot | null>('/media');
      // Several push events can start requests together. Never apply an older response.
      if (request === snapshotRequest) {
        set({ snapshot, snapshotReceivedAt: snapshot ? Date.now() : null });
      }
    } catch (err) {
      // A transient network failure must not erase the last valid playback state.
      if (request === snapshotRequest && (!(err instanceof ApiError) || err.status !== 0)) {
        set({ snapshot: null, snapshotReceivedAt: null });
      }
    } finally {
      if (request === snapshotRequest) set({ loading: false });
    }
  },
  fetchSessions: async () => {
    const request = ++sessionsRequest;
    try {
      const sessions = await api.get<MediaSnapshot[]>('/media/sessions');
      if (request === sessionsRequest) set({ sessions });
    } catch (err) {
      if (request === sessionsRequest && (!(err instanceof ApiError) || err.status !== 0)) set({ sessions: [] });
    }
  },
  play: async () => { await api.post('/media/play'); await get().fetchSnapshot(); },
  pause: async () => { await api.post('/media/pause'); await get().fetchSnapshot(); },
  toggle: async () => { await api.post('/media/toggle'); await get().fetchSnapshot(); },
  next: async () => { await api.post('/media/next'); await get().fetchSnapshot(); },
  previous: async () => { await api.post('/media/previous'); await get().fetchSnapshot(); },
  seek: async (positionMs) => { await api.post('/media/seek', { positionMs }); await get().fetchSnapshot(); },
}));
