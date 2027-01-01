import { useEffect, useRef, useState } from 'react';
import { ApiError, desktopFrame, desktopMonitors, desktopPointer, type DesktopMonitor, type PointerCommand } from '../services/apiClient';
import { enqueuePointer, frameInterval, previewPointer, type Display } from '../services/desktop';
import { usePreferences } from '../stores/preferences';

type Frame = Display & { url: string; requested?: string; monitor?: string };

export function useDesktopStream(onStop: (error?: unknown) => void, monitor?: string) {
  const [frame, setFrame] = useState<Frame | null>(null);
  const [monitors, setMonitors] = useState<DesktopMonitor[]>([]);
  const [waiting, setWaiting] = useState(false);
  const maxEdge = useRef(1280);
  const send = useRef<(command: PointerCommand) => boolean>(() => false);
  const refresh = useRef<() => void>(() => {});

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    const queue: PointerCommand[] = [];
    let sending = false;
    let revision = 0;
    let url: string | null = null;
    let since: string | undefined;
    let display = monitor;
    let drag: string | undefined;
    let timer: number | undefined;
    let lastStart = 0;
    let missed = 0;
    let unchanged = 0;
    let catalogPending = false;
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
      timer = window.setTimeout(loadFrame, Math.max(0, interval - (performance.now() - lastStart)));
    };
    const wake = () => {
      unchanged = 0;
      // Shorten the idle delay on input or a new FPS setting, never overlapping a frame in flight.
      if (timer !== undefined) { clearTimeout(timer); schedule(); }
    };
    const loadFrame = async () => {
      timer = undefined;
      if (signal.aborted || document.hidden) { pause(); return; }
      lastStart = performance.now();
      const before = revision;
      const pending = sending;
      const { quality } = usePreferences.getState();
      try {
        const edge = Math.min(maxEdge.current, quality === 45 ? 960 : 1920);
        const image = await desktopFrame(signal, edge, { quality, monitor: display, since });
        if (signal.aborted) return;
        if (image && (image.image || url)) {
          if (image.image) {
            if (url) URL.revokeObjectURL(url);
            url = URL.createObjectURL(image.image);
            unchanged = 0;
          } else if (before === revision && !pending) unchanged++;
          const nextUrl = url!;
          since = image.frameId;
          display = image.monitor ?? monitor;
          const actual = display;
          const { width, height, cursor } = image;
          const stale = pending || before !== revision;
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
          if (next.action === 'down') drag = next.dragId;
          await desktopPointer(next, signal);
          if (next.action === 'up' && drag === next.dragId) drag = undefined;
        }
      } catch (err) { stop(err); }
      finally { sending = false; }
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
      if (next.quality !== old.quality || next.fps !== old.fps) wake();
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
      send.current = () => false;
    };
  }, [onStop, monitor]);
  return { frame: frame?.requested === monitor ? frame : null, waiting, maxEdge, send, monitors, refresh };
}
