import { useEffect } from 'react';
import { Routes, Route, Navigate, Link, useLocation } from 'react-router-dom';
import { BottomNavigation } from '../components/BottomNavigation';
import { LanguageChoice } from '../components/Appearance';
import { ConnectionBanner } from '../components/ConnectionBanner';
import { useText } from '../stores/preferences';
import { listenForLogout, useAuthStore } from '../stores/authStore';
import { useConnectionStore } from '../stores/connectionStore';
import DashboardPage from '../pages/DashboardPage';
import MediaPage from '../pages/MediaPage';
import AudioPage from '../pages/AudioPage';
import FilesPage from '../pages/FilesPage';
import { BackgroundUploadSync } from '../pages/useTransferHistory';
import ClipboardPage from '../pages/ClipboardPage';
import SettingsPage from '../pages/SettingsPage';
import PairingPage, { clearPendingPairing } from '../pages/PairingPage';
import DesktopPage from '../pages/DesktopPage';

function StateScreen({
  title, message, actionLabel, onAction, allowPairing,
}: { title: string; message: string; actionLabel?: string; onAction?: () => void; allowPairing?: boolean }) {
  const t = useText();
  return (
    <div className="pairing">
      <h1>{title}</h1>
      <p className="text-secondary">{message}</p>
      {actionLabel && onAction && (
        <button className="btn btn-primary" onClick={onAction}>
          {actionLabel}
        </button>
      )}
      {allowPairing && <Link className="btn pairing-link" to="/pairing">
        {t('Вставить ссылку из QR-кода', 'Paste a link from the QR code')}
      </Link>}
      <LanguageChoice />
    </div>
  );
}

function AuthenticatedApp() {
  const t = useText();
  const { status, currentDevice, checkSession, initialized } = useAuthStore();
  const connect = useConnectionStore((s) => s.connect);
  const connectionStatus = useConnectionStore((s) => s.status);
  const location = useLocation();

  useEffect(listenForLogout, []);
  useEffect(() => {
    if (document.scrollingElement) document.scrollingElement.scrollTop = 0;
  }, [location.pathname]);

  useEffect(() => {
    if (!initialized) void checkSession();
  }, [checkSession, initialized]);

  useEffect(() => {
    const resume = () => {
      if (document.visibilityState === 'visible' &&
          (location.pathname !== '/pairing' || useAuthStore.getState().status === 'connection-error')) void checkSession();
    };
    const restore = (event: PageTransitionEvent) => { if (event.persisted) resume(); };
    window.addEventListener('online', resume);
    window.addEventListener('pageshow', restore);
    document.addEventListener('visibilitychange', resume);
    return () => {
      window.removeEventListener('online', resume);
      window.removeEventListener('pageshow', restore);
      document.removeEventListener('visibilitychange', resume);
    };
  }, [checkSession, location.pathname]);

  // SignalR only after authentication.
  useEffect(() => {
    if (status === 'authenticated') {
      clearPendingPairing();
      void connect();
    }
  }, [status, connect]);

  // The PC can restart while the phone remains on Wi-Fi, without a browser "online" event.
  useEffect(() => {
    if (status !== 'connection-error' && !(status === 'authenticated' && connectionStatus === 'disconnected')) return;
    const timer = window.setInterval(async () => {
      if (!document.hidden && await checkSession()) void connect();
    }, 10_000);
    return () => window.clearInterval(timer);
  }, [status, connectionStatus, checkSession, connect]);

  // The pairing page is reachable pre-auth (invite deep-link).
  if (location.pathname === '/pairing' && initialized && status !== 'connection-error') {
    if (status === 'authenticated') return <Navigate to="/" replace />;
    return (
      <Routes>
          <Route path="/pairing" element={<PairingPage key={location.search} />} />
      </Routes>
    );
  }

  switch (status) {
    case 'initializing':
      return <StateScreen title="CovenPad" message={t('Подключение…', 'Connecting…')} />;
    case 'pairing-required':
      return (
        <StateScreen
          allowPairing
          title={t('iPhone не сопряжён', 'iPhone not paired')}
          message={t('Откройте CovenPad на компьютере и выберите «Добавить устройство».',
            'Open CovenPad on your PC and select “Add device”.')}
          actionLabel={t('Проверить снова', 'Check again')}
          onAction={() => void checkSession()}
        />
      );
    case 'session-expired':
      return (
        <StateScreen
          allowPairing
          title={t('Сессия истекла', 'Session expired')}
          message={t('Подключение к компьютеру истекло. Подключитесь повторно.', 'Your session with this PC has expired. Reconnect to continue.')}
          actionLabel={t('Восстановить подключение', 'Reconnect')}
          onAction={() => void checkSession()}
        />
      );
    case 'connection-error':
      return (
        <StateScreen
          title={t('Компьютер недоступен', 'PC unavailable')}
          message={t('Не удалось связаться с компьютером. Проверьте соединение и убедитесь, что CovenPad запущен.',
            'Could not reach the PC. Check the connection and make sure CovenPad is running.')}
          actionLabel={t('Повторить', 'Retry')}
          onAction={() => void checkSession()}
        />
      );
    case 'revoked':
      return <StateScreen allowPairing title={t('Доступ отозван', 'Access revoked')} message={t(
        'Доступ устройства отменён на ПК. Для нового подключения создайте приглашение в CovenPad.',
        'The PC owner revoked access for this device. Create a new invitation in CovenPad to reconnect.')} />;
    case 'authenticated':
      return (
        <>
          {location.pathname !== '/files' && <BackgroundUploadSync />}
          {connectionStatus === 'disconnected' && !['/', '/desktop', '/settings'].includes(location.pathname) &&
            <ConnectionBanner status={connectionStatus} />}
          <Routes key={currentDevice?.deviceId}>
            <Route path="/" element={<DashboardPage />} />
            <Route path="/media" element={<MediaPage />} />
            <Route path="/audio" element={<AudioPage />} />
            <Route path="/files" element={<FilesPage />} />
            <Route path="/desktop" element={<DesktopPage />} />
            <Route path="/clipboard" element={<ClipboardPage />} />
            <Route path="/settings" element={<SettingsPage />} />
            <Route path="*" element={<Navigate to="/" replace />} />
          </Routes>
          <BottomNavigation />
        </>
      );
    default:
      return <StateScreen title="CovenPad" message={t('Загрузка…', 'Loading…')} />;
  }
}

export default function AuthenticatedAppRoot() {
  return <AuthenticatedApp />;
}
