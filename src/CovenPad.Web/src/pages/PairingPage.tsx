import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import { api, ApiError, friendlyMessage } from '../services/apiClient';
import { useAuthStore } from '../stores/authStore';
import { getOrCreateInstallationId } from '../services/installationId';
import { LanguageChoice } from '../components/Appearance';
import { useText } from '../stores/preferences';

type Phase = 'enter-name' | 'waiting' | 'approved' | 'error';

interface PairingRequestResponse {
  requestId: string;
  status: string;
  deviceName: string;
}

interface PairingStatusResponse {
  status: string;
  expired: boolean;
}

interface PendingPairing {
  inviteId: string;
  requestId: string;
  deviceName: string;
}

const pendingPairingKey = 'covenpad.pendingPairing';

function readPendingPairing(inviteId: string): PendingPairing | null {
  try {
    const raw = window.sessionStorage.getItem(pendingPairingKey);
    if (!raw) return null;
    const value = JSON.parse(raw) as PendingPairing;
    return value.inviteId === inviteId && value.requestId ? value : null;
  } catch {
    return null;
  }
}

function savePendingPairing(value: PendingPairing): void {
  try { window.sessionStorage.setItem(pendingPairingKey, JSON.stringify(value)); } catch { /* storage may be disabled */ }
}

export function clearPendingPairing(): void {
  try { window.sessionStorage.removeItem(pendingPairingKey); } catch { /* storage may be disabled */ }
}

// A Home Screen web app may have its own cookies and cannot always receive a link from Camera.
// Extract just the local invite. Never navigate to an address from the clipboard.
function InvitationForm() {
  const t = useText();
  const navigate = useNavigate();
  const [link, setLink] = useState('');
  const [invalid, setInvalid] = useState(false);
  const open = () => {
    try {
      const url = new URL(link.trim());
      const invites = url.searchParams.getAll('invite');
      if (url.origin === location.origin && url.protocol === location.protocol && !url.username && !url.password &&
          url.pathname === '/pairing' && invites.length === 1 && /^[a-f0-9]{32}$/.test(invites[0])) {
        navigate(`/pairing?invite=${invites[0]}`, { replace: true });
        return;
      }
    } catch { /* Show the same hint for a malformed or incomplete link. */ }
    setInvalid(true);
  };
  return (
    <div className="pairing">
      <h1>{t('Подключить iPhone', 'Pair iPhone')}</h1>
      <form className="card" onSubmit={event => { event.preventDefault(); open(); }}>
        <p>{t('Нажмите «Добавить устройство» на ПК. Наведите камеру на QR-код, скопируйте ссылку и вставьте её здесь.',
          'Choose “Add device” on the PC. Point Camera at the QR code, copy the link, then paste it here.')}</p>
        <label htmlFor="pairing-link" className="text-secondary">{t('Ссылка из QR-кода', 'Link from the QR code')}</label>
        <input id="pairing-link" className="input" inputMode="url" autoCapitalize="none" autoComplete="off"
          spellCheck={false} value={link} maxLength={1024} onChange={event => { setLink(event.target.value); setInvalid(false); }} />
        {invalid && <p role="alert" className="text-error">{t('Вставьте полную ссылку с этого компьютера. Проверьте адрес, порт и протокол.',
          'Paste the full link from this PC. Check the address, port and protocol.')}</p>}
        <button type="submit" className="btn btn-primary" disabled={!link.trim()}>{t('Далее', 'Next')}</button>
      </form>
      <Link to="/" className="btn pairing-link">{t('Назад', 'Back')}</Link>
      <LanguageChoice />
    </div>
  );
}

