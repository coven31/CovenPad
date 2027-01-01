import { api, ApiError, uploadChunk } from './apiClient';
import type { FileHashes, HashMessage, Selection } from './fileHash';
import type { TransferInfo } from '../types/api';
import { text } from '../stores/preferences';

type Plan = { transferId: string; chunkSize: number; chunkCount: number; receivedChunks: number[] };
type Detail = TransferInfo & { receivedChunks: number[] };
export type UploadProgress = {
  step: 'queued' | 'hashing' | 'starting' | 'sending' | 'verifying' | 'paused' | 'failed' | 'completed' | 'cancelling';
  transferId?: string;
  error?: string;
  bytes: number;
  speed: number;
  eta?: number;
};

function hashes(selection: Selection, signal: AbortSignal, progress: (bytes: number) => void) {
  return new Promise<FileHashes>((resolve, reject) => {
    signal.throwIfAborted();
    const worker = new Worker(new URL('./fileHash.worker.ts', import.meta.url), { type: 'module' });
    function finish() {
      signal.removeEventListener('abort', cancel);
      worker.terminate();
    }
    function cancel() { finish(); reject(new DOMException('Aborted', 'AbortError')); }
    function fail() {
      finish();
      reject(new Error(text('Не удалось прочитать файл. Выберите его заново.', 'Could not read the file. Select it again.')));
    }
    worker.onmessage = ({ data }: MessageEvent<HashMessage>) => {
      if ('bytes' in data) progress(data.bytes);
      else if ('failed' in data) fail();
      else { finish(); resolve(data); }
    };
    worker.onerror = worker.onmessageerror = fail;
    signal.addEventListener('abort', cancel, { once: true });
    try { worker.postMessage(selection); } catch { fail(); }
  });
}

function wait(ms: number, signal: AbortSignal) {
  return new Promise<void>((resolve, reject) => {
    signal.throwIfAborted();
    const timer = setTimeout(() => { signal.removeEventListener('abort', cancel); resolve(); }, ms);
    function cancel() { clearTimeout(timer); reject(new DOMException('Aborted', 'AbortError')); }
    signal.addEventListener('abort', cancel, { once: true });
  });
}

function validatePlan(size: number, chunkSize: number, received: number[]) {
  if (!Number.isSafeInteger(chunkSize) || chunkSize < 65536 || chunkSize > 16 * 1024 * 1024 ||
    !Array.isArray(received) || new Set(received).size !== received.length ||
    received.some(i => !Number.isSafeInteger(i) || i < 0 || i * chunkSize >= size)) {
    throw new Error(text('Некорректный список частей файла.', 'Invalid chunk list.'));
  }
}

export function rate(bytes: number, total: number, startedAt: number, baseline: number, now: number) {
  const elapsed = (now - startedAt) / 1000;
  const speed = elapsed >= .15 ? Math.max(0, bytes - baseline) / elapsed : 0;
  return { bytes, speed, eta: speed > 0 ? Math.max(0, Math.ceil((total - bytes) / speed)) : undefined };
}

export async function sendFile(file: File, id: string | undefined, signal: AbortSignal,
  report: (change: Partial<UploadProgress>) => void) {
  if (file.size > 100 * 1024 ** 3) throw new Error(text('Максимальный размер файла — 100 ГиБ.', 'Maximum file size is 100 GiB.'));
  const details = id ? await api.get<Detail>(`/transfers/${encodeURIComponent(id)}`, signal) : undefined;
  if (details && (details.direction !== 'Upload' || details.sizeBytes !== file.size || details.id !== id))
    throw new Error(text('Выберите исходный файл того же размера.', 'Select the original file with the same size.'));
  const chunkSize = details?.chunkSize ?? 4 * 1024 * 1024;
  const received = details?.receivedChunks ?? [];
  validatePlan(file.size, chunkSize, received);
  report({ step: 'hashing', bytes: 0 });
  const { sha256, receivedSha256 } = await hashes({ file, chunkSize, received }, signal, bytes => report({ bytes }));
  signal.throwIfAborted();
  if (details?.sha256 && details.sha256.toLowerCase() !== sha256)
    throw new Error(text('Содержимое отличается. Выберите исходный файл.', 'The contents differ. Choose the original file.'));
  if (details?.state === 'Completed' && details.sha256) return;
  const common = { fileName: file.name, sizeBytes: file.size, sha256 };
  report({ step: 'starting', bytes: 0 });
  const plan = id
    ? await api.post<Plan>(`/transfers/${encodeURIComponent(id)}/resume`,
      { ...common, receivedCount: received.length, receivedSha256 }, 30 * 60_000, signal)
    : await api.post<Plan>('/transfers', { ...common, contentType: file.type || 'application/octet-stream',
      lastModified: file.lastModified }, undefined, signal);
  signal.throwIfAborted();
  validatePlan(file.size, plan.chunkSize, plan.receivedChunks);
  const accepted = new Set(plan.receivedChunks);
  if (!plan.transferId || (id && plan.transferId !== id) || plan.chunkCount !== Math.ceil(file.size / plan.chunkSize)
      || (id && plan.chunkSize !== chunkSize) || accepted.size !== received.length || received.some(i => !accepted.has(i)))
    throw new Error(text('Список частей изменился. Повторите попытку.', 'The chunk list changed. Please retry.'));
  const transferId = plan.transferId;
  let sent = received.reduce((n, i) => n + Math.min(plan.chunkSize, file.size - i * plan.chunkSize), 0);
  const base = sent;
  const start = performance.now();
  report({ step: 'sending', transferId, bytes: sent });
  for (let i = 0; i < plan.chunkCount; i++) {
    if (accepted.has(i)) continue;
    signal.throwIfAborted();
    const chunk = file.slice(i * plan.chunkSize, (i + 1) * plan.chunkSize);
    for (let attempt = 0; ; attempt++) {
      try {
        await uploadChunk(transferId, i, chunk, signal, n => report(rate(sent + n, file.size, start, base, performance.now())));
        break;
      } catch (error) {
        if (attempt >= 2 || !(error instanceof ApiError) || error.status !== 0 || signal.aborted) throw error;
        report({ bytes: sent, speed: 0, eta: undefined });
        await wait((attempt + 1) * 1000, signal);
      }
    }
    sent += chunk.size;
    report(rate(sent, file.size, start, base, performance.now()));
  }
  report({ step: 'verifying', bytes: file.size, speed: 0, eta: undefined });
  const result = await api.post<{ sha256: string }>(`/transfers/${encodeURIComponent(transferId)}/complete`,
    { sha256 }, 30 * 60_000, signal);
  if (result.sha256?.toLowerCase() !== sha256)
    throw new Error(text('Не совпала итоговая контрольная сумма.', 'The final checksum did not match.'));
}
