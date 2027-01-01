import { text } from '../stores/preferences';
import { readFrameStream, type FrameHandler } from './frameStream';

const BASE = '/api/v1';
const DEFAULT_TIMEOUT_MS = 15_000;
const CHUNK_TIMEOUT_MS = 60_000;

/** Typed API error with HTTP status, code and message. */
export class ApiError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public correlationId?: string,
    public transferLimit?: number,
  ) {
    super(message);
    this.name = 'ApiError';
  }
}

type UnauthorizedHandler = () => void;
let unauthorizedHandler: UnauthorizedHandler | null = null;
/** Register a single global handler invoked on any 401 (used by authStore). */
export function setUnauthorizedHandler(handler: UnauthorizedHandler | null) {
  unauthorizedHandler = handler;
}

const messages: Record<string, [string, string]> = {
  invite_invalid: ['Проверьте код и срок действия приглашения. При необходимости создайте новое приглашение на ПК.',
    'Check the code and invitation expiry. Create a new invitation on the PC if necessary.'],
  pairing_not_approved: ['Заявка ещё не подтверждена или истекла.', 'The request is still pending or has expired.'],
  pairing_unavailable: ['Сопряжение временно недоступно.', 'Pairing is temporarily unavailable.'],
  invalid_pairing_response: ['Компьютер не подтвердил создание заявки.', 'The PC did not confirm the pairing request.'],
  desktop_https_required: ['Для рабочего стола нужен HTTPS в локальной сети.', 'Desktop access requires HTTPS on the local network.'],
  desktop_unavailable: ['Проверьте доступность рабочего стола и мыши на ПК.', 'Check desktop and mouse access on the PC.'],
  invalid_keyboard: ['Проверьте длину текста и выбранную клавишу.', 'Check the text length and selected key.'],
  keyboard_unavailable: ['Выберите окно на этом мониторе и отпустите клавиши на ПК.', 'Select a window on this display and release any keys held on the PC.'],
  invalid_frame_options: ['Проверьте монитор и настройки изображения.', 'Check the display and image settings.'],
  invalid_transfer: ['Проверьте имя и размер файла.', 'Check the file name and size.'],
  invalid_resume: ['Выберите исходный файл для продолжения.', 'Choose the original file to resume.'],
  resume_mismatch: ['Принятые данные отличаются. Выберите исходный файл или начните заново.',
    'The received data differs. Choose the original file or start a new upload.'],
  resume_changed: ['Передача изменилась. Обновите список и повторите попытку.', 'The transfer changed. Refresh the list and try again.'],
  resume_unavailable: ['Не удалось прочитать временный файл на ПК.', 'Could not read the temporary file on the PC.'],
  chunk_error: ['Компьютер не принял часть файла. Повторите попытку.', 'The PC did not accept a file chunk. Please retry.'],
  complete_error: ['Не удалось завершить проверку файла на ПК.', 'Could not finish verifying the file on the PC.'],
  cancel_error: ['Передачу не удалось отменить. Обновите список.', 'Could not cancel this transfer. Refresh the list.'],
  transfer_state: ['Состояние передачи изменилось. Обновите список.', 'Transfer status changed. Refresh the list.'],
  transfer_limit: ['Очередь ждёт свободного места для передачи. Завершите или отмените одну из незаконченных отправок.',
    'The queue is waiting for an upload slot. Finish or cancel an incomplete upload.'],
  storage_error: ['Не удалось записать файл. Проверьте место на диске ПК.', 'Could not save the file. Check free disk space on the PC.'],
  files_not_available: ['Передача файлов недоступна.', 'File transfers are unavailable.'],
  invalid_text: ['Проверьте содержимое и длину сообщения.', 'Check the message content and length.'],
  text_not_available: ['Обмен текстом недоступен.', 'Text sharing is unavailable.'],
  timeout: ['Превышено время ожидания ответа компьютера.', 'The PC did not respond in time.'],
  network_error: ['Компьютер недоступен. Проверьте соединение.', 'PC unavailable. Check your connection.'],
};

/** Present a localized response for known errors without exposing raw server diagnostics. */
export function friendlyMessage(status: number, code: string): string {
  if (Object.hasOwn(messages, code)) return text(...messages[code]);
  switch (status) {
    case 400: return text('Некорректный запрос.', 'Invalid request.');
    case 401: return text('Подключение к компьютеру истекло. Подключитесь повторно.', 'Session expired. Reconnect to the PC.');
    case 403: return text('Недостаточно разрешений. Разрешите доступ на компьютере.', 'Permission denied. Grant access on the PC.');
    case 404: return text('Не найдено.', 'Not found.');
    case 409: return text('Операция недоступна в текущем состоянии.', 'This action is currently unavailable.');
    case 410: return text('Срок действия запроса истёк.', 'The request has expired.');
    case 413: return text('Файл слишком большой.', 'The file is too large.');
    case 429: return text('Слишком много запросов. Повторите позже.', 'Too many requests. Try again later.');
    case 500: return text('Внутренняя ошибка сервера.', 'Internal server error.');
    case 503: return text('Служба временно недоступна.', 'Service temporarily unavailable.');
    default: return text(`Ошибка ${status}`, `Error ${status}`);
  }
}

