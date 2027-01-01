import { useState } from 'react';
import { Check, ExternalLink } from 'lucide-react';
import { Appearance } from '../components/Appearance';
import { ConnectionLabel } from '../components/ConnectionBanner';
import { useAuthStore } from '../stores/authStore';
import { useConnectionStore } from '../stores/connectionStore';
import { useText } from '../stores/preferences';

const permissionLabels: Record<string, [string, string]> = {
  MediaRead: ['Информация о медиа', 'View media'],
  MediaControl: ['Управление медиа', 'Control media'],
  AudioRead: ['Чтение громкости', 'View volume levels'],
  AudioControl: ['Управление громкостью', 'Adjust volume'],
  FileSend: ['Отправка файлов', 'Send files'],
  FileReceive: ['Получение файлов', 'Receive files'],
  TextSend: ['Отправка текста', 'Send text'],
  TextReceive: ['Получение текста', 'Receive text'],
  TimerControl: ['Таймер сна', 'Sleep timer'],
  SystemStatusRead: ['Статус системы', 'View system status'],
  DesktopControl: ['Рабочий стол и мышь', 'Desktop and mouse'],
  DesktopKeyboard: ['Клавиатура Windows', 'Windows keyboard'],
};

export default function SettingsPage() {
  const t = useText();
  const { currentDevice, permissions, logout, serverVersion } = useAuthStore();
  const connection = useConnectionStore(s => s.status);
  const [logoutError, setLogoutError] = useState(false);
  const [leaving, setLeaving] = useState(false);
  const shortId = currentDevice?.installationShortId;
  async function forget() {
    if (leaving || !window.confirm(t('Забыть подключение в этом браузере? Для входа потребуется новый QR-код.',
      'Forget this connection in this browser? You will need a new QR code to pair again.'))) return;
    setLeaving(true);
    setLogoutError(false);
    try { await logout(); }
    catch { setLogoutError(true); setLeaving(false); }
  }
  return (
    <div>
      <h1>{t('Настройки', 'Settings')}</h1>
      <Appearance />
      <section className="card settings-list">
        <h2>{t('Подключение', 'Connection')}</h2>
        <div className="row"><span className="text-secondary">{t('Устройство', 'Device')}</span>
          <strong>{currentDevice?.displayName ?? '—'}</strong></div>
        <div className="row"><span className="text-secondary">{t('Обновления данных', 'Live updates')}</span>
          <ConnectionLabel status={connection} /></div>
        <div className="row"><span className="text-secondary">{t('Платформа', 'Platform')}</span>
          <span>{currentDevice?.clientPlatform ?? '—'}</span></div>
        <div className="row"><span className="text-secondary">{t('ID браузера', 'Browser ID')}</span>
          <span>{shortId && shortId !== '—' ? shortId : t('Недоступен', 'Unavailable')}</span></div>
        <div className="row"><span className="text-secondary">{t('Протокол', 'Protocol')}</span>
          <span>{location.protocol === 'https:' ? 'HTTPS' : 'HTTP'}</span></div>
      </section>
      <section className="card settings-list">
        <h2>{t('Мои разрешения', 'My permissions')}</h2>
        {permissions.length === 0 && <span className="text-secondary">{t('Нет разрешений', 'No permissions granted')}</span>}
        {permissions.map(p => (
          <div key={p} className="row">
            <span>{Object.hasOwn(permissionLabels, p) ? t(...permissionLabels[p]) : p}</span>
            <Check size={18} className="text-success" />
          </div>
        ))}
        <p className="text-secondary settings-hint">
          {t('Разрешения меняет владелец компьютера.', 'The PC owner manages these permissions.')}
        </p>
      </section>
      <section className="card">
        <h2>CovenPad {serverVersion ?? '—'}</h2>
        <a className="release-link" href="https://github.com/coven31/CovenPad/releases/latest"
          target="_blank" rel="noopener noreferrer">
          {t('Последний выпуск на GitHub', 'Latest release on GitHub')} <ExternalLink size={17} />
        </a>
        <div className="text-secondary">{t('Проверить версию можно и в настройках CovenPad на ПК.',
          'You can also check for updates in CovenPad settings on your PC.')}</div>
      </section>
      <button className="btn" style={{ width: '100%' }} disabled={leaving} onClick={() => void forget()}>
        {t('Забыть подключение', 'Forget connection')}
      </button>
      {logoutError && <p role="alert" className="text-error">{t('Не удалось завершить сеанс. Проверьте соединение или отзовите доступ на ПК.',
        'Could not sign out. Check the connection or revoke access on your PC.')}</p>}
    </div>
  );
}
