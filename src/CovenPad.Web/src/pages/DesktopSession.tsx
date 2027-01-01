import { useLayoutEffect, useRef, useState } from 'react';
import { flushSync } from 'react-dom';
import { Grab, Keyboard, Maximize2, Minimize2, Minus, PanelBottom, Pause, Plus, Pointer, SlidersHorizontal, Touchpad, X } from 'lucide-react';
import type { DesktopMonitor } from '../services/apiClient';
import { desktopLayout, followCursor, type Workspace } from '../services/desktop';
import { fpsOptions, qualityOptions, setPreferences, usePreferences, useText } from '../stores/preferences';
import { useAuthStore } from '../stores/authStore';
import DesktopKeyboard from './DesktopKeyboard';
import { useDesktopFullscreen } from './useDesktopFullscreen';
import { useDesktopGestures } from './useDesktopGestures';
import { useDesktopStream } from './useDesktopStream';

const zoomSteps = [1, 1.5, 2, 3, 4];

function useWorkspace() {
  const ref = useRef<HTMLDivElement>(null);
  const [area, setArea] = useState<Workspace>(() => ({
    width: window.innerWidth, height: window.innerHeight, portrait: window.innerHeight >= window.innerWidth,
  }));
  useLayoutEffect(() => {
    const node = ref.current!;
    const measure = () => setArea({
      width: node.clientWidth || window.innerWidth, height: node.clientHeight || window.innerHeight,
      portrait: window.innerHeight >= window.innerWidth,
    });
    measure();
    const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(measure) : null;
    observer?.observe(node);
    window.addEventListener('resize', measure);
    return () => {
      observer?.disconnect();
      window.removeEventListener('resize', measure);
    };
  }, []);
  return { ref, area };
}

function DisplayOptions({ monitors, monitor, select, close }: {
  monitors: DesktopMonitor[];
  monitor?: string;
  select: (id: string) => void;
  close: () => void;
}) {
  const t = useText();
  const { fps, quality } = usePreferences();
  const dialog = useRef<HTMLDialogElement>(null);
  const names = [t('Экономия', 'Data saver'), t('Стандарт', 'Balanced'), t('Чёткое', 'Sharp')];
  useLayoutEffect(() => {
    const node = dialog.current!;
    if (node.showModal) node.showModal();
    else node.open = true;
    return () => { node.close?.(); };
  }, []);
  return (
    <dialog className="display-options" ref={dialog} onCancel={close} aria-labelledby="display-options-title"
      onClick={e => { if (e.target === e.currentTarget) close(); }}>
      <div>
        <div className="row">
          <h2 id="display-options-title">{t('Изображение', 'Display settings')}</h2>
          <div className="spacer" />
          <button autoFocus className="btn" aria-label={t('Закрыть', 'Close')} onClick={close}><X size={20} /></button>
        </div>
        <fieldset>
          <legend>{t('Монитор', 'Monitor')}</legend>
          {monitors.map((m, i) => <button key={m.id} className="btn display-choice" onClick={() => select(m.id)}
            aria-pressed={monitor ? monitor === m.id : m.primary}>
            {t('Экран', 'Display')} {i + 1} {m.primary && t('· основной', '· primary')}
            <span>{m.width} × {m.height}</span>
          </button>)}
          {!monitors.length && <span className="text-secondary">{t('Основной экран Windows', 'Primary Windows display')}</span>}
        </fieldset>
        <fieldset>
          <legend>{t('Качество JPEG', 'JPEG quality')}</legend>
          <div className="display-choices">
            {qualityOptions.map((q, i) => <button key={q} className="btn" aria-pressed={quality === q}
              onClick={() => setPreferences({ quality: q })}>{names[i]}</button>)}
          </div>
        </fieldset>
        <fieldset>
          <legend>{t('Предел частоты кадров', 'Frame rate limit')}</legend>
          <div className="display-choices">
            {fpsOptions.map(rate => <button key={rate} className="btn" aria-pressed={fps === rate}
              onClick={() => setPreferences({ fps: rate })}>{rate} FPS</button>)}
          </div>
        </fieldset>
        <p className="text-secondary">{t('На неподвижном экране частота снижается. Если картинка дёргается, выберите «Экономия» или уменьшите FPS.',
          'Still screens update less often. If motion looks choppy, try Data saver or a lower frame rate.')}</p>
        <button className="btn btn-primary" onClick={close}>{t('Готово', 'Done')}</button>
      </div>
    </dialog>
  );
}