async function toApiError(response: Response): Promise<ApiError> {
  let code = `http_${response.status}`;
  let correlationId: string | undefined;
  let transferLimit: number | undefined;
  try {
    const body = await response.json();
    if (typeof body.type === 'string') code = body.type;
    correlationId = body.correlationId ?? body.traceId;
    if (code === 'transfer_limit' && Number.isSafeInteger(body.limit) && body.limit > 0) transferLimit = body.limit;
  } catch { /* non-JSON error */ }
  if (response.status === 401) unauthorizedHandler?.();
  return new ApiError(response.status, code, friendlyMessage(response.status, code), correlationId, transferLimit);
}

async function fetchResponse<T>(
  path: string, init: RequestInit, timeoutMs: number, read: (response: Response, renew: () => void) => Promise<T>,
): Promise<T> {
  const controller = new AbortController();
  const cancel = () => controller.abort();
  if (init.signal?.aborted) cancel();
  else init.signal?.addEventListener('abort', cancel, { once: true });
  let timeout = setTimeout(cancel, timeoutMs);
  const renew = () => { clearTimeout(timeout); timeout = setTimeout(cancel, timeoutMs); };
  const headers = new Headers(init.headers);
  if (init.body !== undefined && init.body !== null
    && !(typeof FormData !== 'undefined' && init.body instanceof FormData)
    && !(typeof Blob !== 'undefined' && init.body instanceof Blob)
    && !headers.has('Content-Type')) {
    headers.set('Content-Type', 'application/json');
  }
  try {
    const response = await fetch(path, {
      ...init,
      headers,
      credentials: 'same-origin',
      signal: controller.signal,
    });
    if (!response.ok) throw await toApiError(response);
    // Keep timeout and cancellation active through the entire body, including JPEG frames.
    return await read(response, renew);
  } catch (error) {
    if (controller.signal.aborted) {
      throw new ApiError(0, 'timeout', friendlyMessage(0, 'timeout'));
    }
    if (error instanceof ApiError) throw error;
    throw new ApiError(0, 'network_error', friendlyMessage(0, 'network_error'));
  } finally {
    clearTimeout(timeout);
    init.signal?.removeEventListener('abort', cancel);
  }
}

async function request<T>(path: string, init?: RequestInit, timeoutMs = DEFAULT_TIMEOUT_MS): Promise<T> {
  return fetchResponse(BASE + path, init ?? {}, timeoutMs, async response =>
    response.status === 204 ? undefined as T : response.json() as Promise<T>);
}

export const api = {
  get: <T>(path: string, signal?: AbortSignal) => request<T>(path, { signal }),
  post: <T>(path: string, body?: unknown, timeoutMs?: number, signal?: AbortSignal) =>
    request<T>(path, { method: 'POST', body: body !== undefined ? JSON.stringify(body) : undefined, signal }, timeoutMs),
  put: <T>(path: string, body?: unknown) =>
    request<T>(path, { method: 'PUT', body: body !== undefined ? JSON.stringify(body) : undefined }),
  delete: <T>(path: string) => request<T>(path, { method: 'DELETE' }),
};

export type DesktopPoint = { x: number; y: number };
export type DesktopMonitor = { id: string; width: number; height: number; primary: boolean };
export type DesktopFrame = {
  image: Blob | null; width: number; height: number; cursor: DesktopPoint | null;
  frameId?: string; monitor?: string; stream?: boolean;
};
type FrameOptions = { monitor?: string; quality?: number; since?: string };

export function desktopMonitors(signal: AbortSignal) {
  return request<DesktopMonitor[]>('/desktop/monitors', {
    cache: 'no-store', signal, headers: { 'X-CovenPad-Desktop': '1' },
  }, 8_000);
}

