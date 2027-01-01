export const INSTALLATION_ID_STORAGE_KEY = 'covenpad.installationId';

const compactIdPattern = /^[0-9a-f]{32}$/i;
const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
let volatileId: string | null = null;

/** Normalize a browser installation identifier; it is not an authorization token. */
export function normalizeInstallationId(value: string | null | undefined): string | null {
  if (!value) return null;
  const trimmed = value.trim();
  if (!compactIdPattern.test(trimmed) && !uuidPattern.test(trimmed)) return null;
  return trimmed.replaceAll('-', '').toLowerCase();
}

function createInstallationId(): string {
  const bytes = new Uint8Array(16);
  if (typeof globalThis.crypto?.getRandomValues === 'function') {
    globalThis.crypto.getRandomValues(bytes);
  } else {
    // The identifier is only a label, never a secret or an authentication key.
    for (let i = 0; i < bytes.length; i += 1) bytes[i] = Math.floor(Math.random() * 256);
  }
  return Array.from(bytes, (value) => value.toString(16).padStart(2, '0')).join('');
}

/** Return the same identifier for this browser installation whenever storage is available. */
export function getOrCreateInstallationId(): string {
  if (volatileId) return volatileId;
  try {
    const stored = normalizeInstallationId(globalThis.localStorage.getItem(INSTALLATION_ID_STORAGE_KEY));
    if (stored) {
      volatileId = stored;
      return stored;
    }
  } catch { /* storage can be disabled */ }

  const created = createInstallationId();
  volatileId = created;
  try { globalThis.localStorage.setItem(INSTALLATION_ID_STORAGE_KEY, created); } catch { /* keep the in-memory fallback */ }
  return created;
}
