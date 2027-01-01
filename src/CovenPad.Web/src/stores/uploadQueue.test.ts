import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { api, ApiError } from '../services/apiClient';
import { sendFile } from '../services/upload';
import { useAuthStore } from './authStore';
import { cancelUpload, clearCompleted, pauseUpload, queueFiles, reconcileUploads, retryUpload, useUploadQueue } from './uploadQueue';

vi.mock('../services/upload', () => ({ sendFile: vi.fn() }));
const jobs = () => useUploadQueue.getState().jobs;
const first = new File(['abc'], 'first.txt');
const second = new File(['xyz'], 'second.txt');

beforeEach(() => {
  useAuthStore.getState().setAuthenticated({ deviceId: 'phone', displayName: 'iPhone' }, ['FileSend']);
  vi.mocked(sendFile).mockResolvedValue(undefined);
});
afterEach(() => {
  useAuthStore.setState({ permissions: [] });
  vi.restoreAllMocks();
  vi.mocked(sendFile).mockReset();
});

it('runs one upload at a time, skips paused items, and resumes using the existing ID', async () => {
  vi.mocked(sendFile).mockImplementationOnce(async (_file, _id, signal, report) => {
    report({ step: 'sending', transferId: 'partial' });
    return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason)));
  });
  queueFiles([first, second]);
  expect(jobs().map(j => j.step)).toEqual(['sending', 'queued']);
  const { key } = jobs()[0];
  pauseUpload(key);
  await vi.waitFor(() => expect(jobs().map(j => j.step)).toEqual(['paused', 'completed']));
  retryUpload(key);
  await vi.waitFor(() => expect(jobs().every(job => job.step === 'completed')).toBe(true));
  expect(vi.mocked(sendFile).mock.calls.map(([file, id]) => [file.name, id])).toEqual([
    [first.name, undefined], [second.name, undefined], [first.name, 'partial'],
  ]);
  expect(jobs().map(job => job.file)).toEqual([undefined, undefined]);
  clearCompleted();
  expect(jobs()).toHaveLength(0);
});

it('allows retry and cancellation of a failed transfer without cancelling other items', async () => {
  vi.mocked(sendFile).mockRejectedValueOnce(new Error('offline'));
  queueFiles([first], 'one');
  queueFiles([second]);
  await vi.waitFor(() => expect(jobs().map(j => j.step)).toEqual(['failed', 'completed']));
  const cancel = vi.spyOn(api, 'post').mockResolvedValue({});
  await cancelUpload(jobs()[0]);
  expect(cancel).toHaveBeenCalledWith('/transfers/one/cancel');
  expect(jobs().map(j => j.name)).toEqual([second.name]);
});

it.each(['permissions', 'device'])('aborts work and drops files on a change of %s', change => {
  vi.mocked(sendFile).mockImplementationOnce((_file, _id, signal) =>
    new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason))));
  queueFiles([first, second]);
  const signal = vi.mocked(sendFile).mock.calls.at(-1)![2];
  expect(signal.aborted).toBe(false);
  if (change === 'device') useAuthStore.getState().setAuthenticated({ deviceId: 'other', displayName: 'Other' }, ['FileSend']);
  else useAuthStore.setState({ permissions: ['FileReceive'] });
  expect(signal.aborted).toBe(true);
  expect(jobs()).toHaveLength(0);
});

it.each(['Cancelled', 'Failed'])('drops the source when Windows reports %s and continues with the next file', async state => {
  vi.mocked(sendFile).mockImplementationOnce(async (_file, _id, signal, report) => {
    report({ step: 'sending', transferId: 'stopped' });
    return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason)));
  });
  queueFiles([first, second]);
  const signal = vi.mocked(sendFile).mock.calls[0][2];
  const transfer = { id: 'stopped', direction: 'Upload' as const, state };
  reconcileUploads([{ ...transfer, direction: 'Download' }, { ...transfer, id: 'other' }, { ...transfer, state: 'Uploading' }]);
  expect(signal.aborted).toBe(false);
  reconcileUploads([transfer]);
  expect(signal.aborted).toBe(true);
  await vi.waitFor(() => expect(jobs().map(j => j.step)).toEqual(['completed']));
  expect(jobs()[0].name).toBe(second.name);
});

it('waits instead of hashing the entire queue when all slots are taken, and lets a resume go first', async () => {
  vi.mocked(sendFile).mockRejectedValueOnce(new ApiError(409, 'transfer_limit', 'busy', undefined, 2));
  queueFiles([first, second]);
  await vi.waitFor(() => expect(useUploadQueue.getState().blockedAt).toBe(2));
  reconcileUploads(['a', 'b'].map(id => ({ id, direction: 'Upload', state: 'Uploading' })));
  expect(sendFile).toHaveBeenCalledOnce();
  expect(jobs().map(j => j.step)).toEqual(['queued', 'queued']);
  queueFiles([new File(['other'], 'other.txt')], 'a');
  await vi.waitFor(() => expect(jobs().every(job => job.step === 'completed')).toBe(true));
  expect(vi.mocked(sendFile).mock.calls.map(([file]) => file.name)).toEqual([first.name, 'other.txt', first.name, second.name]);
  expect(useUploadQueue.getState().blockedAt).toBeUndefined();
});

it('restarts pending work when the PC cancels a previous transfer', async () => {
  vi.mocked(sendFile).mockRejectedValueOnce(new ApiError(409, 'transfer_limit', 'busy', undefined, 1));
  queueFiles([first]);
  await vi.waitFor(() => expect(useUploadQueue.getState().blockedAt).toBe(1));
  reconcileUploads([{ id: 'old', direction: 'Upload', state: 'Cancelled' }]);
  await vi.waitFor(() => expect(jobs()[0].step).toBe('completed'));
  expect(sendFile).toHaveBeenCalledTimes(2);
});

it('releases a paused source completed in another tab without skipping active verification', async () => {
  const cancel = vi.spyOn(api, 'post');
  vi.mocked(sendFile).mockImplementationOnce(async (_file, _id, signal, report) => {
    report({ step: 'sending', transferId: 'paused' });
    return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason)));
  });
  let finish!: () => void;
  vi.mocked(sendFile).mockImplementationOnce(async (_file, _id, _signal, report) => {
    report({ step: 'verifying', transferId: 'mine' });
    return new Promise<void>(resolve => { finish = resolve; });
  });
  queueFiles([first, second]);
  pauseUpload(jobs()[0].key);
  await vi.waitFor(() => expect(jobs()[1].step).toBe('verifying'));
  reconcileUploads(['paused', 'mine'].map(id => ({ id, direction: 'Upload', state: 'Completed' })));
  expect(jobs().map(j => j.step)).toEqual(['verifying']);
  expect(jobs()[0].file).toBe(second);
  finish();
  await vi.waitFor(() => expect(jobs()[0].step).toBe('completed'));
  expect(jobs()[0].file).toBeUndefined();
  expect(cancel).not.toHaveBeenCalled();
});