export async function desktopFrame(signal: AbortSignal, maxEdge: number, options: FrameOptions = {}): Promise<DesktopFrame | 'throttled' | null> {
  const query = new URLSearchParams({ maxEdge: String(maxEdge) });
  if (options.monitor) query.set('monitor', options.monitor);
  if (options.quality) query.set('quality', String(options.quality));
  if (options.since) query.set('since', options.since);
  return fetchResponse<DesktopFrame | 'throttled' | null>(`${BASE}/desktop/frame?${query}`, {
    cache: 'no-store', signal, headers: { 'X-CovenPad-Desktop': '1' },
  }, 8_000, async response => {
    if (response.status === 204 && response.headers.get('X-CovenPad-Throttled') === '1') return 'throttled';
    const frameId = response.headers.get('X-CovenPad-Frame-Id') ?? undefined;
    const monitor = response.headers.get('X-CovenPad-Monitor') ?? undefined;
    if (response.status === 204 && (!frameId || frameId !== options.since)) return null;
    const width = Number(response.headers.get('X-CovenPad-Width'));
    const height = Number(response.headers.get('X-CovenPad-Height'));
    if (!(width > 0 && height > 0)) {
      throw new ApiError(409, 'desktop_version', text('Обновите CovenPad на ПК для работы с тачпадом.', 'Update CovenPad on your PC to use the trackpad.'));
    }
    const x = Number(response.headers.get('X-CovenPad-Cursor-X') ?? -1);
    const y = Number(response.headers.get('X-CovenPad-Cursor-Y') ?? -1);
    const cursor = x >= 0 && x < width && y >= 0 && y < height ? { x, y } : null;
    const stream = response.headers.get('X-CovenPad-Frame-Stream') === '1';
    return { image: response.status === 204 ? null : await response.blob(), width, height, cursor, frameId, monitor, stream };
  });
}

export function desktopFrames(signal: AbortSignal, maxEdge: number, options: Required<FrameOptions> & { fps: 30 | 60 },
  receive: FrameHandler) {
  const { monitor, quality, since, fps } = options;
  const query = new URLSearchParams({ monitor, maxEdge: String(maxEdge), quality: String(quality), fps: String(fps), since });
  return fetchResponse(`${BASE}/desktop/stream?${query}`, {
    cache: 'no-store', signal, headers: { 'X-CovenPad-Desktop': '1' },
  }, 8_000, (response, renew) => readFrameStream(response, since, receive, renew));
}

export type PointerAction = 'move' | 'left' | 'right' | 'double' | 'wheel' | 'down' | 'hold' | 'up';
export type PointerCommand = {
  action: PointerAction; monitor?: string; dragId?: string; wheel?: number;
} & (DesktopPoint | { dx: number; dy: number });

export function desktopPointer(command: PointerCommand, signal: AbortSignal) {
  return request<void>('/desktop/pointer', {
    method: 'POST', keepalive: command.action === 'up', headers: { 'X-CovenPad-Desktop': '1' },
    body: JSON.stringify(command), signal,
  }, 3_000);
}

export const keyboardKeys = ['Enter', 'Backspace', 'Escape', 'Tab', 'Delete', 'ArrowLeft', 'ArrowUp', 'ArrowDown', 'ArrowRight'] as const;
export const keyboardShortcuts = ['Ctrl+A', 'Ctrl+X', 'Ctrl+C', 'Ctrl+V', 'Ctrl+Z', 'Ctrl+Y'] as const;
export const maxKeyboardText = 256;
export type DesktopKey = typeof keyboardKeys[number] | typeof keyboardShortcuts[number];
export type KeyboardCommand = { text: string } | { key: DesktopKey };
export type KeyboardRequest = KeyboardCommand & { monitor: string };

export function desktopKeyboard(command: KeyboardRequest, signal: AbortSignal) {
  return request<void>('/desktop/keyboard', {
    method: 'POST', headers: { 'X-CovenPad-Desktop': '1' },
    body: JSON.stringify(command), signal,
  }, 3_000);
}

/** XHR exposes upload progress in Safari, including progress within a single large chunk. */
export function uploadChunk(transferId: string, chunkIndex: number, blob: Blob,
  signal: AbortSignal, progress: (bytes: number) => void): Promise<void> {
  return new Promise((resolve, reject) => {
    signal.throwIfAborted();
    const xhr = new XMLHttpRequest();
    const cancel = () => xhr.abort();
    xhr.open('PUT', `${BASE}/transfers/${encodeURIComponent(transferId)}/chunks/${chunkIndex}`);
    xhr.setRequestHeader('Content-Type', 'application/octet-stream');
    xhr.timeout = CHUNK_TIMEOUT_MS;
    xhr.upload.onprogress = e => progress(Math.min(e.loaded, blob.size));
    xhr.onload = () => {
      if (xhr.status >= 200 && xhr.status < 300) resolve();
      else if (xhr.status >= 400 && xhr.status <= 599)
        void toApiError(new Response(xhr.responseText, { status: xhr.status })).then(reject, reject);
      else reject(new ApiError(0, 'network_error', text('Нет связи с ПК.', 'No connection to the PC.')));
    };
    xhr.onerror = xhr.ontimeout = () => reject(new ApiError(0, 'network_error',
      text('Прервано соединение с компьютером.', 'Connection to the PC was interrupted.')));
    xhr.onabort = () => reject(new DOMException('Aborted', 'AbortError'));
    xhr.onloadend = () => signal.removeEventListener('abort', cancel);
    signal.addEventListener('abort', cancel, { once: true });
    xhr.send(blob);
  });
}
