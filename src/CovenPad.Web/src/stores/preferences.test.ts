// @vitest-environment jsdom
import { afterEach, beforeEach, expect, it, vi } from 'vitest';

const key = 'covenpad.preferences';
beforeEach(() => {
  const saved = new Map<string, string>();
  vi.stubGlobal('localStorage', {
    getItem: (id: string) => saved.get(id) ?? null,
    setItem: (id: string, value: string) => saved.set(id, value),
  });
});
afterEach(() => {
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  vi.resetModules();
  document.head.replaceChildren();
});

it('preserves valid fields and ignores out-of-range or unknown choices', async () => {
  localStorage.setItem(key, JSON.stringify({ fps: 900, quality: 90, language: 'fr', theme: 'light', extra: 5 }));
  const { usePreferences } = await import('./preferences');
  expect(usePreferences.getState()).toEqual({ fps: 5, quality: 90, language: 'ru', theme: 'light' });
  expect(document.documentElement.dataset.theme).toBe('light');
});

it('remains usable with invalid or read-only site storage', async () => {
  localStorage.setItem(key, '{');
  vi.spyOn(localStorage, 'setItem').mockImplementation(() => { throw new Error('Storage disabled'); });
  const { setPreferences, text } = await import('./preferences');
  expect(text('Да', 'Yes')).toBe('Да');
  setPreferences({ language: 'en', theme: 'light' });
  expect(document.documentElement.lang).toBe('en');
  expect(text('Да', 'Yes')).toBe('Yes');
  expect(document.documentElement.dataset.theme).toBe('light');
});

it('follows operating system changes only while system theme is selected', async () => {
  document.head.innerHTML = '<meta name="theme-color" content="">';
  const scheme = { matches: false, addEventListener: vi.fn() };
  vi.stubGlobal('matchMedia', () => scheme);
  try {
    const { setPreferences } = await import('./preferences');
    const change = scheme.addEventListener.mock.calls[0][1] as () => void;
    setPreferences({ theme: 'system', language: 'en', fps: 10 });
    expect(document.documentElement.dataset.theme).toBe('dark');
    scheme.matches = true;
    change();
    expect(document.documentElement.dataset.theme).toBe('light');
    expect(document.querySelector('meta')?.content).toBe('#f3f5fa');
    setPreferences({ theme: 'dark', quality: 45 });
    change();
    expect(document.documentElement.dataset.theme).toBe('dark');
    expect(JSON.parse(localStorage.getItem(key)!)).toEqual({ theme: 'dark', language: 'en', fps: 10, quality: 45 });
  } finally { vi.unstubAllGlobals(); }
});
