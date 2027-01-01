import { create } from 'zustand';
import type { AudioSnapshot, AudioSessionInfo } from '../types/api';
import { api, ApiError } from '../services/apiClient';

interface AudioState {
  snapshot: AudioSnapshot | null;
  sessions: AudioSessionInfo[];
  reset: () => void;
  // local optimistic volume while dragging
  dragVolume: number | null;
  setSnapshot: (s: AudioSnapshot | null) => void;
  setDragVolume: (v: number | null) => void;
  fetchSnapshot: () => Promise<void>;
  fetchSessions: () => Promise<void>;
  setVolume: (value: number) => Promise<void>;
  setMute: (muted: boolean) => Promise<void>;
  setSessionVolume: (sessionId: string, value: number) => Promise<void>;
  setSessionMute: (sessionId: string, muted: boolean) => Promise<void>;
}

let snapshotRequest = 0;
let sessionsRequest = 0;

export const useAudioStore = create<AudioState>((set, get) => ({
  snapshot: null,
  sessions: [],
  dragVolume: null,
  reset: () => {
    snapshotRequest++;
    sessionsRequest++;
    set({ snapshot: null, sessions: [], dragVolume: null });
  },
  setSnapshot: (snapshot) => set({ snapshot }),
  setDragVolume: (dragVolume) => set({ dragVolume }),
  fetchSnapshot: async () => {
    const request = ++snapshotRequest;
    try {
      const snapshot = await api.get<AudioSnapshot>('/audio');
      if (request === snapshotRequest) set({ snapshot });
    } catch (err) { if (request === snapshotRequest && (!(err instanceof ApiError) || err.status !== 0)) set({ snapshot: null }); }
  },
  fetchSessions: async () => {
    const request = ++sessionsRequest;
    try {
      const sessions = await api.get<AudioSessionInfo[]>('/audio/sessions');
      if (request === sessionsRequest) set({ sessions });
    } catch (err) { if (request === sessionsRequest && (!(err instanceof ApiError) || err.status !== 0)) set({ sessions: [] }); }
  },
  setVolume: async (value) => {
    const v = Math.max(0, Math.min(100, Math.round(value)));
    const request = ++snapshotRequest;
    const previous = get().snapshot;
    set((s) => ({ snapshot: s.snapshot ? { ...s.snapshot, masterVolume: v } : s.snapshot }));
    try {
      await api.put('/audio/volume', { value: v });
      await get().fetchSnapshot();
    } catch (err) {
      if (request === snapshotRequest) set({ snapshot: previous });
      throw err;
    }
  },
  setMute: async (muted) => {
    await api.put('/audio/mute', { muted });
    await get().fetchSnapshot();
  },
  setSessionVolume: async (sessionId, value) => {
    await api.put(`/audio/sessions/${sessionId}/volume`, { value });
    await get().fetchSessions();
  },
  setSessionMute: async (sessionId, muted) => {
    await api.put(`/audio/sessions/${sessionId}/mute`, { muted });
    await get().fetchSessions();
  },
}));