export default function PairingPage() {
  const t = useText();
  const [params] = useSearchParams();
  const navigate = useNavigate();
  const { checkSession } = useAuthStore();
  const inviteId = params.get('invite') ?? '';

  const [installationId] = useState(() => getOrCreateInstallationId());
  const [customName, setDeviceName] = useState<string>();
  const deviceName = customName ?? t('Мой iPhone', 'My iPhone');
  const [verificationCode, setVerificationCode] = useState('');
  const [phase, setPhase] = useState<Phase>('enter-name');
  const [requestId, setRequestId] = useState('');
  const [issue, setError] = useState<[string, string] | ApiError | null>(null);
  const error = issue instanceof ApiError ? friendlyMessage(issue.status, issue.code) : issue ? t(...issue) : '';
  const [submitting, setSubmitting] = useState(false);
  const pollRef = useRef<number | null>(null);

  useEffect(() => {
    const pending = readPendingPairing(inviteId);
    if (!pending) return;
    setDeviceName(pending.deviceName);
    setRequestId(pending.requestId);
    setPhase('waiting');
  }, [inviteId]);

  // Poll only a request that the server has actually accepted as Pending.
  useEffect(() => {
    if (phase !== 'waiting' || !requestId) return;
    let cancelled = false;

    let polling = false;
    const poll = async () => {
      if (cancelled || polling) return;
      polling = true;
      try {
        const res = await api.get<PairingStatusResponse>(`/pairing/request/${requestId}`);
        if (cancelled) return;
        if (res.expired || res.status === 'Expired') {
          clearPendingPairing();
          setPhase('error');
          setError(['Срок запроса истёк. Откройте CovenPad на компьютере и создайте новое приглашение.',
            'The request expired. Open CovenPad on your PC and create a new invitation.']);
        } else if (res.status === 'Rejected') {
          clearPendingPairing();
          setPhase('error');
          setError(['Владелец компьютера отклонил запрос. Создайте новое приглашение и повторите.',
            'The PC owner declined the request. Create a new invitation and try again.']);
        } else if (res.status === 'Approved' || res.status === 'Completed') {
          try {
            // Approved requests complete here and receive the session cookie.
            // Completed requests only verify the cookie after a page refresh.
            if (res.status === 'Approved') await api.post('/pairing/complete', { requestId });
            // Completion consumes the request. checkSession can navigate away synchronously.
            if (readPendingPairing(inviteId)?.requestId === requestId) clearPendingPairing();
            const authenticated = await checkSession();
            if (cancelled) return;
            if (!authenticated) {
              setPhase('error');
              setError(['Сессия не создана или не сохранилась. Подключитесь повторно.', 'Could not save the session. Please pair again.']);
              return;
            }
            setPhase('approved');
            navigate('/', { replace: true });
          } catch (err) {
            if (cancelled) return;
            if (res.status === 'Approved' && err instanceof ApiError && err.status === 410) {
              setPhase('waiting');
              setError(['Подтверждение ещё обрабатывается…', 'Approval is still being processed…']);
              return;
            }
            setPhase('error');
            setError(err instanceof ApiError ? err : ['Не удалось завершить сопряжение.', 'Could not complete pairing.']);
          }
        }
      } catch (err) {
        if (cancelled) return;
        if (err instanceof ApiError && err.status === 404) {
          clearPendingPairing();
          setPhase('error');
          setError(['Заявка не найдена на компьютере. Создайте новое приглашение.', 'Request not found on the PC. Create a new invitation.']);
        }
        // Network errors are transient: keep polling without showing repeated alerts.
      } finally {
        polling = false;
      }
    };

    void poll();
    pollRef.current = window.setInterval(() => void poll(), 1000);
    return () => {
      cancelled = true;
      if (pollRef.current) window.clearInterval(pollRef.current);
    };
  }, [phase, requestId, checkSession, navigate, inviteId]);

  const submit = async () => {
    if (submitting) return;
    setError(null);
    if (!inviteId) {
      setPhase('error');
      setError(['Приглашение не найдено в ссылке.', 'This link does not contain an invitation.']);
      return;
    }
    if (!deviceName.trim()) {
      setError(['Введите название устройства.', 'Enter a device name.']);
      return;
    }
    if (!/^\d{6}$/.test(verificationCode.trim())) {
      setError(['Введите шестизначный код с экрана компьютера.', 'Enter the six-digit code shown on the PC.']);
      return;
    }

    setSubmitting(true);
    try {
      const res = await api.post<PairingRequestResponse>('/pairing/request', {
        inviteId,
        deviceName: deviceName.trim(),
        verificationCode: verificationCode.trim(),
        installationId,
      });
      // Do not show waiting state for an unconfirmed or malformed server response.
      if (!res.requestId || res.status !== 'Pending') {
        throw new ApiError(500, 'invalid_pairing_response', friendlyMessage(500, 'invalid_pairing_response'));
      }
      setDeviceName(deviceName.trim());
      setRequestId(res.requestId);
      savePendingPairing({ inviteId, requestId: res.requestId, deviceName: deviceName.trim() });
      setPhase('waiting');
    } catch (err) {
      setPhase('error');
      setError(err instanceof ApiError ? err : ['Не удалось отправить запрос.', 'Could not send the pairing request.']);
    } finally {
      setSubmitting(false);
    }
  };

  if (!inviteId) return <InvitationForm />;

  return (
    <div className="pairing">
      <h1>{t('Подключить iPhone', 'Pair iPhone')}</h1>

      {phase === 'enter-name' && (
        <form className="card" onSubmit={e => { e.preventDefault(); void submit(); }}>
          <label htmlFor="phone-name" className="text-secondary">{t('Введите название этого устройства:', 'Enter a name for this device:')}</label>
          <input
            className="input" id="phone-name" style={{ marginTop: 8 }} value={deviceName}
            onChange={(e) => setDeviceName(e.target.value)} placeholder={t('Мой iPhone', 'My iPhone')}
            disabled={submitting}
          />
          <label htmlFor="pairing-code" className="text-secondary" style={{ display: 'block', marginTop: 12 }}>
            {t('Код с экрана компьютера:', 'Code shown on your PC:')}</label>
          <input
            className="input" id="pairing-code" style={{ marginTop: 8 }} value={verificationCode}
            onChange={(e) => setVerificationCode(e.target.value)} placeholder="000000"
            inputMode="numeric" maxLength={6} disabled={submitting}
          />
          {error && <div role="alert" className="text-error" style={{ marginTop: 12 }}>{error}</div>}
          <button type="submit" className="btn btn-primary" style={{ marginTop: 16 }} disabled={submitting}>
            {submitting ? t('Отправка заявки…', 'Sending…') : t('Отправить запрос на сопряжение', 'Request pairing')}
          </button>
          <div className="text-secondary" style={{ marginTop: 12 }}>
            {t('Подтвердите запрос в CovenPad на компьютере.', 'Approve this request in CovenPad on your PC.')}
          </div>
        </form>
      )}

      {phase === 'waiting' && (
        <div className="card" style={{ textAlign: 'center' }}>
          <div style={{ fontSize: 18, fontWeight: 600 }}>{t('Ожидание подтверждения…', 'Waiting for approval…')}</div>
          <div className="text-secondary wrap-anywhere" style={{ marginTop: 8 }}>
            {t(`Подтвердите заявку «${deviceName}» на компьютере.`, `Approve the request for “${deviceName}” on your PC.`)}
          </div>
          {error && <div className="text-secondary" style={{ marginTop: 8 }}>{error}</div>}
        </div>
      )}

      {phase === 'approved' && (
        <div className="card text-success" style={{ textAlign: 'center' }}>
          {t('Подтверждено. Проверяем сессию…', 'Approved. Checking your session…')}
        </div>
      )}

      {phase === 'error' && (
        <div className="card text-error">
          <div role="alert">{error || t('Ошибка сопряжения', 'Pairing failed')}</div>
          <button className="btn" style={{ marginTop: 12 }} onClick={() => {
            const pending = readPendingPairing(inviteId);
            if (pending) {
              setRequestId(pending.requestId);
              setDeviceName(pending.deviceName);
              setPhase('waiting');
            } else {
              setRequestId('');
              setPhase('enter-name');
            }
            setError(null);
          }}>{t('Повторить', 'Retry')}</button>
        </div>
      )}
      {phase === 'error' && <Link className="btn pairing-link" to="/pairing" replace>
        {t('Вставить новую ссылку', 'Paste a new link')}
      </Link>}
      <LanguageChoice />
    </div>
  );
}
