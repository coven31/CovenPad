import { useEffect, useState } from 'react';
import { Volume2, VolumeX, Music2 } from 'lucide-react';
import { useAudioStore } from '../stores/audioStore';
import { useAuthStore } from '../stores/authStore';
import { useText } from '../stores/preferences';

export default function AudioPage() {
  const t = useText();
  const { snapshot, sessions, dragVolume, setDragVolume, fetchSnapshot, fetchSessions, setVolume, setMute, setSessionVolume, setSessionMute } = useAudioStore();
  const [sessionDrag, setSessionDrag] = useState<Record<string, number>>({});
  const [error, setError] = useState('');

  const canRead = useAuthStore(s => s.permissions.includes('AudioRead'));
  const canControl = useAuthStore(s => s.permissions.includes('AudioControl'));
  useEffect(() => {
    if (canRead) { void fetchSnapshot(); void fetchSessions(); }
  }, [fetchSnapshot, fetchSessions, canRead]);

  if (!canRead) return <div><h1>{t('Звук', 'Audio')}</h1>
    <p className="card text-secondary">{t('Нет разрешения на чтение громкости.', 'Volume levels are disabled for this device.')}</p></div>;

  const displayVolume = dragVolume ?? snapshot?.masterVolume ?? 0;
  const changeSessionVolume = (sessionId: string, value: number) =>
    setSessionDrag((current) => ({ ...current, [sessionId]: value }));
  const commitVolume = async () => {
    if (dragVolume === null) return;
    const value = dragVolume;
    setDragVolume(null);
    try {
      setError('');
      await setVolume(value);
    } catch {
      setError(t('Не удалось изменить громкость. Проверьте соединение.', 'Could not change the volume. Check your connection.'));
    }
  };

  const resetSessionDrag = (sessionId: string) => setSessionDrag(current => {
    const next = { ...current };
    delete next[sessionId];
    return next;
  });
  const commitSessionVolume = async (sessionId: string) => {
    const value = sessionDrag[sessionId];
    if (value === undefined) return;
    resetSessionDrag(sessionId);
    try {
      setError('');
      await setSessionVolume(sessionId, value);
    } catch {
      setError(t('Не удалось изменить громкость приложения.', 'Could not change the app volume.'));
    }
  };

  const toggleMute = async () => {
    if (!snapshot) return;
    try {
      setError('');
      await setMute(!snapshot.muted);
    } catch {
      setError(t('Не удалось изменить звук.', 'Could not toggle sound.'));
    }
  };

  const toggleSessionMute = async (sessionId: string, muted: boolean) => {
    try {
      setError('');
      await setSessionMute(sessionId, muted);
    } catch {
      setError(t('Не удалось изменить звук приложения.', 'Could not toggle app sound.'));
    }
  };

  return (
    <div>
      <h1>{t('Звук', 'Audio')}</h1>
      {error && <div className="card text-error" style={{ marginBottom: 12 }}>{error}</div>}

      <div className="card">
        <h2>{t('Общая громкость', 'Master volume')}</h2>
        <div className="row">
          {snapshot?.muted ? <VolumeX size={22} color="var(--text-secondary)" /> : <Volume2 size={22} color="var(--text-secondary)" />}
          <input
            type="range" min={0} max={100} value={displayVolume}
            disabled={!canControl || !snapshot} aria-label={t('Общая громкость', 'Master volume')}
            onChange={(e) => setDragVolume(Number(e.target.value))}
            onPointerUp={() => void commitVolume()}
            onPointerCancel={() => setDragVolume(null)}
            onKeyUp={() => void commitVolume()}
          />
          <span style={{ minWidth: 44, textAlign: 'right' }}>{displayVolume}%</span>
        </div>
        <button className="btn" style={{ marginTop: 12 }} onClick={() => void toggleMute()} disabled={!canControl || !snapshot}>
          {snapshot?.muted ? t('Включить звук', 'Unmute') : t('Без звука', 'Mute')}
        </button>
        {snapshot?.outputDeviceName && <div className="text-secondary ellipsis" style={{ marginTop: 8 }}>{t('Выход', 'Output')}: {snapshot.outputDeviceName}</div>}
      </div>

      <h2>{t('Приложения', 'Apps')}</h2>
      {sessions.length === 0 && <div className="card text-secondary">{t('Активных аудиосессий нет', 'No active audio sessions')}</div>}
      {sessions.map((s) => (
        <div key={s.sessionId} className="card">
          <div className="mixer-head">
            <Music2 size={22} color="var(--primary-light)" />
            <div className="ellipsis" style={{ fontWeight: 600 }}>{s.displayName}</div>
            <span className="text-secondary">{sessionDrag[s.sessionId] ?? s.volume}%</span>
          </div>
          <input type="range" min={0} max={100} disabled={!canControl} aria-label={s.displayName} value={sessionDrag[s.sessionId] ?? s.volume} style={{ marginTop: 10 }}
            onChange={(e) => changeSessionVolume(s.sessionId, Number(e.target.value))}
            onPointerUp={() => void commitSessionVolume(s.sessionId)}
            onPointerCancel={() => resetSessionDrag(s.sessionId)}
            onKeyUp={() => void commitSessionVolume(s.sessionId)} />
          <button className="btn" disabled={!canControl} style={{ marginTop: 10, minHeight: 40 }} onClick={() => void toggleSessionMute(s.sessionId, !s.muted)}>
            {s.muted ? t('Включить звук', 'Unmute') : t('Без звука', 'Mute')}
          </button>
        </div>
      ))}
    </div>
  );
}
