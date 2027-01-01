import { useEffect, useRef, useState } from 'react';
import { SkipBack, SkipForward, Play, Pause, Volume2, VolumeX } from 'lucide-react';
import { useMediaStore } from '../stores/mediaStore';
import { useAudioStore } from '../stores/audioStore';
import { useAuthStore } from '../stores/authStore';
import { useConnectionStore } from '../stores/connectionStore';
import { formatTime } from './DashboardPage';
import { MediaPositionTracker } from '../services/mediaPosition';
import { useText } from '../stores/preferences';

export default function MediaPage() {
  const t = useText();
  const { snapshot, snapshotReceivedAt, sessions, fetchSnapshot, fetchSessions, toggle, next, previous, seek } = useMediaStore();
  const { snapshot: audio, setVolume, setMute } = useAudioStore();
  const [position, setPosition] = useState(0);
  const [volume, setDragVolume] = useState<number | null>(null);
  const [error, setError] = useState('');
  const permissions = useAuthStore(s => s.permissions);
  const canRead = permissions.includes('MediaRead');
  const connected = useConnectionStore(s => s.status === 'connected');
  const canControl = permissions.includes('MediaControl');
  const canControlAudio = permissions.includes('AudioControl');
  const trackerRef = useRef<MediaPositionTracker | null>(null);
  const seekingRef = useRef(false);
  if (!trackerRef.current) trackerRef.current = new MediaPositionTracker();

  useEffect(() => {
    if (!canRead) return;
    void fetchSnapshot();
    void fetchSessions();
  }, [fetchSnapshot, fetchSessions, canRead]);

  useEffect(() => {
    if (!canRead) return;
    // Keep a slower safety check while the real-time connection is healthy.
    const timer = window.setInterval(() => {
      if (!document.hidden && !useMediaStore.getState().loading) void fetchSnapshot();
    }, connected ? 20_000 : 5_000);
    return () => window.clearInterval(timer);
  }, [fetchSnapshot, canRead, connected]);

  useEffect(() => {
    const tracker = trackerRef.current;
    if (!tracker) return;
    if (!snapshot || snapshotReceivedAt === null) {
      seekingRef.current = false;
      tracker.reset();
      setPosition(0);
      return;
    }

    tracker.update(snapshot, snapshotReceivedAt);
    const update = () => {
      if (!seekingRef.current) setPosition(tracker.getPosition());
    };
    update();
    if (snapshot.playbackStatus !== 'Playing') return;
    const timer = window.setInterval(update, 250);
    return () => window.clearInterval(timer);
  }, [snapshot, snapshotReceivedAt]);

  if (!snapshot || !canRead) {
    return (
      <div>
        <h1>{t('Медиа', 'Media')}</h1>
        <div className="card text-secondary">{canRead ? t('Сейчас ничего не воспроизводится', 'Nothing is playing')
          : t('Нет разрешения на чтение медиа.', 'Media information is disabled for this device.')}</div>
      </div>
    );
  }

  const playing = snapshot.playbackStatus === 'Playing';
  const caps = snapshot.capabilities;
  const run = async (command: () => Promise<void>) => {
    setError('');
    try { await command(); } catch { setError(t('Не удалось выполнить команду. Проверьте соединение и разрешения.', 'Command failed. Check your connection and permissions.')); }
  };
  const commitVolume = () => {
    if (volume === null) return;
    setDragVolume(null);
    void run(() => setVolume(volume));
  };
  const commitSeek = () => {
    if (!seekingRef.current) return;
    seekingRef.current = false;
    void run(() => seek(position));
  };

  return (
    <div>
      <h1>{t('Медиа', 'Media')}</h1>
      {error && <p className="text-error" role="alert">{error}</p>}
      <div className="card now-playing" style={{ textAlign: 'center' }}>
        <div style={{
          width: '70%', maxWidth: 320, aspectRatio: '1', margin: '0 auto 16px', borderRadius: 24,
          background: 'var(--surface-raised)', display: 'flex', alignItems: 'center', justifyContent: 'center',
        }}>
          <Music2Icon />
        </div>
        <div style={{ fontSize: 20, fontWeight: 700 }}>{snapshot.title ?? t('Без названия', 'Untitled')}</div>
        <div className="text-secondary" style={{ marginTop: 4 }}>{snapshot.artist ?? ''}</div>
        <div className="text-secondary" style={{ marginTop: 2 }}>{snapshot.applicationName ?? ''}</div>

        {!snapshot.isLive && snapshot.durationMs ? (
          <div style={{ marginTop: 16 }}>
            <input
              type="range" min={0} max={snapshot.durationMs} value={position} aria-label={t('Позиция', 'Playback position')}
              onChange={(e) => {
                seekingRef.current = true;
                setPosition(Number(e.target.value));
              }}
              onPointerUp={commitSeek}
              onPointerCancel={() => { seekingRef.current = false; setPosition(trackerRef.current?.getPosition() ?? 0); }}
              onKeyUp={commitSeek}
              disabled={!canControl || !caps.canSeek}
            />
            <div className="row text-secondary" style={{ fontSize: 12 }}>
              <span>{formatTime(position)}</span><div className="spacer" /><span>{formatTime(snapshot.durationMs)}</span>
            </div>
          </div>
        ) : (
          <div className="text-secondary" style={{ marginTop: 12 }}>
            {t('Позиция', 'Position')}: {formatTime(position)}{snapshot.isLive ? ' · LIVE' : t(' · длительность неизвестна', ' · unknown duration')}
          </div>
        )}

        <div className="row player-controls" style={{ marginTop: 20 }}>
          <button className="btn" aria-label={t('Предыдущий трек', 'Previous track')} onClick={() => void run(previous)} disabled={!canControl || !caps.canGoPrevious}><SkipBack size={28} /></button>
          <button className="btn btn-primary" aria-label={playing ? t('Пауза', 'Pause') : t('Воспроизвести', 'Play')} style={{ width: 72, height: 72, borderRadius: 36 }} onClick={() => void run(toggle)} disabled={!canControl || !caps.canToggle}>
            {playing ? <Pause size={32} /> : <Play size={32} />}
          </button>
          <button className="btn" aria-label={t('Следующий трек', 'Next track')} onClick={() => void run(next)} disabled={!canControl || !caps.canGoNext}><SkipForward size={28} /></button>
        </div>

        {audio && (
          <div className="row" style={{ marginTop: 24 }}>
            <Volume2 size={20} color="var(--text-secondary)" />
            <input type="range" min={0} max={100} value={volume ?? audio.masterVolume} disabled={!canControlAudio}
              aria-label={t('Общая громкость', 'Master volume')} onChange={(e) => setDragVolume(Number(e.target.value))}
              onPointerUp={commitVolume} onKeyUp={commitVolume} onPointerCancel={() => setDragVolume(null)} />
            <button className="btn" disabled={!canControlAudio} aria-label={audio.muted ? t('Включить звук', 'Unmute') : t('Без звука', 'Mute')} style={{ padding: '0 12px' }} onClick={() => void run(() => setMute(!audio.muted))}>
              {audio.muted ? <VolumeX size={20} /> : <Volume2 size={20} />}
            </button>
          </div>
        )}
      </div>

      {sessions.length > 1 && (
        <>
          <h2>{t('Другие сессии', 'Other sessions')}</h2>
          {sessions.filter((s) => s.sessionId !== snapshot.sessionId).map((s) => (
            <div key={s.sessionId} className="card wrap-anywhere">
              <div style={{ fontWeight: 600 }}>{s.title ?? t('Без названия', 'Untitled')}</div>
              <div className="text-secondary">{s.artist ?? s.applicationName ?? ''}</div>
            </div>
          ))}
        </>
      )}
    </div>
  );
}

function Music2Icon() {
  return <Play size={48} color="var(--primary)" style={{ opacity: 0.6 }} />;
}
