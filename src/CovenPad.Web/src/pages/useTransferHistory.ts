import { useCallback, useEffect, useRef, useState } from 'react';
import { api, ApiError } from '../services/apiClient';
import { refreshQueue } from '../services/refreshQueue';
import { useAuthStore } from '../stores/authStore';
import { useConnectionStore } from '../stores/connectionStore';
import { text } from '../stores/preferences';
import { reconcileUploads, useUploadQueue } from '../stores/uploadQueue';
import type { TransferInfo } from '../types/api';

/** Files shows the history. On other pages only listen while an upload needs server feedback. */
export function useTransferHistory(background = false) {
  const [transfers, setTransfers] = useState<TransferInfo[]>([]);
  const [historyError, setHistoryError] = useState('');
  const request = useRef<AbortController>();
  const connection = useConnectionStore(s => s.connection);
  const status = useConnectionStore(s => s.status);
  const deviceId = useAuthStore(s => s.currentDevice?.deviceId);
  const canSend = useAuthStore(s => s.permissions.includes('FileSend'));
  const canReceive = useAuthStore(s => s.permissions.includes('FileReceive'));
  const watching = useUploadQueue(s => !background || !!s.blockedAt ||
    s.jobs.some(j => !!j.transferId && j.step !== 'completed'));
  const waiting = useUploadQueue(s => !!s.blockedAt || s.jobs.some(j => !!j.transferId && j.step === 'paused'));
  const revision = useUploadQueue(s => background ? s.blockedAt : s.revision);
  const enabled = watching && (canSend || (!background && canReceive));
  const refresh = useCallback(async () => {
    if (!enabled) return;
    request.current?.abort();
    const controller = new AbortController();
    request.current = controller;
    try {
      const items = await api.get<TransferInfo[]>('/transfers', controller.signal);
      if (controller.signal.aborted) return;
      reconcileUploads(items);
      if (!background) {
        setTransfers(items);
        setHistoryError('');
      }
    } catch (err) {
      if (!controller.signal.aborted && !background)
        setHistoryError(err instanceof ApiError ? err.message : text('Не удалось обновить историю', 'Could not refresh history.'));
    } finally {
      if (request.current === controller) request.current = undefined;
    }
  }, [enabled, background]);

  useEffect(() => {
    setTransfers([]);
    setHistoryError('');
    return () => request.current?.abort();
  }, [deviceId, canSend, canReceive, enabled]);

  useEffect(() => {
    if (!enabled) return;
    const resume = () => { if (!document.hidden) void refresh(); };
    if (status !== 'connecting') resume();
    // Keep a blocked queue moving even if a router allows HTTPS but drops SignalR.
    const timer = waiting && status !== 'connected'
      ? window.setInterval(() => { if (!request.current) resume(); }, 10_000) : undefined;
    document.addEventListener('visibilitychange', resume);
    return () => { clearInterval(timer); document.removeEventListener('visibilitychange', resume); };
  }, [status, refresh, enabled, revision, deviceId, canSend, canReceive, waiting]);

  useEffect(() => {
    if (!enabled || !connection) return;
    const pending = refreshQueue(refresh, 300);
    const onState = (event: { type: string }) => {
      if (document.hidden || !event.type.startsWith('Transfer') || event.type === 'TransferProgress') return;
      if (background && (event.type === 'TransferCreated' || (event.type === 'TransferCompleted' && !waiting))) return;
      pending.schedule();
    };
    connection.on('state', onState);
    return () => { pending.cancel(); connection.off('state', onState); };
  }, [connection, refresh, deviceId, canSend, canReceive, background, enabled, waiting]);

  return { transfers, historyError, refresh, canSend, canReceive, deviceId };
}

export function BackgroundUploadSync() {
  useTransferHistory(true);
  return null;
}
