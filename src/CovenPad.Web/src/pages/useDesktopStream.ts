import { useEffect, useRef, useState } from 'react';
import { ApiError, desktopFrame, desktopFrames, desktopKeyboard, desktopMonitors, desktopPointer,
  type DesktopMonitor, type DesktopPoint, type KeyboardCommand, type PointerCommand } from '../services/apiClient';
import { enqueueKeyboard, enqueuePointer, frameInterval, previewPointer, type DesktopCommand, type Display } from '../services/desktop';
import { useAuthStore } from '../stores/authStore';
import { usePreferences } from '../stores/preferences';

type Frame = Display & { url: string; requested?: string; monitor?: string };

export function useDesktopStream(onStop: (error?: unknown) => void, monitor?: string) {
  const [frame, setFrame] = useState<Frame | null>(null);
  const [monitors, setMonitors] = useState<DesktopMonitor[]>([]);
  const [waiting, setWaiting] = useState(false);
  const [keyboardError, setKeyboardError] = useState('');
  const maxEdge = useRef(1280);
  const surface = useRef<HTMLCanvasElement>(null);
  const pendingImage = useRef<string | null>(null);
  const showImage = (source: string) => {
    // On renewal the previous stream can be seconds ahead of the image underneath.
    // Keep the canvas visible until the replacement JPEG is ready.
    if (pendingImage.current !== source || !surface.current) return;
    surface.current.hidden = true;
    pendingImage.current = null;
  };
  const send = useRef<(command: PointerCommand) => boolean>(() => false);
  const type = useRef<(command: KeyboardCommand) => boolean>(() => false);
  const clearKeyboard = useRef<() => void>(() => {});
  const refresh = useRef<() => void>(() => {});

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    const queue: DesktopCommand[] = [];
    let keyRequest: AbortController | undefined;
    let sending = false;
    let revision = 0;
    let url: string | null = null;
    let since: string | undefined;
    let display = monitor;
    let drag: string | undefined;
    let timer: number | undefined;
    let lastStart = 0;
    let scheduledStart: number | undefined;
    let stream: AbortController | undefined;
    let canStream = false;
    let retryStreamAt = 0, retryDelay = 3000;
    let lastValid = performance.now();
    const endStream = () => stream?.abort();
    signal.addEventListener('abort', endStream, { once: true });
    let missed = 0;
    let unchanged = 0;
    let lastCursor: DesktopPoint | null = null;
    const updateIdle = (changed: boolean, cursor: DesktopPoint | null, busy: boolean) => {
      if (changed || cursor?.x !== lastCursor?.x || cursor?.y !== lastCursor?.y) unchanged = 0;
      else if (!busy) unchanged++;
      lastCursor = cursor;
    };
    let catalogPending = false;
    const discardKeys = () => {
      keyRequest?.abort();
      for (let i = queue.length - 1; i >= 0; i--)
        if (!('action' in queue[i])) queue.splice(i, 1);
    };
    clearKeyboard.current = () => { discardKeys(); setKeyboardError(''); };
    signal.addEventListener('abort', discardKeys, { once: true });
    const release = () => {
      if (!drag) return;
      const up: PointerCommand = { action: 'up', dx: 0, dy: 0, monitor: display, dragId: drag };
      drag = undefined;
      // Independent keepalive for tab close; Windows also releases on expiry.
      void desktopPointer(up, new AbortController().signal).catch(() => {});
    };
    const stop = (error?: unknown) => {
      if (signal.aborted) return;
      release();
      controller.abort();
      onStop(error);
    };
    const pause = () => stop();
    const pauseOnHide = () => { if (document.hidden) pause(); };
    document.addEventListener('visibilitychange', pauseOnHide);
    window.addEventListener('pagehide', pause);
    const refreshCatalog = async () => {
      if (catalogPending || signal.aborted) return;
      catalogPending = true;
      try {
        const available = await desktopMonitors(signal);
        if (!signal.aborted) setMonitors(available);
      } catch (error) {
        // A 404 can come from an older single-display server. A denial must end the session.
        if (error instanceof ApiError && (error.status === 401 || error.status === 403)) stop(error);
      }
      finally { catalogPending = false; }
    };
    const schedule = () => {
      if (signal.aborted) return;
      const interval = missed >= 3 ? 1000 : frameInterval(usePreferences.getState().fps, unchanged);
      const target = lastStart + interval;
      if (timer !== undefined && scheduledStart === target) return;
      clearTimeout(timer);
      scheduledStart = target;
      timer = window.setTimeout(loadFrame, Math.max(0, Math.ceil(target - performance.now())));
    };
    const wake = () => {
      unchanged = 0;
      // Shorten the idle delay on input or a new FPS setting, never overlapping a frame in flight.
      if (timer !== undefined) schedule();
    };
    const edgeFor = (quality: number) => Math.min(maxEdge.current, quality === 45 ? 960 : 1920);
    const streamFrames = async (canvas: HTMLCanvasElement, monitor: string, initial: string,
      quality: number, fps: 30 | 60) => {
      const current = new AbortController();
      stream = current;
      canStream = false; // Confirm display, geometry and permissions with /frame after every run.
      const edge = edgeFor(quality);
      let before = revision;
      let pending = sending;
      try {
        const context = canvas.getContext('2d', { alpha: false });
        if (!context) { retryStreamAt = Infinity; return; }
        await desktopFrames(current.signal, edge, { quality, fps, monitor, since: initial }, async packet => {
          if (current.signal.aborted || document.hidden || edgeFor(quality) !== edge) return false;
          if (packet.image) {
            const bitmap = await createImageBitmap(packet.image);
            try {
              if (current.signal.aborted || document.hidden) return false;
              if (canvas.width !== bitmap.width) canvas.width = bitmap.width;
              if (canvas.height !== bitmap.height) canvas.height = bitmap.height;
              context.drawImage(bitmap, 0, 0);
              pendingImage.current = null;
              canvas.hidden = false;
            } finally { bitmap.close(); }
          }
          updateIdle(!!packet.image, packet.cursor, before !== revision || pending);
          lastStart = lastValid = performance.now();
          since = packet.frameId;
          if (before === revision && !pending) {
            const cursor = packet.cursor;
            setFrame(last => last && (last.cursor?.x !== cursor?.x || last.cursor?.y !== cursor?.y)
              ? { ...last, cursor } : last);
          }
          before = revision;
          pending = sending;
          return unchanged < fps;
        });
        retryDelay = 3000;
      } catch (error) {
        if (current.signal.aborted) return;
        if (error instanceof ApiError && (error.status === 401 || error.status === 403)) throw error;
        // Keep showing current JPEGs while a slow decoder or network recovers.
        // Back off repeated failures, so a temporary stall does not disable streaming for the session.
        retryStreamAt = performance.now() + retryDelay;
        retryDelay = Math.min(60_000, retryDelay * 2);
      } finally { stream = undefined; }
    };
    const loadFrame = async () => {
      timer = undefined;
      if (signal.aborted || document.hidden) { pause(); return; }
      const now = performance.now();
      // Preserve fractional 16.67/33.33 ms deadlines across integer browser timers.
      // Correct at most 4 ms of jitter; a slow request must not cause a burst of catch-up work.
      lastStart = Math.max(now - 4, Math.min(now, scheduledStart ?? now));
      const before = revision;
      const pending = sending;
      const { quality, fps } = usePreferences.getState();
      try {
        if (canStream && now >= retryStreamAt && (fps === 30 || fps === 60) && unchanged < fps &&
            since && display && url && surface.current && typeof createImageBitmap === 'function') {
          await streamFrames(surface.current, display, since, quality, fps);
          schedule();
          return;
        }
        const edge = edgeFor(quality);
        const image = await desktopFrame(signal, edge, { quality, monitor: display, since });
        if (signal.aborted) return;
        if (image === 'throttled' && now - lastValid < 1000) { schedule(); return; }
        if (image && image !== 'throttled' && (image.image || url)) {
          lastValid = performance.now();
          canStream = !!image.stream;
          if (image.image) {
            if (url) URL.revokeObjectURL(url);
            url = URL.createObjectURL(image.image);
            pendingImage.current = url;
          }
          const nextUrl = url!;
          since = image.frameId;
          display = image.monitor ?? monitor;
          const actual = display;
          const { width, height, cursor } = image;
          const stale = pending || before !== revision;
          updateIdle(!!image.image, cursor, stale);
          setFrame(last => {
            const point = stale && last?.width === width && last.height === height ? last.cursor : cursor;
            if (last?.url === nextUrl && last.cursor?.x === point?.x && last.cursor?.y === point?.y &&
                last.monitor === actual && last.width === width && last.height === height) return last;
            return { url: nextUrl, width, height, cursor: point, requested: monitor, monitor: actual };
          });
          setWaiting(false);
          missed = 0;
        } else if (++missed >= 3) {
          queue.length = 0;
          discardKeys();
          release();
          if (url) URL.revokeObjectURL(url);
          url = null;
          since = undefined;
          setWaiting(true);
          setFrame(null);
          if (missed === 3 || missed % 5 === 0) void refreshCatalog();
        }
        schedule();
      } catch (err) { stop(err); }
    };
    const drain = async () => {
      if (sending) return;
      sending = true;
      try {
        while (!signal.aborted && queue.length) {
          const next = queue.shift()!;
          if (!('action' in next)) {
            if (document.hidden || !useAuthStore.getState().permissions.includes('DesktopKeyboard')) {
              discardKeys();
              continue;
            }
            keyRequest = new AbortController();
            try {
              await desktopKeyboard(next, keyRequest.signal);
              wake();
            } catch (error) {
              if (keyRequest.signal.aborted) continue;
              if (!(error instanceof ApiError) || (error.status !== 409 && error.status !== 403)) throw error;
              // Keep the screen available to select the right window. Never replay failed input.
              discardKeys();
              setKeyboardError(error.message);
              if (error.status === 403) {
                // A keyboard-only revocation can race the SignalR notification.
                useAuthStore.setState(state => ({ permissions: state.permissions.filter(p => p !== 'DesktopKeyboard') }));
                void useAuthStore.getState().checkSession({ permissionsChanged: true });
              }
            } finally { keyRequest = undefined; }
            continue;
          }
          if (next.action === 'down') drag = next.dragId;
          await desktopPointer(next, signal);
          if (next.action === 'up' && drag === next.dragId) drag = undefined;
        }
      } catch (err) { stop(err); }
      finally { sending = false; }
    };
    type.current = command => {
      if (!url || !display || drag || signal.aborted || document.hidden ||
          !useAuthStore.getState().permissions.includes('DesktopKeyboard')) return false;
      if (!enqueueKeyboard(queue, { ...command, monitor: display })) return false;
      setKeyboardError('');
      wake();
      void drain();
      return true;
    };
    send.current = command => {
      if (signal.aborted || document.hidden || !url) return false;
      if (display) command = { ...command, monitor: display };
      if (!enqueuePointer(queue, command)) return false;
      if (command.action !== 'hold') {
        revision++;
        wake();
        if (command.action !== 'wheel' && command.action !== 'up')
          setFrame(last => last && { ...last, cursor: previewPointer(last, command) });
      }
      void drain();
      return true;
    };
    const unsubscribe = usePreferences.subscribe((next, old) => {
      if (next.quality !== old.quality || next.fps !== old.fps) {
        endStream();
        retryStreamAt = 0;
        retryDelay = 3000;
        wake();
      }
    });
    if (document.hidden) pause();
    else { void refreshCatalog(); void loadFrame(); }
    refresh.current = () => { void refreshCatalog(); };
    return () => {
      release();
      controller.abort();
      clearTimeout(timer);
      unsubscribe();
      refresh.current = () => {};
      document.removeEventListener('visibilitychange', pauseOnHide);
      window.removeEventListener('pagehide', pause);
      if (url) URL.revokeObjectURL(url);
      pendingImage.current = null;
      send.current = () => false;
      type.current = () => false;
      clearKeyboard.current = () => {};
    };
  }, [onStop, monitor]);
  return { frame: frame?.requested === monitor ? frame : null, waiting, maxEdge, surface, showImage, send, monitors, refresh,
    type, clearKeyboard, keyboardError };
}
