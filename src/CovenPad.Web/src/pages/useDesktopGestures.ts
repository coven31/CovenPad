import { useCallback, useEffect, useRef, useState, type MutableRefObject, type PointerEvent, type TouchEvent } from 'react';
import type { PointerCommand } from '../services/apiClient';
import { fingerMotion, fingerPair, screenPoint, type Display, type TwoFingerGesture } from '../services/desktop';

type Gesture = {
  id: number;
  startX: number;
  startY: number;
  time: number;
  lastX: number;
  lastY: number;
  moved: boolean;
  directRect: DOMRect | null;
  pressTimer?: number;
  heartbeat?: number;
  dragId?: string;
};

export function useDesktopGestures(
  frame: Display | null, scale: number, send: MutableRefObject<(command: PointerCommand) => boolean>,
  zoom: number, onZoom: (value: number) => void,
) {
  const gesture = useRef<Gesture | null>(null);
  const twoFingers = useRef<TwoFingerGesture | null>(null);
  const [dragging, setDragging] = useState(false);

  const cancel = useCallback(() => {
    const active = gesture.current;
    if (!active) return;
    gesture.current = null;
    window.clearTimeout(active.pressTimer);
    window.clearInterval(active.heartbeat);
    if (active.dragId) {
      send.current({ action: 'up', dx: 0, dy: 0, dragId: active.dragId });
      setDragging(false);
    }
  }, [send]);
  useEffect(() => {
    const reset = () => { twoFingers.current = null; cancel(); };
    window.addEventListener('blur', reset);
    return () => { window.removeEventListener('blur', reset); reset(); };
  }, [cancel]);

  function start(event: PointerEvent<HTMLElement>, absolute: boolean) {
    if (!event.isPrimary || twoFingers.current) { cancel(); return; }
    if (!frame || (!absolute && !frame.cursor) || event.button !== 0) return;
    const directRect = absolute ? event.currentTarget.getBoundingClientRect() : null;
    if (directRect && !(directRect.width && directRect.height)) return;
    cancel();
    try { event.currentTarget.setPointerCapture?.(event.pointerId); }
    catch { return; } // The contact ended before the browser dispatched this pointer.
    const g: Gesture = {
      id: event.pointerId, startX: event.clientX, startY: event.clientY, time: event.timeStamp,
      moved: false, lastX: 0, lastY: 0, directRect,
    };
    gesture.current = g;
    g.pressTimer = window.setTimeout(() => {
      if (gesture.current !== g || g.moved || document.hidden) return;
      const dragId = crypto.randomUUID();
      const position = directRect ? screenPoint(g.startX, g.startY, directRect) : { dx: 0, dy: 0 };
      if (!send.current({ ...position, action: 'down', dragId })) { cancel(); return; }
      g.dragId = dragId;
      setDragging(true);
      g.heartbeat = window.setInterval(() => {
        if (gesture.current === g) send.current({ action: 'hold', dx: 0, dy: 0, dragId });
      }, 600);
    }, 480);
  }

  function move(event: PointerEvent<HTMLElement>) {
    const g = gesture.current;
    if (!g || g.id !== event.pointerId || !frame) return;
    const end = event.type === 'pointerup';
    const x = event.clientX - g.startX;
    const y = event.clientY - g.startY;
    if (Math.hypot(x, y) > 3) {
      g.moved = true;
      window.clearTimeout(g.pressTimer);
    }
    const tag = g.dragId ? { dragId: g.dragId } : {};
    if (!g.moved) {
      if (!end) return;
      if (!g.dragId && event.timeStamp - g.time <= 500) {
        const point = g.directRect ? screenPoint(event.clientX, event.clientY, g.directRect) : { dx: 0, dy: 0 };
        send.current({ ...point, action: 'left' });
      }
    } else if (g.directRect) {
      const point = screenPoint(event.clientX, event.clientY, g.directRect);
      send.current({ ...point, action: 'move', ...tag });
    } else if (frame.cursor) {
      // Round total displacement so fine motion accumulates at high zoom.
      const nextX = Math.round(x / scale);
      const nextY = Math.round(y / scale);
      const dx = nextX - g.lastX;
      const dy = nextY - g.lastY;
      if ((dx || dy) && send.current({ dx, dy, action: 'move', ...tag })) {
        g.lastX = nextX;
        g.lastY = nextY;
      }
    }
    if (end) cancel();
  }

  const touches = (allowZoom: boolean) => ({
    onTouchStart(event: TouchEvent) {
      const t = event.touches;
      if (t.length < 2) return;
      cancel();
      twoFingers.current = t.length === 2 ? fingerPair(t[0], t[1], zoom) : null;
    },
    onTouchMove(event: TouchEvent) {
      const t = event.touches;
      if (!twoFingers.current || t.length !== 2) return;
      const motion = fingerMotion(twoFingers.current, t[0], t[1], allowZoom);
      if (motion.zoom) onZoom(motion.zoom);
      if (motion.wheel && frame?.cursor) send.current({ action: 'wheel', wheel: motion.wheel, dx: 0, dy: 0 });
    },
    onTouchEnd() { twoFingers.current = null; },
    onTouchCancel() { twoFingers.current = null; cancel(); },
  });
  const controls = (absolute: boolean, allowZoom: boolean) => ({
    ...touches(allowZoom),
    onPointerDown: (event: PointerEvent<HTMLElement>) => start(event, absolute),
    onPointerMove: move, onPointerUp: move,
    onPointerCancel: (event: PointerEvent) => { if (gesture.current?.id === event.pointerId) cancel(); },
    onLostPointerCapture: (event: PointerEvent) => { if (gesture.current?.id === event.pointerId) cancel(); },
    onContextMenu: (event: React.MouseEvent) => event.preventDefault(),
  });
  return { gesture, dragging, cancel, controls };
}
