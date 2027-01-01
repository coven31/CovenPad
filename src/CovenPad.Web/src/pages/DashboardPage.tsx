import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import {
  Music2, Volume2, VolumeX, Folder, MessageSquare, Film, SlidersHorizontal,
  SkipBack, SkipForward, Play, Pause,
} from 'lucide-react';
import { useMediaStore } from '../stores/mediaStore';
import { useAudioStore } from '../stores/audioStore';
import { useConnectionStore } from '../stores/connectionStore';
import { useAuthStore } from '../stores/authStore';
import { MediaPositionTracker } from '../services/mediaPosition';
import { useText } from '../stores/preferences';
import { ConnectionLabel } from '../components/ConnectionBanner';

const quickActions = [
  { to: '/media', label: ['Кинотеатр', 'Media player'], Icon: Film },
  { to: '/audio', label: ['Аудиомикшер', 'Audio mixer'], Icon: SlidersHorizontal },
  { to: '/files', label: ['Файлы', 'Files'], Icon: Folder },
  { to: '/clipboard', label: ['Буфер обмена', 'Clipboard'], Icon: MessageSquare },
] as const;

export default function DashboardPage() {
  const t = useText();
  const { snapshot, snapshotReceivedAt, fetchSnapshot, toggle, previous, next } = useMediaStore();
  const { snapshot: audio, fetchSnapshot: fetchAudio, setVolume, setMute } = useAudioStore();
  const status = useConnectionStore((s) => s.status);
  const permissions = useAuthStore(s => s.permissions);
  const mediaRead = permissions.includes('MediaRead');
  const audioRead = permissions.includes('AudioRead');
  const audioControl = permissions.includes('AudioControl');
  const trackerRef = useRef<MediaPositionTracker | null>(null);
  const [position, setPosition] = useState(0);
  const [volumeDrag, setVolumeDrag] = useState<number | null>(null);
  const [commandError, setCommandError] = useState('');
  if (!trackerRef.current) trackerRef.current = new MediaPositionTracker();

  useEffect(() => {
    if (mediaRead) void fetchSnapshot();
    if (audioRead) void fetchAudio();
  }, [fetchSnapshot, fetchAudio, mediaRead, audioRead]);

  useEffect(() => {
    const tracker = trackerRef.current;
    if (!tracker) return;
    if (!snapshot || snapshotReceivedAt === null) {
      tracker.reset();
      setPosition(0);
      return;
    }
    tracker.update(snapshot, snapshotReceivedAt);
    const update = () => setPosition(tracker.getPosition());
    update();
    if (snapshot.playbackStatus !== 'Playing') return;
    const timer = window.setInterval(update, 250);
    return () => window.clearInterval(timer);
  }, [snapshot, snapshotReceivedAt]);

  const playing = snapshot?.playbackStatus === 'Playing';
  const displayVolume = volumeDrag ?? audio?.masterVolume ?? 0;
  const runAction = async (action: () => Promise<void>) => {
    try {
      setCommandError('');
      await action();
    } catch {
      setCommandError(t('Не удалось выполнить команду. Проверьте соединение и разрешения.', 'Command failed. Check your connection and permissions.'));
    }
  };
  const commitVolume = () => runAction(async () => {
    if (volumeDrag === null) return;
    setVolumeDrag(null);
    await setVolume(volumeDrag);
  });

  return (
    <div className="dashboard">
      <div className="row" style={{ marginBottom: 16 }}>
        <div>
          <h1 style={{ margin: 0 }}>CovenPad</h1>
          <div className="text-secondary">{t('Мой компьютер', 'My PC')}</div>
        </div>
        <div className="spacer" />
        <span style={{ fontSize: 13 }}><ConnectionLabel status={status} /></span>
      </div>

      <div className="card now-playing" style={{ background: 'linear-gradient(135deg, var(--surface-raised), var(--surface))' }}>
        <div className="row">
          <div className="dashboard-art">
            <Music2 size={36} color="var(--primary-light)" />
          </div>
          <div style={{ minWidth: 0 }}>
            <div style={{ fontWeight: 600, fontSize: 18 }}>{snapshot?.title ?? t('Ничего не играет', 'Nothing playing')}</div>
            <div className="text-secondary">{snapshot?.artist ?? ''}</div>
            <div className="text-secondary" style={{ marginTop: 4 }}>{snapshot?.applicationName ?? ''}</div>
          </div>
        </div>
        {snapshot && <>
          {!!snapshot.durationMs && !snapshot.isLive && <div className="timeline" aria-hidden="true">
            <div style={{ width: `${Math.min(100, Math.max(0, 100 * position / snapshot.durationMs))}%` }} />
          </div>}
          <div className="row text-secondary" style={{ marginTop: 6, fontSize: 12 }}>
            <span>{formatTime(position)}</span>
            <div className="spacer" />
            <span>{snapshot.durationMs ? formatTime(snapshot.durationMs) : snapshot.isLive ? 'LIVE' : '—'}</span>
          </div>
        </>}
        {snapshot && permissions.includes('MediaControl') && (
          <div className="row player-controls" style={{ marginTop: 12 }}>
            <button className="btn" aria-label={t('Предыдущий трек', 'Previous track')} onClick={() => void runAction(previous)} disabled={!snapshot.capabilities.canGoPrevious}><SkipBack size={24} /></button>
            <button className="btn btn-primary" aria-label={playing ? t('Пауза', 'Pause') : t('Воспроизвести', 'Play')} style={{ width: 64, height: 64, borderRadius: 32 }} onClick={() => void runAction(toggle)} disabled={!snapshot.capabilities.canToggle}>
              {playing ? <Pause size={28} /> : <Play size={28} />}
            </button>
            <button className="btn" aria-label={t('Следующий трек', 'Next track')} onClick={() => void runAction(next)} disabled={!snapshot.capabilities.canGoNext}><SkipForward size={24} /></button>
          </div>
        )}
        {audio && (
          <div className="row" style={{ marginTop: 16 }}>
            {audio.muted ? <VolumeX size={20} color="var(--text-secondary)" /> : <Volume2 size={20} color="var(--text-secondary)" />}
            <input
              type="range" min={0} max={100} value={displayVolume} disabled={!audioControl} aria-label={t('Общая громкость', 'Master volume')}
              onChange={(event) => setVolumeDrag(Number(event.target.value))}
              onPointerUp={() => void commitVolume()}
              onPointerCancel={() => setVolumeDrag(null)}
              onKeyUp={() => void commitVolume()}
            />
            <button className="btn" disabled={!audioControl} style={{ flexShrink: 0, padding: '0 12px' }} onClick={() => void runAction(() => setMute(!audio.muted))}>
              {audio.muted ? t('Включить звук', 'Unmute') : t('Без звука', 'Mute')}
            </button>
          </div>
        )}
        {commandError && <div className="text-error" style={{ marginTop: 8 }}>{commandError}</div>}
      </div>

      <h2>{t('Быстрые действия', 'Quick actions')}</h2>
      <div className="grid-2 quick-actions">
        {quickActions.map(({ to, label, Icon }) => (
          <Link key={to} to={to} style={{ textDecoration: 'none', color: 'var(--text)', minWidth: 0 }}>
            <div className="card">
              <Icon size={26} color="var(--primary-light)" />
              <span style={{ fontWeight: 600 }}>{t(label[0], label[1])}</span>
            </div>
          </Link>
        ))}
      </div>
    </div>
  );
}

export function formatTime(ms: number): string {
  const totalSec = Math.floor(ms / 1000);
  const h = Math.floor(totalSec / 3600);
  const m = Math.floor((totalSec % 3600) / 60);
  const s = totalSec % 60;
  return h > 0
    ? `${h}:${String(m).padStart(2, '0')}:${String(s).padStart(2, '0')}`
    : `${m}:${String(s).padStart(2, '0')}`;
}
