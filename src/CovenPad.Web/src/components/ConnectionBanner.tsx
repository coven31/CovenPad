import type { ConnectionStatus } from '../types/api';
import { useText } from '../stores/preferences';

export function ConnectionLabel({ status }: { status: ConnectionStatus }) {
  const t = useText();
  return <span className={status === 'connected' ? 'text-success' : status === 'connecting' ? 'text-secondary' : 'text-error'}>
    {status === 'connected' ? t('Подключено', 'Connected') : status === 'connecting'
      ? t('Подключение…', 'Connecting…') : t('Офлайн', 'Offline')}
  </span>;
}

export function ConnectionBanner({ status }: { status: ConnectionStatus }) {
  const t = useText();
  if (status === 'connected') return null;
  return (
    <div className="card" role="status">
      <strong><ConnectionLabel status={status} /></strong>
      {status === 'disconnected' && (
        <div className="text-secondary" style={{ marginTop: 6 }}>
          {t('Нет обновлений в реальном времени. Проверьте подключение к компьютеру.',
            'Live updates are offline. Check the connection to your PC.')}
        </div>
      )}
    </div>
  );
}
