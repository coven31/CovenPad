import { Monitor, Moon, Sun } from 'lucide-react';
import { setPreferences, usePreferences, useText } from '../stores/preferences';

export function LanguageChoice() {
  const t = useText();
  const language = usePreferences(p => p.language);
  return (
    <div role="group" className="choice language-choice" aria-label={t('Язык', 'Language')}>
      <button className="btn" lang="ru" aria-pressed={language === 'ru'}
        onClick={() => setPreferences({ language: 'ru' })}>Русский</button>
      <button className="btn" lang="en" aria-pressed={language === 'en'}
        onClick={() => setPreferences({ language: 'en' })}>English</button>
    </div>
  );
}

export function Appearance() {
  const t = useText();
  const theme = usePreferences(p => p.theme);
  const themes = [
    { key: 'system', label: t('Системная', 'System'), Icon: Monitor },
    { key: 'light', label: t('Светлая', 'Light'), Icon: Sun },
    { key: 'dark', label: t('Тёмная', 'Dark'), Icon: Moon },
  ] as const;
  return (
    <section className="card appearance">
      <h2>{t('Язык', 'Language')}</h2>
      <LanguageChoice />
      <h2>{t('Тема', 'Theme')}</h2>
      <div role="group" className="choice themes" aria-label={t('Тема', 'Theme')}>
        {themes.map(({ key, label, Icon }) =>
          <button key={key} className="btn" aria-pressed={key === theme}
            onClick={() => setPreferences({ theme: key })}><Icon size={20} />{label}</button>)}
      </div>
      <p className="text-secondary">{t('Эти настройки действуют только в этом браузере.',
        'These settings apply to this browser only.')}</p>
    </section>
  );
}
