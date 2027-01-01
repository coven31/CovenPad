import { sha256 } from '@noble/hashes/sha2.js';
import { bytesToHex } from '@noble/hashes/utils.js';

export type Selection = { file: Blob; chunkSize: number; received: number[] };
export type FileHashes = { sha256: string; receivedSha256: string };
export type HashMessage = FileHashes | { bytes: number } | { failed: true };

/** Match Windows' file-order digest of acknowledged ranges, including out-of-order chunks. */
export async function hashSelection({ file, chunkSize, received }: Selection, progress: (n: number) => void): Promise<FileHashes> {
  if (!Number.isSafeInteger(chunkSize) || chunkSize < 1) throw new RangeError('Invalid chunk size');
  const done = new Set(received);
  const total = sha256.create();
  const accepted = sha256.create();
  let next = 0;
  for (let offset = 0, index = 0; offset < file.size; index++) {
    const end = Math.min(file.size, offset + chunkSize);
    while (offset < end) {
      const step = Math.min(end, offset + 1024 * 1024);
      const bytes = new Uint8Array(await file.slice(offset, step).arrayBuffer());
      if (bytes.length !== step - offset) throw new Error('File changed');
      total.update(bytes);
      if (done.has(index)) accepted.update(bytes);
      offset = step;
      if (performance.now() >= next || offset === file.size) {
        progress(offset);
        next = performance.now() + 150;
      }
    }
  }
  return { sha256: bytesToHex(total.digest()), receivedSha256: bytesToHex(accepted.digest()) };
}