export default function DesktopSession({ onStop }: { onStop: (error?: unknown) => void }) {
  const t = useText();
  const [monitor, setMonitor] = useState<string>();
  const { frame, waiting, maxEdge, surface, showImage, send, monitors, refresh,
    type, clearKeyboard, keyboardError } = useDesktopStream(onStop, monitor);
  const { ref, area } = useWorkspace();
  const { container, expanded, compact, setCompact, toggle } = useDesktopFullscreen();
  const keyboardAllowed = useAuthStore(s => s.permissions.includes('DesktopKeyboard'));
  const [typing, setTyping] = useState(false);
  const keyboardOpen = typing && keyboardAllowed && !!frame?.monitor;
  const [direct, setDirect] = useState(false);
  const [options, setOptions] = useState(false);
  const [zoom, setZoom] = useState(1);
  const touchButton = useRef<HTMLButtonElement | null>(null);
  const layout = desktopLayout({ ...area, portrait: area.portrait && !compact && !keyboardOpen },
    frame ?? { width: 16, height: 9 }, zoom, window.devicePixelRatio || 1);
  const { width, height, scale, viewWidth, viewHeight } = layout;
  const magnify = (value: number) => setZoom(Math.max(1, Math.min(4, Math.round(value * 10) / 10)));
  const { controls, gesture, cancel, dragging } = useDesktopGestures(frame, scale, send, zoom, magnify);
  const cursorX = ((frame?.cursor?.x ?? (frame?.width ?? 0) / 2) + .5) * scale;
  const cursorY = ((frame?.cursor?.y ?? (frame?.height ?? 0) / 2) + .5) * scale;
  const [pan, setPan] = useState({ x: 0, y: 0 });
  const imageStyle = { width, height, transform: `translate(${-pan.x}px, ${-pan.y}px)` };
  const resized = useRef(true);

  useLayoutEffect(() => {
    if (keyboardOpen) return;
    setTyping(false);
    clearKeyboard.current();
  }, [keyboardOpen, clearKeyboard]);

  useLayoutEffect(() => {
    maxEdge.current = layout.maxEdge;
    cancel();
    resized.current = true;
  }, [width, height, viewWidth, viewHeight, frame?.width, frame?.height, layout.maxEdge, maxEdge, monitor, cancel]);
  useLayoutEffect(() => {
    // Keep the mapping fixed under a finger in direct mode, including while frames refresh.
    if (gesture.current?.directRect) return;
    const x = followCursor(cursorX, width, viewWidth, resized.current ? undefined : pan.x);
    const y = followCursor(cursorY, height, viewHeight, resized.current ? undefined : pan.y);
    resized.current = false;
    if (x !== pan.x || y !== pan.y) setPan({ x, y });
  }, [cursorX, cursorY, width, height, viewWidth, viewHeight, pan.x, pan.y, gesture, dragging]);

  return (
    <div ref={container} className={`desktop-view desktop-live${expanded ? ' expanded' : ''}${compact ? ' compact' : ''}${keyboardOpen ? ' keyboard-open' : ''}`}>
      <div className="row desktop-title">
        <h1>{t('Рабочий стол', 'Desktop')}</h1>
        <div className="spacer" />
        {expanded && <button className="btn" aria-label={t('Показать или скрыть панель', 'Toggle controls')}
          aria-pressed={!compact} onClick={() => { cancel(); setCompact(!compact); }}><PanelBottom size={18} /></button>}
        {keyboardAllowed && <button className="btn" aria-label={t('Клавиатура', 'Keyboard')} disabled={!frame?.monitor || dragging}
          onClick={() => {
            cancel();
            // Safari only opens the software keyboard when focus follows the tap synchronously.
            flushSync(() => setTyping(true));
          }}><Keyboard size={20} /></button>}
        <button className="btn" aria-label={t('Изображение', 'Display settings')}
          onClick={() => { cancel(); refresh.current(); setOptions(true); }}><SlidersHorizontal size={18} /></button>
        <button className="btn" aria-label={t('Остановить', 'Stop')} onClick={() => onStop()}><Pause size={18} /></button>
        <button className="btn" aria-label={expanded ? t('Свернуть', 'Exit fullscreen') : t('Развернуть', 'Fullscreen')}
          onClick={() => { cancel(); toggle(); }}>
          {expanded ? <Minimize2 size={18} /> : <Maximize2 size={18} />}
        </button>
      </div>
      {!compact && !keyboardOpen && <div className="desktop-tools">
        <div className="desktop-modes" role="group" aria-label={t('Управление на изображении', 'Input mode')}>
          <button className="btn" aria-pressed={!direct} onClick={() => { cancel(); setDirect(false); }}><Touchpad size={17} />{t('Тачпад', 'Trackpad')}</button>
          <button className="btn" aria-pressed={direct} onClick={() => { cancel(); setDirect(true); }}><Pointer size={17} />{t('Касание', 'Touch')}</button>
        </div>
        <div className="desktop-zoom" role="group" aria-label={t('Масштаб', 'Zoom')}>
          <button className="btn" aria-label={t('Уменьшить', 'Zoom out')} disabled={zoom <= 1}
            onClick={() => magnify(zoomSteps.filter(n => n < zoom).at(-1) ?? 1)}><Minus size={18} /></button>
          <button className="btn" aria-label={t('Вписать экран', 'Fit to screen')} onClick={() => magnify(1)}>
            {String(zoom).replace('.', t(',', '.'))}×
          </button>
          <button className="btn" aria-label={t('Увеличить', 'Zoom in')} disabled={zoom >= 4}
            onClick={() => magnify(zoomSteps.find(n => n > zoom) ?? 4)}><Plus size={18} /></button>
        </div>
      </div>}
      <div className="desktop-area" ref={ref}>
        {frame ? <>
          <div className="desktop-screen" style={{ width: viewWidth, height: viewHeight }}>
            <img src={frame.url} alt={t('Экран компьютера', 'Computer screen')} draggable={false}
              style={imageStyle} onLoad={event => showImage(event.currentTarget.currentSrc)}
              {...controls(direct, true)} />
            <canvas ref={surface} style={imageStyle} aria-hidden="true" hidden />
            {frame.cursor ? (
              <svg aria-hidden="true" className="desktop-cursor" width="21" height="25" viewBox="0 0 21 25"
                style={{ left: cursorX - pan.x, top: cursorY - pan.y,
                  transform: `scale(${cursorX - pan.x > viewWidth - 21 ? -1 : 1}, ${cursorY - pan.y > viewHeight - 25 ? -1 : 1})` }}>
                <path d="M0 0 L18 13 L10.5 14 L15 22 L10.5 24 L6 16 L0 21 Z" fill={dragging ? '#9dffc8' : 'white'} stroke="#111" strokeWidth="1.7" strokeLinejoin="round" />
              </svg>
            ) : <span className="desktop-offscreen">{t('Курсор на другом мониторе. В режиме «Касание» проведите по изображению.',
              'The pointer is on another display. Switch to Touch and swipe the image.')}</span>}
            {dragging && <span role="status" className="drag-label"><Grab size={15} />{t('Перетаскивание', 'Dragging')}</span>}
          </div>
          {area.portrait && !compact && !keyboardOpen && <div className="desktop-pad" role="group" aria-label={t('Поле тачпада', 'Trackpad area')}
            {...controls(false, false)}>
            <Touchpad size={30} strokeWidth={1.6} />
            <span>{t('Один палец — курсор, два — прокрутка', 'One finger to move, two to scroll')}</span>
            <small>{t('Удерживайте и ведите, чтобы перетащить', 'Press and hold, then move to drag')}</small>
          </div>}
        </> : <span className="text-secondary">{waiting
          ? t('Проверьте выбранный монитор и разблокируйте ПК.', 'Check the selected monitor and unlock the PC.')
          : t('Подключение…', 'Connecting…')}</span>}
      </div>
      {keyboardOpen && <DesktopKeyboard send={command => type.current(command)} error={keyboardError}
        close={() => { cancel(); setTyping(false); }} />}
      {!compact && !keyboardOpen && <div className="desktop-controls">
        {(['left', 'double', 'right'] as const).map((action, i) => (
          <button key={action} className="btn" disabled={!frame?.cursor || dragging}
            onPointerDown={e => { touchButton.current = e.pointerType === 'touch' ? e.currentTarget : null; }}
            onPointerCancel={() => { touchButton.current = null; }}
            onPointerUp={e => {
              if (!e.isPrimary || e.pointerType !== 'touch' || touchButton.current !== e.currentTarget) return;
              const rect = e.currentTarget.getBoundingClientRect();
              if (e.clientX >= rect.left && e.clientX < rect.right && e.clientY >= rect.top && e.clientY < rect.bottom)
                send.current({ dx: 0, dy: 0, action });
            }}
            onClick={e => {
              if (e.detail === 0 || touchButton.current !== e.currentTarget) send.current({ dx: 0, dy: 0, action });
            }}>
            {[t('Левый клик', 'Left click'), t('Двойной', 'Double'), t('Правый клик', 'Right click')][i]}
          </button>
        ))}
      </div>}
      {options && <DisplayOptions monitors={monitors} monitor={monitor ?? frame?.monitor}
        select={id => { cancel(); magnify(1); setMonitor(id); }} close={() => setOptions(false)} />}
    </div>
  );
}
