import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const values = new Map<string, string>();
const storage = {
  getItem: (key: string) => values.get(key) ?? null,
  setItem: (key: string, value: string) => { values.set(key, value); },
  clear: () => values.clear(),
};

describe('installationId', () => {
  beforeEach(() => {
    values.clear();
    vi.stubGlobal('localStorage', storage);
    vi.resetModules();
  });

  afterEach(() => vi.unstubAllGlobals());

  it('normalizes UUID and compact identifiers', async () => {
    const { normalizeInstallationId } = await import('./installationId');
    expect(normalizeInstallationId('00112233-4455-6677-8899-AABBCCDDEEFF')).toBe('00112233445566778899aabbccddeeff');
    expect(normalizeInstallationId('not-an-id')).toBeNull();
  });

  it('reuses the identifier stored by a browser installation', async () => {
    const firstModule = await import('./installationId');
    const first = firstModule.getOrCreateInstallationId();
    expect(first).toMatch(/^[0-9a-f]{32}$/);
    expect(storage.getItem(firstModule.INSTALLATION_ID_STORAGE_KEY)).toBe(first);

    vi.resetModules();
    const secondModule = await import('./installationId');
    expect(secondModule.getOrCreateInstallationId()).toBe(first);
  });
});
