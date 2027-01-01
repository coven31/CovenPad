import { create } from 'zustand';

export type Language = 'ru' | 'en';
export type Theme = 'dark' | 'light' | 'system';
export const fpsOptions = [3, 5, 10, 15, 30, 60] as const;
export const qualityOptions = [45, 75, 90] as const;
export type Preferences = {
  language: Language;
  theme: Theme;
  fps: typeof fpsOptions[number];
  quality: typeof qualityOptions[number];
};
const key = 'covenpad.preferences';
const defaults: Preferences = { language: 'ru', theme: 'dark', fps: 5, quality: 75 };

function read(): Preferences {
  if (typeof window === 'undefined') return defaults;
  try {
    const saved: Preferences = JSON.parse(window.localStorage.getItem(key) ?? '{}');
    return {
      language: saved.language === 'en' ? 'en' : defaults.language,
      theme: saved.theme === 'light' || saved.theme === 'system' ? saved.theme : defaults.theme,
      fps: fpsOptions.includes(saved.fps) ? saved.fps : defaults.fps,
      quality: qualityOptions.includes(saved.quality) ? saved.quality : defaults.quality,
    };
  } catch { return defaults; }
}

export const usePreferences = create<Preferences>(() => read());

export function setPreferences(next: Partial<Preferences>) {
  usePreferences.setState(next);
  try { window.localStorage.setItem(key, JSON.stringify(usePreferences.getState())); }
  catch { /* The choices remain active when site storage is disabled. */ }
}

const translations = {
  ru: (ru: string, _en: string) => ru,
  en: (_ru: string, en: string) => en,
};
export type Translate = (ru: string, en: string) => string;
export function useText(): Translate { return usePreferences(p => translations[p.language]); }
export function text(ru: string, en: string) { return translations[usePreferences.getState().language](ru, en); }

if (typeof document !== 'undefined') {
  const scheme = window.matchMedia?.('(prefers-color-scheme: light)');
  const apply = () => {
    const { theme, language } = usePreferences.getState();
    const light = theme === 'light' || (theme === 'system' && scheme?.matches);
    document.documentElement.lang = language;
    document.documentElement.dataset.theme = light ? 'light' : 'dark';
    document.querySelector('meta[name=theme-color]')?.setAttribute('content', light ? '#f3f5fa' : '#111214');
  };
  apply();
  usePreferences.subscribe(apply);
  scheme?.addEventListener?.('change', apply);
}
