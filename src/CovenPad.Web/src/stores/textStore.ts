import { create } from 'zustand';
import type { TextMessage } from '../types/api';
import { api } from '../services/apiClient';

interface TextState {
  messages: TextMessage[];
  fetchMessages: () => Promise<void>;
  send: (content: string) => Promise<void>;
  remove: (id: string) => Promise<void>;
  clear: () => void;
}

let latestRequest = 0;
export const useTextStore = create<TextState>((set, get) => ({
  messages: [],
  fetchMessages: async () => {
    const request = ++latestRequest;
    try {
      const messages = await api.get<TextMessage[]>('/text');
      if (request === latestRequest) set({ messages });
    } catch { /* handled globally */ }
  },
  send: async (content) => {
    await api.post('/text', { content });
    await get().fetchMessages();
  },
  remove: async (id) => {
    await api.delete(`/text/${id}`);
    await get().fetchMessages();
  },
  clear: () => { latestRequest++; set({ messages: [] }); },
}));
