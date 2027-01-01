import { describe, expect, it } from 'vitest';
import { hashSelection } from './fileHash';
import { rate } from './upload';

async function digest(blob: Blob) {
  const hash = await crypto.subtle.digest('SHA-256', await blob.arrayBuffer());
  return [...new Uint8Array(hash)].map(b => b.toString(16).padStart(2, '0')).join('');
}

describe('resuming a file', () => {
  it('hashes the original and the accepted chunks in file order, including a partial last chunk', async () => {
    const chunkSize = 1024 * 1024 + 30;
    const file = new Blob([new Uint8Array(chunkSize).fill(7), new Uint8Array(chunkSize).fill(4), 'end']);
    const progress: number[] = [];
    const result = await hashSelection({ file, chunkSize, received: [2, 0] }, n => progress.push(n));
    expect(result.sha256).toBe(await digest(file));
    expect(result.receivedSha256).toBe(await digest(new Blob([file.slice(0, chunkSize), 'end'])));
    expect(progress.at(-1)).toBe(file.size);
  });

  it('handles empty files and rejects an invalid chunk size', async () => {
    const file = new Blob();
    const sha256 = await digest(file);
    expect(await hashSelection({ file, chunkSize: 65536, received: [] }, () => {}))
      .toEqual({ sha256, receivedSha256: sha256 });
    await expect(hashSelection({ file, chunkSize: 0, received: [] }, () => {})).rejects.toThrow(RangeError);
  });

  it('excludes already uploaded data and avoids estimates before there is a useful sample', () => {
    expect(rate(900, 2000, 100, 800, 140).eta).toBeUndefined();
    expect(rate(1000, 2000, 100, 800, 2100)).toEqual({ speed: 100, bytes: 1000, eta: 10 });
    expect(rate(2000, 2000, 100, 800, 3100).eta).toBe(0);
  });
});
