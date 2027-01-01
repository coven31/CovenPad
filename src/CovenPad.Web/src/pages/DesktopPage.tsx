import { useCallback, useEffect, useState } from 'react';
import { Monitor, Play, ShieldCheck } from 'lucide-react';
import { ApiError } from '../services/apiClient';
import { useAuthStore } from '../stores/authStore';
import { useText } from '../stores/preferences';
import DesktopSession from './DesktopSession';

export default function DesktopPage() {
  const t = useText();
  const allowed = useAuthStore(s => s.permissions.includes('DesktopControl'));
  const keyboard = useAuthStore(s => s.permissions.includes('DesktopKeyboard'));
  const secure = location.protocol === 'https:';
  const [running, setRunning] = useState(false);
  const [error, setError] = useState('');
  const stop = useCallback((err?: unknown) => {
    setRunning(false);
    if (!err) return;
    setError(err instanceof ApiError ? err.message : t('Не удалось подключиться к рабочему столу.', 'Could not connect to the desktop.'));
    if (err instanceof ApiError && err.status === 403) void useAuthStore.getState().checkSession({ permissionsChanged: true });
  }, [t]);

  useEffect(() => { if (!allowed) setRunning(false); }, [allowed]);
  if (running && allowed && secure) return <DesktopSession onStop={stop} />;

  return (
    <div className="desktop-view">
      <div className="row desktop-title"><h1>{t('Рабочий стол', 'Desktop')}</h1></div>
      <section className="card">
        <div className="desktop-intro"><Monitor size={40} /><h2>{t('Экраны Windows', 'Windows displays')}</h2></div>
        {!allowed && <p>{t('На ПК откройте «Устройства», выберите этот телефон и нажмите «Разрешить рабочий стол».',
          'On the PC, open Devices, select this phone and choose Allow desktop access.')}</p>}
        {!secure && <p>{t('В настройках CovenPad на ПК сохраните сертификат для iPhone и включите HTTPS. После установки сертификата и перезапуска CovenPad откройте',
          'In CovenPad settings on the PC, export the iPhone certificate and enable HTTPS. Install the certificate, restart CovenPad and open')} <strong className="wrap-anywhere">https://{location.host}/desktop</strong>.</p>}
        {error && <p className="text-error" role="alert">{error}</p>}
        {allowed && secure && <>
          <p>{t('Коснитесь для клика. Для прокрутки ведите двумя пальцами, для перетаскивания удерживайте палец полсекунды и ведите.',
            'Tap to click. Slide two fingers to scroll. To drag, hold for half a second and move.')}</p>
          <p>{t('Во время просмотра в меню «Изображение» можно выбрать монитор, качество и частоту кадров.',
            'Use Display settings during a session to choose a monitor, quality and frame rate.')}</p>
          <p>{keyboard
            ? t('Выберите поле на ПК и нажмите значок клавиатуры. Текст сразу поступает в активное окно Windows.',
              'Select a field on the PC and tap the keyboard icon. Text goes straight to the active window.')
            : t('Для ввода текста на ПК откройте «Устройства», выберите телефон и нажмите «Разрешить клавиатуру».',
              'To type, open Devices on the PC, select your phone and choose Allow keyboard.')}</p>
          <p className="text-secondary"><ShieldCheck size={16} /> {t('Соединение по HTTPS. При сворачивании вкладки сеанс остановится.',
            'Connected over HTTPS. Hiding this tab stops the session.')}</p>
          <button className="btn btn-primary" onClick={() => { setError(''); setRunning(true); }}>
            <Play size={18} /> {t('Подключиться', 'Connect')}
          </button>
        </>}
      </section>
      {secure && allowed && <section className="card">
        <h2>{t('На весь экран iPhone', 'Fullscreen on iPhone')}</h2>
        <p className="text-secondary">{t('В Safari выберите «Поделиться» → «На экран Домой». Откройте CovenPad со значка и нажмите «Развернуть». В обычной вкладке Safari панели браузера могут остаться видимыми.',
          'In Safari, choose Share → Add to Home Screen. Launch CovenPad from its icon and tap Fullscreen. Browser bars may stay visible in a regular tab.')}</p>
      </section>}
    </div>
  );
}
