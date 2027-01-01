import { maxKeyboardText, type DesktopPoint, type KeyboardRequest, type PointerCommand } from './apiClient';

type Size = { width: number; height: number };
export type Workspace = Size & { portrait: boolean };
export type Display = Size & { cursor: DesktopPoint | null };

function clamp(value: number, max: number) {
  return Math.min(max, Math.max(0, value));
}

export function screenPoint(clientX: number, clientY: number, rect: DOMRect): DesktopPoint {
  return { x: clamp((clientX - rect.left) / rect.width, 1), y: clamp((clientY - rect.top) / rect.height, 1) };
}

export function desktopLayout(area: Workspace, display: Size, zoom: number, density: number) {
  // Fit the whole monitor first. Portrait reserves space for the pad even at maximum zoom.
  const maxHeight = area.height - (area.portrait ? Math.min(178, area.height * .34) : 0);
  const scale = Math.min(area.width / display.width, maxHeight / display.height) * zoom;
  const width = display.width * scale;
  const height = display.height * scale;
  return {
    width, height, scale,
    viewWidth: Math.min(width, area.width),
    viewHeight: Math.min(height, maxHeight),
    maxEdge: Math.min(1920, Math.max(640, Math.ceil(Math.max(width, height) * density))),
  };
}

/** Leave the picture still for small movements and pan only as the cursor nears an edge. */
export function followCursor(position: number, image: number, view: number, previous?: number) {
  if (image <= view) return 0;
  const margin = view * .22;
  const origin = previous ?? position - view / 2;
  return clamp(Math.max(position - view + margin, Math.min(origin, position - margin)), image - view);
}

export function previewPointer(display: Display, command: PointerCommand): DesktopPoint | null {
  const { width, height, cursor } = display;
  if ('x' in command) {
    return { x: Math.round(command.x * (width - 1)), y: Math.round(command.y * (height - 1)) };
  }
  if (!cursor) return null;
  return { x: clamp(cursor.x + command.dx, width - 1), y: clamp(cursor.y + command.dy, height - 1) };
}

export type DesktopCommand = PointerCommand | KeyboardRequest;

/** Keep focus-changing clicks and keystrokes in order even when a request takes a while. */
export function enqueueKeyboard(queue: DesktopCommand[], command: KeyboardRequest) {
  const last = queue.at(-1);
  if ('text' in command && last && 'text' in last && last.monitor === command.monitor &&
      command.text.length + last.text.length <= maxKeyboardText) {
    last.text += command.text;
    return true;
  }
  if (queue.length >= 6) return false;
  queue.push({ ...command });
  return true;
}

/** Coalesce only adjacent moves of the same kind. A click must follow all earlier motion. */
export function enqueuePointer(queue: DesktopCommand[], command: PointerCommand) {
  const tail = queue.at(-1);
  const last = tail && 'action' in tail ? tail : undefined;
  const same = last?.monitor === command.monitor && last?.dragId === command.dragId;
  if (last?.action === 'wheel' && command.action === 'wheel' && same) {
    const delta = Math.min(1200, Math.max(-1200, (last.wheel ?? 0) + (command.wheel ?? 0)));
    if (delta) last.wheel = delta;
    else queue.pop();
    return true;
  }
  if (last?.action === 'move' && command.action === 'move' && same) {
    if ('dx' in last && 'dx' in command) {
      last.dx = Math.min(65535, Math.max(-65535, last.dx + command.dx));
      last.dy = Math.min(65535, Math.max(-65535, last.dy + command.dy));
      return true;
    }
    if ('x' in last && 'x' in command) {
      queue[queue.length - 1] = command;
      return true;
    }
  }
  if (queue.length >= 6 && command.action !== 'up') return false;
  queue.push({ ...command });
  return true;
}

export function frameInterval(fps: number, unchanged: number) {
  const base = 1000 / fps;
  return unchanged < fps ? base : Math.max(base, unchanged < fps + 6 ? 250 : 600);
}

type Fingers = { clientX: number; clientY: number };
export type TwoFingerGesture = {
  distance: number; center: number; zoom: number; sent: number;
  mode?: 'zoom' | 'scroll';
};

export function fingerPair(a: Fingers, b: Fingers, zoom: number): TwoFingerGesture {
  return { distance: Math.max(1, Math.hypot(a.clientX - b.clientX, a.clientY - b.clientY)),
    center: (a.clientY + b.clientY) / 2, zoom, sent: 0 };
}

/** Lock the gesture once the fingers either separate or move together. */
export function fingerMotion(start: TwoFingerGesture, a: Fingers, b: Fingers, allowZoom: boolean) {
  const { distance, center } = fingerPair(a, b, start.zoom);
  const spread = Math.abs(distance - start.distance);
  const vertical = center - start.center;
  if (!start.mode) {
    if (allowZoom && spread > 7 && spread > Math.abs(vertical)) start.mode = 'zoom';
    else if (Math.abs(vertical) > 5 && Math.abs(vertical) > spread * .5) start.mode = 'scroll';
  }
  if (start.mode === 'zoom') return { zoom: start.zoom * distance / start.distance };
  if (start.mode === 'scroll') {
    const total = Math.trunc(vertical / 18) * 120;
    const wheel = Math.max(-1200, Math.min(1200, total - start.sent));
    start.sent += wheel;
    return { wheel };
  }
  return {};
}
