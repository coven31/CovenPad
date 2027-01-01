import { create } from 'zustand';
import { api, ApiError } from '../services/apiClient';
import { sendFile, type UploadProgress } from '../services/upload';
import type { TransferInfo } from '../types/api';
import { useAuthStore } from './authStore';
import { text } from './preferences';

export type UploadJob = UploadProgress & { key: number; file?: File; name: string; size: number };
type Queue = { jobs: UploadJob[]; revision: number; blockedAt?: number };
export const useUploadQueue = create<Queue>(() => ({ jobs: [], revision: 0 }));

let sequence = 0;
let active: { key: number; controller: AbortController } | undefined;
const allowed = () => {
  const auth = useAuthStore.getState();
  return auth.status === 'authenticated' && !!auth.currentDevice && auth.permissions.includes('FileSend');
};

function update(key: number, patch: Partial<UploadJob>, refresh = false) {
  useUploadQueue.setState(state => ({
    jobs: state.jobs.map(job => job.key === key ? { ...job, ...patch } : job),
    revision: state.revision + (refresh ? 1 : 0),
  }));
}

async function drain() {
  if (active || !allowed()) return;
  const { jobs, blockedAt } = useUploadQueue.getState();
  // An existing transfer can finish while new uploads wait for a server slot.
  const job = jobs.find(j => j.step === 'queued' && (!blockedAt || j.transferId));
  if (!job?.file) return;
  const controller = new AbortController();
  active = { key: job.key, controller };
  const { signal } = controller;
  try {
    await sendFile(job.file, job.transferId, signal, change => { if (!signal.aborted) update(job.key, change); });
    if (!signal.aborted) {
      if (job.transferId) useUploadQueue.setState({ blockedAt: undefined });
      update(job.key, { step: 'completed', bytes: job.size, file: undefined, speed: 0, eta: undefined }, true);
    }
  } catch (error) {
    if (signal.aborted) return;
    if (!job.transferId && error instanceof ApiError && error.transferLimit) {
      useUploadQueue.setState({ blockedAt: error.transferLimit });
      update(job.key, { step: 'queued', bytes: 0, speed: 0, eta: undefined }, true);
      return;
    }
    update(job.key, { step: 'failed', speed: 0, eta: undefined,
      error: error instanceof Error ? error.message : text('Ошибка отправки.', 'Upload failed.') }, true);
  } finally {
    if (active?.controller === controller) active = undefined;
    void drain();
  }
}

export function queueFiles(files: File[], transferId?: string) {
  if (!allowed() || !files.length || (transferId && files.length !== 1)) return;
  const previous = useUploadQueue.getState().jobs.find(j => transferId && j.transferId === transferId);
  if (previous && !['failed', 'paused'].includes(previous.step)) return;
  const jobs = files.map((file): UploadJob => ({
    key: ++sequence, name: file.name, size: file.size, file, transferId, step: 'queued', bytes: 0, speed: 0,
  }));
  useUploadQueue.setState(state => ({ jobs: [...state.jobs.filter(j => j !== previous), ...jobs] }));
  void drain();
}

export function pauseUpload(key: number) {
  const job = useUploadQueue.getState().jobs.find(j => j.key === key);
  if (!job || !['queued', 'hashing', 'sending'].includes(job.step)) return;
  if (active?.key === key) active.controller.abort();
  update(key, { step: 'paused', speed: 0, eta: undefined }, true);
}

export function retryUpload(key: number) {
  const job = useUploadQueue.getState().jobs.find(j => j.key === key);
  if (!job?.file || !['failed', 'paused'].includes(job.step) || !allowed()) return;
  update(key, { step: 'queued', bytes: 0, error: undefined });
  void drain();
}

export function forgetUpload(key: number) {
  if (active?.key === key && !active.controller.signal.aborted) return;
  useUploadQueue.setState(state => ({ jobs: state.jobs.filter(job => job.key !== key), revision: state.revision + 1 }));
}

export async function cancelUpload(job: UploadJob) {
  const current = useUploadQueue.getState().jobs.find(j => j.key === job.key);
  if (!current || ['starting', 'completed', 'verifying', 'cancelling'].includes(current.step)) return;
  job = current;
  if (active?.key === job.key) active.controller.abort();
  if (job.transferId && allowed()) {
    update(job.key, { step: 'cancelling' });
    try {
      await api.post(`/transfers/${encodeURIComponent(job.transferId)}/cancel`);
      if (useUploadQueue.getState().jobs.some(j => j.key === job.key)) useUploadQueue.setState({ blockedAt: undefined });
    }
    catch (error) {
      update(job.key, { step: 'failed', error: error instanceof Error ? error.message : text('Не удалось отменить.', 'Could not cancel.') }, true);
      return;
    }
  }
  forgetUpload(job.key);
  void drain();
}

export function clearCompleted() {
  useUploadQueue.setState(state => ({ jobs: state.jobs.filter(job => job.step !== 'completed') }));
}

// Windows can cancel an upload and another tab can finish one we paused. Release the
// source and show the final history entry. An active uploader still checks the final hash.
export function reconcileUploads(transfers: Pick<TransferInfo, 'id' | 'direction' | 'state'>[]) {
  const { jobs, blockedAt } = useUploadQueue.getState();
  if (jobs.some(job => job.transferId && job.step !== 'completed')) {
    const uploads = new Map(transfers.filter(t => t.direction === 'Upload').map(t => [t.id, t.state]));
    const remaining = jobs.filter(job => {
      if (!job.transferId) return true;
      const state = uploads.get(job.transferId);
      if (state === 'Cancelled' || state === 'Failed') return false;
      return state !== 'Completed' || !['paused', 'queued', 'cancelling'].includes(job.step);
    });
    if (remaining.length !== jobs.length) {
      if (active && !remaining.some(job => job.key === active?.key)) active.controller.abort();
      useUploadQueue.setState({ jobs: remaining });
    }
  }
  // The endpoint lists active transfers first and caps the result at 100.
  if (blockedAt && transfers.filter(t => !['Completed', 'Cancelled', 'Failed'].includes(t.state)).length < Math.min(blockedAt, 100)) {
    useUploadQueue.setState({ blockedAt: undefined });
    void drain();
  }
}

// Keep File objects only in the current page. After a reload, the user must select the source again.
useAuthStore.subscribe((auth, previous) => {
  if (auth.currentDevice?.deviceId !== previous.currentDevice?.deviceId || !auth.permissions.includes('FileSend')) {
    active?.controller.abort();
    useUploadQueue.setState({ jobs: [], revision: 0, blockedAt: undefined });
  } else if (auth.status === 'authenticated') void drain();
});
