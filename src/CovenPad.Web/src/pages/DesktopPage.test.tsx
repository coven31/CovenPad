// @vitest-environment jsdom
// @vitest-environment-options {"url":"https://covenpad.test/desktop"}
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { useAuthStore } from '../stores/authStore';
import { ApiError, desktopFrame, desktopFrames, desktopKeyboard, desktopMonitors, desktopPointer } from '../services/apiClient';
import { usePreferences } from '../stores/preferences';
import { screenPoint } from '../services/desktop';
import DesktopPage from './DesktopPage';

vi.mock('../services/apiClient', async importOriginal => ({
  ...await importOriginal<typeof import('../services/apiClient')>(),
  desktopFrame: vi.fn(),
  desktopFrames: vi.fn(),
  desktopMonitors: vi.fn(),
  desktopPointer: vi.fn(),
  desktopKeyboard: vi.fn(),
}));

describe('DesktopPage', () => {
  const rect = new DOMRect(10, 30, 320, 180);
  const frame = { image: new Blob(['test']), width: 1600, height: 900, cursor: { x: 800, y: 450 } };
  const commands = () => vi.mocked(desktopPointer).mock.calls.map(([command]) => command);
  const pointer = (node: HTMLElement, type: string, clientX: number, clientY: number, id = 1) => {
    node.setPointerCapture = vi.fn();
    const event = new MouseEvent(type, { bubbles: true, clientX, clientY });
    Object.assign(event, { isPrimary: id === 1, pointerId: id });
    fireEvent(node, event);
  };
  async function connect() {
    render(<DesktopPage />);
    fireEvent.click(screen.getByText('Подключиться'));
    return await screen.findByAltText('Экран компьютера');
  }
  beforeEach(() => {
    vi.stubGlobal('innerWidth', 320);
    vi.stubGlobal('innerHeight', 640);
    useAuthStore.setState({ permissions: ['DesktopControl'] });
    usePreferences.setState({ quality: 75, fps: 5, language: 'ru' });
    vi.mocked(desktopMonitors).mockResolvedValue([{ id: 'main', width: 1600, height: 900, primary: true },
      { id: 'side', width: 1080, height: 1920, primary: false }]);
    vi.mocked(desktopFrame).mockResolvedValue(frame);
    vi.mocked(desktopPointer).mockResolvedValue(undefined);
    vi.mocked(desktopKeyboard).mockResolvedValue(undefined);
    URL.createObjectURL = vi.fn(() => 'blob:test');
    URL.revokeObjectURL = vi.fn();
  });
  afterEach(() => { cleanup(); vi.useRealTimers(); vi.unstubAllGlobals(); vi.restoreAllMocks(); vi.clearAllMocks(); });

  it('maps taps within the displayed image and clamps the edges', () => {
    expect(screenPoint(170, 75, rect)).toEqual({ x: .5, y: .25 });
    expect(screenPoint(-10, 250, rect)).toEqual({ x: 0, y: 1 });
  });

  it('does not request screen data without permission or before the user connects', () => {
    useAuthStore.setState({ permissions: [] });
    render(<DesktopPage />);
    expect(screen.queryByText('Подключиться')).toBeNull();
    expect(desktopFrame).not.toHaveBeenCalled();
  });

  it('stops capturing and releases the image on pause', async () => {
    render(<DesktopPage />);
    expect(desktopFrame).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText('Подключиться'));
    await screen.findByAltText('Экран компьютера');
    const [signal] = vi.mocked(desktopFrame).mock.calls[0];
    fireEvent.click(screen.getByLabelText('Остановить'));
    expect(signal.aborted).toBe(true);
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:test');
    expect(screen.queryByAltText('Экран компьютера')).toBeNull();
  });

  it('discards the last frame when the phone hides the page and waits for a new tap', async () => {
    render(<DesktopPage />);
    fireEvent.click(screen.getByText('Подключиться'));
    await screen.findByAltText('Экран компьютера');
    const hidden = vi.spyOn(document, 'hidden', 'get').mockReturnValue(true);
    fireEvent(document, new Event('visibilitychange'));
    hidden.mockReturnValue(false);
    fireEvent(document, new Event('visibilitychange'));
    expect(vi.mocked(desktopFrame).mock.calls[0][0].aborted).toBe(true);
    expect(screen.queryByAltText('Экран компьютера')).toBeNull();
    expect(screen.getByText('Подключиться')).toBeTruthy();
  });

  it('stops the session if Windows removes desktop access', async () => {
    const page = render(<DesktopPage />);
    fireEvent.click(screen.getByText('Подключиться'));
    await screen.findByAltText('Экран компьютера');
    fireEvent.click(screen.getByLabelText('Развернуть'));
    act(() => useAuthStore.setState({ permissions: [] }));
    expect(vi.mocked(desktopFrame).mock.calls[0][0].aborted).toBe(true);
    expect(page.container.querySelector('.expanded')).toBeNull();
    expect(screen.queryByAltText('Экран компьютера')).toBeNull();
    expect(screen.queryByText('Подключиться')).toBeNull();
  });

  it('starts on the real cursor and sends only relative motion with each new stroke', async () => {
    const image = await connect();
    const pad = screen.getByLabelText('Поле тачпада');
    expect(screen.getByText('Тачпад').getAttribute('aria-pressed')).toBe('true');
    const cursor = document.querySelector<SVGElement>('.desktop-cursor')!;
    expect(parseFloat(cursor.style.left)).toBeCloseTo(160.1);
    pointer(image, 'pointerdown', 5, 5);
    expect(desktopPointer).not.toHaveBeenCalled();
    pointer(image, 'pointermove', 25, 16);
    pointer(image, 'pointerup', 25, 16);
    expect(parseFloat(cursor.style.left)).toBeCloseTo(180.1);
    pointer(pad, 'pointerdown', 240, 560);
    expect(commands()).toHaveLength(1);
    pointer(pad, 'pointerup', 230, 540);
    await waitFor(() => expect(commands()).toEqual([
      { action: 'move', dx: 100, dy: 55 },
      { action: 'move', dx: -50, dy: -100 },
    ]));
  });

  it('taps and all three click buttons work in place even before the first move', async () => {
    const image = await connect();
    fireEvent.click(screen.getByText('Правый клик'));
    fireEvent.click(screen.getByText('Двойной'));
    fireEvent.click(screen.getByText('Левый клик'));
    pointer(image, 'pointerdown', 25, 30);
    pointer(image, 'pointerup', 26, 29);
    const pad = screen.getByLabelText('Поле тачпада');
    pointer(pad, 'pointerdown', 220, 485);
    pointer(pad, 'pointerup', 220, 485);
    await waitFor(() => expect(commands()).toEqual(
      ['right', 'double', 'left', 'left', 'left'].map(action => ({ action, dx: 0, dy: 0 }))));
  });

  it('ignores a stale cursor during motion and takes the next physical mouse position', async () => {
    vi.useFakeTimers();
    let resolve!: (value: typeof frame) => void;
    vi.mocked(desktopFrame).mockResolvedValueOnce(frame)
      .mockImplementationOnce(() => new Promise(done => { resolve = done; }))
      .mockResolvedValue({ ...frame, cursor: { x: 310, y: 170 } });
    render(<DesktopPage />);
    await act(async () => { fireEvent.click(screen.getByText('Подключиться')); });
    const image = screen.getByAltText('Экран компьютера');
    const cursor = document.querySelector<SVGElement>('.desktop-cursor')!;
    await act(async () => { await vi.advanceTimersByTimeAsync(200); });
    pointer(image, 'pointerdown', 5, 5);
    pointer(image, 'pointerup', 25, 16);
    await act(async () => { resolve(frame); });
    expect(parseFloat(cursor.style.left)).toBeCloseTo(180.1);
    await act(async () => { await vi.advanceTimersByTimeAsync(200); });
    expect(parseFloat(cursor.style.left)).toBeCloseTo(62.1);
    expect(commands()).toHaveLength(1);
  });

  it('sums moves during slow requests and delivers the final displacement before the click', async () => {
    let release!: () => void;
    vi.mocked(desktopPointer).mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
    const image = await connect();
    pointer(image, 'pointerdown', 50, 50);
    pointer(image, 'pointermove', 60, 50);
    pointer(image, 'pointermove', 65, 50);
    pointer(image, 'pointermove', 72, 50);
    pointer(image, 'pointerup', 83, 54);
    fireEvent.click(screen.getByText('Двойной'));
    expect(commands()).toHaveLength(1);
    release();
    await waitFor(() => expect(commands()).toEqual([
      { action: 'move', dx: 50, dy: 0 },
      { action: 'move', dx: 115, dy: 20 },
      { action: 'double', dx: 0, dy: 0 },
    ]));
  });

  it('handles a touch button release once, with or without a synthesized click', async () => {
    await connect();
    const button = screen.getByText('Правый клик');
    button.getBoundingClientRect = () => rect;
    const touch = (type: string, clientX = 25) => {
      const event = new MouseEvent(type, { bubbles: true, clientX, clientY: 75 });
      Object.assign(event, { isPrimary: true, pointerType: 'touch', pointerId: 2 });
      fireEvent(button, event);
    };
    touch('pointerdown');
    touch('pointerup');
    expect(commands()).toHaveLength(1);
    fireEvent.click(button, { detail: 1 });
    touch('pointerdown');
    touch('pointerup', 500);
    touch('pointerdown');
    touch('pointerup');
    await act(async () => {});
    expect(commands().map(c => c.action)).toEqual(['right', 'right']);
  });

  it('supports direct touches on the image while the separate pad stays relative', async () => {
    const image = await connect();
    image.getBoundingClientRect = () => rect;
    fireEvent.click(screen.getByText('Касание'));
    pointer(image, 'pointerdown', 10, 75);
    pointer(image, 'pointerup', 170, 75);
    pointer(image, 'pointerdown', 90, 75);
    pointer(image, 'pointerup', 90, 75);
    const pad = screen.getByLabelText('Поле тачпада');
    pointer(pad, 'pointerdown', 240, 560);
    pointer(pad, 'pointerup', 230, 560);
    await waitFor(() => expect(commands()).toEqual([
      { x: .5, y: .25, action: 'move' }, { x: .25, y: .25, action: 'left' }, { dx: -50, dy: 0, action: 'move' },
    ]));
  });

  it('zooms around the cursor, follows it and resets to fit without moving Windows', async () => {
    const image = await connect();
    fireEvent.click(screen.getByLabelText('Увеличить'));
    fireEvent.click(screen.getByLabelText('Увеличить'));
    expect(image.style.width).toBe('640px');
    const original = image.style.transform;
    expect(original).not.toBe('translate(0px, 0px)');
    expect(desktopPointer).not.toHaveBeenCalled();
    pointer(image, 'pointerdown', 20, 70);
    pointer(image, 'pointerup', 250, 70);
    expect(commands()).toEqual([{ action: 'move', dx: 575, dy: 0 }]);
    expect(image.style.transform).not.toBe(original);
    fireEvent.click(screen.getByLabelText('Вписать экран'));
    expect(image.style.width).toBe('320px');
    expect(image.style.transform).toBe('translate(0px, 0px)');
  });

  it('cancels the mouse gesture for a pinch, cancellation or rotation', async () => {
    const image = await connect();
    pointer(image, 'pointerdown', 20, 70);
    pointer(image, 'pointercancel', 20, 70);
    pointer(image, 'pointerup', 20, 70);
    pointer(image, 'pointerdown', 20, 70);
    pointer(image, 'pointerdown', 70, 70, 2);
    const touches = (x: number) => [{ clientX: 20, clientY: 70 }, { clientX: x, clientY: 70 }];
    fireEvent.touchStart(image, { touches: touches(70) });
    fireEvent.touchMove(image, { touches: touches(120) });
    fireEvent.touchEnd(image);
    pointer(image, 'pointerup', 20, 70);
    expect(image.style.width).toBe('640px');
    pointer(image, 'pointerdown', 20, 70);
    vi.stubGlobal('innerWidth', 844);
    vi.stubGlobal('innerHeight', 390);
    fireEvent(window, new Event('resize'));
    pointer(image, 'pointerup', 20, 70);
    expect(screen.queryByLabelText('Поле тачпада')).toBeNull();
    expect(desktopPointer).not.toHaveBeenCalled();
  });

  it('does not click on an unseen monitor, but can relocate using direct touch', async () => {
    vi.mocked(desktopFrame).mockResolvedValue({ ...frame, cursor: null });
    const image = await connect();
    image.getBoundingClientRect = () => rect;
    fireEvent.click(screen.getByText('Левый клик'));
    pointer(image, 'pointerdown', 170, 75);
    pointer(image, 'pointerup', 170, 75);
    expect(desktopPointer).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText('Касание'));
    pointer(image, 'pointerdown', 170, 75);
    pointer(image, 'pointerup', 170, 75);
    expect(commands()).toEqual([{ action: 'left', x: .5, y: .25 }]);
  });

  it('distinguishes a two-finger scroll from a pinch and never clicks on lift', async () => {
    const image = await connect();
    const touches = (y: number) => [{ clientX: 20, clientY: y }, { clientX: 70, clientY: y + 1 }];
    pointer(image, 'pointerdown', 20, 70);
    fireEvent.touchStart(image, { touches: touches(70) });
    fireEvent.touchMove(image, { touches: touches(30) });
    fireEvent.touchEnd(image);
    pointer(image, 'pointerup', 20, 30);
    expect(commands()).toEqual([{ action: 'wheel', wheel: -240, dx: 0, dy: 0 }]);
    expect(image.style.width).toBe('320px');
  });

  it('sends an ordered drag with one release and no click, even on pointer cancellation', async () => {
    const image = await connect();
    vi.useFakeTimers();
    pointer(image, 'pointerdown', 20, 70);
    await act(async () => vi.advanceTimersByTimeAsync(500).then(() => {}));
    const id = commands()[0].dragId;
    expect(id).toBeTruthy();
    expect(screen.getByText('Перетаскивание')).toBeTruthy();
    pointer(image, 'pointermove', 30, 70);
    pointer(image, 'pointercancel', 30, 70);
    pointer(image, 'pointerup', 30, 70);
    await act(async () => {});
    expect(commands().map(c => [c.action, c.dragId])).toEqual([['down', id], ['move', id], ['up', id]]);
  });

  it('releases drag on pagehide independently of the aborted frame request', async () => {
    const image = await connect();
    vi.useFakeTimers();
    pointer(image, 'pointerdown', 30, 80);
    await act(async () => vi.advanceTimersByTimeAsync(1200).then(() => {}));
    fireEvent(window, new Event('pagehide'));
    expect(commands().map(c => c.action)).toEqual(['down', 'hold', 'up']);
    expect(vi.mocked(desktopPointer).mock.calls.at(-1)?.[1].aborted).toBe(false);
    expect(vi.mocked(desktopFrame).mock.calls[0][0].aborted).toBe(true);
  });

  it('wakes an idle stream on input and settings changes without overlapping requests', async () => {
    vi.useFakeTimers();
    vi.spyOn(performance, 'now').mockImplementation(() => Date.now());
    const still = { ...frame, frameId: 'same', image: null };
    vi.mocked(desktopFrame).mockResolvedValueOnce({ ...frame, frameId: 'same' }).mockResolvedValue(still);
    render(<DesktopPage />);
    await act(async () => { fireEvent.click(screen.getByText('Подключиться')); });
    const advance = async (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
    await advance(2500);
    expect(desktopFrame).toHaveBeenCalledTimes(12);
    await advance(250);
    expect(desktopFrame).toHaveBeenCalledTimes(12);
    fireEvent.click(screen.getByText('Правый клик'));
    await advance(5);
    expect(desktopFrame).toHaveBeenCalledTimes(13);
    let release!: (value: typeof still) => void;
    vi.mocked(desktopFrame).mockImplementationOnce(() => new Promise(resolve => { release = resolve; }));
    act(() => usePreferences.setState({ quality: 45, fps: 15 }));
    await advance(75);
    expect(desktopFrame).toHaveBeenCalledTimes(14);
    expect(vi.mocked(desktopFrame).mock.calls.at(-1)?.[2]).toMatchObject({ quality: 45, since: 'same' });
    fireEvent.click(screen.getByText('Левый клик'));
    await advance(1500);
    expect(desktopFrame).toHaveBeenCalledTimes(14);
    await act(async () => { release(still); });
    await advance(2);
    expect(desktopFrame).toHaveBeenCalledTimes(15);
  });

  it.each([30, 60] as const)('paces %i FPS without timer drift or parallel frame requests', async fps => {
    vi.useFakeTimers();
    vi.spyOn(performance, 'now').mockImplementation(() => Date.now());
    usePreferences.setState({ fps });
    render(<DesktopPage />);
    await act(async () => { fireEvent.click(screen.getByText('Подключиться')); });
    await act(async () => { await vi.advanceTimersByTimeAsync(999); });
    expect(desktopFrame).toHaveBeenCalledTimes(fps);
    vi.mocked(desktopFrame).mockImplementationOnce(() => new Promise(() => {}));
    await act(async () => { await vi.advanceTimersByTimeAsync(1000); });
    expect(desktopFrame).toHaveBeenCalledTimes(fps + 1);
    fireEvent.click(screen.getByLabelText('Остановить'));
    expect(vi.mocked(desktopFrame).mock.calls.at(-1)?.[0].aborted).toBe(true);
  });

  it('keeps the image during a run of busy capture slots and still clears it after sustained loss', async () => {
    vi.useFakeTimers();
    vi.spyOn(performance, 'now').mockImplementation(() => Date.now());
    usePreferences.setState({ fps: 60 });
    vi.mocked(desktopFrame).mockResolvedValueOnce(frame).mockResolvedValue('throttled');
    render(<DesktopPage />);
    await act(async () => { fireEvent.click(screen.getByText('Подключиться')); });
    await act(async () => { await vi.advanceTimersByTimeAsync(500); });
    expect(screen.getByAltText('Экран компьютера')).toBeTruthy();
    expect(URL.revokeObjectURL).not.toHaveBeenCalled();
    await act(async () => { await vi.advanceTimersByTimeAsync(600); });
    expect(screen.queryByAltText('Экран компьютера')).toBeNull();
    expect(URL.revokeObjectURL).toHaveBeenCalledOnce();
  });

  it('falls back to single requests when the stream fails and aborts active decoding on pagehide', async () => {
    usePreferences.setState({ fps: 60 });
    vi.mocked(desktopFrame).mockResolvedValue({ ...frame, frameId: 'original', monitor: 'main', stream: true });
    vi.mocked(desktopFrames).mockRejectedValueOnce(new Error('Unavailable'))
      .mockImplementationOnce(async (_, __, ___, receive) => {
        await receive({ frameId: 'new', image: frame.image, cursor: null });
      });
    const drawImage = vi.fn(), close = vi.fn();
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({ drawImage } as unknown as CanvasRenderingContext2D);
    let decode!: () => void;
    vi.stubGlobal('createImageBitmap', vi.fn(() => new Promise(resolve => {
      decode = () => resolve({ width: 960, height: 540, close });
    })));
    await connect();
    await waitFor(() => expect(vi.mocked(desktopFrame).mock.calls.length).toBeGreaterThan(2));
    expect(desktopFrames).toHaveBeenCalledOnce();
    act(() => usePreferences.setState({ fps: 30, quality: 45 }));
    await waitFor(() => expect(createImageBitmap).toHaveBeenCalledOnce());
    const [signal, , settings] = vi.mocked(desktopFrames).mock.calls[1];
    expect(settings).toMatchObject({ fps: 30, quality: 45, monitor: 'main', since: 'original' });
    fireEvent(window, new Event('pagehide'));
    expect(signal.aborted).toBe(true);
    await act(async () => { decode(); });
    expect(drawImage).not.toHaveBeenCalled();
    expect(close).toHaveBeenCalledOnce();
    expect(screen.queryByAltText('Экран компьютера')).toBeNull();
  });

  it('keeps refreshing single JPEGs and retries a stalled stream without a settings change', async () => {
    vi.useFakeTimers();
    vi.spyOn(performance, 'now').mockImplementation(() => Date.now());
    usePreferences.setState({ fps: 30 });
    vi.mocked(desktopFrame).mockResolvedValue({ ...frame, frameId: 'original', monitor: 'main', stream: true });
    vi.mocked(desktopFrames).mockRejectedValueOnce(new Error('Decode stalled'))
      .mockRejectedValueOnce(new Error('Slow network')).mockImplementationOnce(() => new Promise(() => {}));
    vi.stubGlobal('createImageBitmap', vi.fn());
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({} as CanvasRenderingContext2D);
    render(<DesktopPage />);
    await act(async () => { fireEvent.click(screen.getByText('Подключиться')); });
    const advance = async (ms: number) => act(async () => { await vi.advanceTimersByTimeAsync(ms); });
    await advance(2900);
    expect(desktopFrames).toHaveBeenCalledOnce();
    expect(vi.mocked(desktopFrame).mock.calls.length).toBeGreaterThan(70);
    await advance(5850);
    expect(desktopFrames).toHaveBeenCalledTimes(2);
    await advance(600);
    expect(desktopFrames).toHaveBeenCalledTimes(3);
    expect(screen.getByAltText('Экран компьютера')).toBeTruthy();
    fireEvent.click(screen.getByLabelText('Остановить'));
    expect(vi.mocked(desktopFrames).mock.calls.at(-1)?.[0].aborted).toBe(true);
  });

  async function keyboard() {
    vi.mocked(desktopFrame).mockResolvedValue({ ...frame, monitor: 'main' });
    await connect();
    expect(screen.queryByLabelText('Клавиатура')).toBeNull();
    act(() => useAuthStore.setState({ permissions: ['DesktopControl', 'DesktopKeyboard'] }));
    fireEvent.click(screen.getByLabelText('Клавиатура'));
    const input = screen.getByRole('textbox') as HTMLInputElement;
    expect(document.activeElement).toBe(input);
    return input;
  }

  it('only sends committed Unicode, handles deletion and rejects multi-line and oversized paste', async () => {
    const input = await keyboard();
    const initial = input.value;
    fireEvent.compositionStart(input);
    fireEvent.input(input, { target: { value: 'П' }, isComposing: true });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(desktopKeyboard).not.toHaveBeenCalled();
    fireEvent.compositionEnd(input, { data: 'Привет 🌍' });
    fireEvent.input(input, { inputType: 'insertFromComposition', target: { value: 'Привет 🌍' } });
    expect(input.value).toBe(initial);
    fireEvent.input(input, { inputType: 'deleteContentBackward', target: { value: '' } });
    fireEvent.keyDown(input, { key: 'Tab' });
    fireEvent.keyDown(input, { key: 'a', ctrlKey: true });
    const paste = (value: string) => fireEvent.paste(input, { clipboardData: { getData: () => value } });
    paste('a\nb');
    expect(screen.getByRole('alert').textContent).toContain('256');
    paste('c'.repeat(257));
    paste('English');
    await waitFor(() => expect(desktopKeyboard).toHaveBeenCalledTimes(5));
    expect(vi.mocked(desktopKeyboard).mock.calls.map(([command]) => command)).toEqual([
      { monitor: 'main', text: 'Привет 🌍' }, { monitor: 'main', key: 'Backspace' },
      { monitor: 'main', key: 'Tab' }, { monitor: 'main', key: 'Ctrl+A' }, { monitor: 'main', text: 'English' },
    ]);
    expect(screen.queryByRole('alert')).toBeNull();
    expect(input.value).toBe(initial);
  });

  it('aborts pending input and discards queued keys on keyboard revocation without losing the desktop', async () => {
    let done!: () => void;
    vi.mocked(desktopKeyboard).mockImplementationOnce(() => new Promise(resolve => { done = resolve; }));
    const input = await keyboard();
    fireEvent.keyDown(input, { key: 'ArrowRight' });
    fireEvent.keyDown(input, { key: 'Enter' });
    act(() => useAuthStore.setState({ permissions: ['DesktopControl'] }));
    expect(vi.mocked(desktopKeyboard).mock.calls[0][1].aborted).toBe(true);
    act(() => useAuthStore.setState({ permissions: ['DesktopControl', 'DesktopKeyboard'] }));
    await act(async () => { done(); });
    expect(desktopKeyboard).toHaveBeenCalledOnce();
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(screen.getByAltText('Экран компьютера')).toBeTruthy();
  });

  it('awaits the focus click and drops the remaining keystrokes on a window conflict', async () => {
    let clicked!: () => void;
    vi.mocked(desktopPointer).mockImplementationOnce(() => new Promise(resolve => { clicked = resolve; }));
    vi.mocked(desktopKeyboard).mockRejectedValueOnce(new ApiError(409, 'keyboard_unavailable', 'Check the window'));
    const input = await keyboard();
    const image = screen.getByAltText('Экран компьютера');
    pointer(image, 'pointerdown', 80, 80);
    pointer(image, 'pointerup', 80, 80);
    fireEvent.input(input, { target: { value: 'test' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    expect(desktopKeyboard).not.toHaveBeenCalled();
    await act(async () => { clicked(); });
    expect(screen.getByRole('alert').textContent).toBe('Check the window');
    expect(desktopKeyboard).toHaveBeenCalledOnce();
    expect(screen.getByAltText('Экран компьютера')).toBeTruthy();
    fireEvent.click(screen.getByLabelText('Закрыть клавиатуру'));
    expect(screen.queryByRole('textbox')).toBeNull();
  });

  it('disables typing alone when a keyboard denial arrives before the permission notification', async () => {
    const check = vi.spyOn(useAuthStore.getState(), 'checkSession').mockResolvedValue(true);
    vi.mocked(desktopKeyboard).mockRejectedValueOnce(new ApiError(403, 'forbidden', 'Denied'));
    const input = await keyboard();
    fireEvent.input(input, { target: { value: 'typing' } });
    fireEvent.keyDown(input, { key: 'Enter' });
    await waitFor(() => expect(screen.queryByRole('textbox')).toBeNull());
    expect(desktopKeyboard).toHaveBeenCalledOnce();
    expect(check).toHaveBeenCalledOnce();
    expect(screen.queryByLabelText('Клавиатура')).toBeNull();
    expect(screen.getByAltText('Экран компьютера')).toBeTruthy();
    fireEvent.click(screen.getByText('Левый клик'));
    expect(desktopPointer).toHaveBeenCalledOnce();
  });

  it('ends a drag when the selected monitor disappears and discards the old image', async () => {
    vi.useFakeTimers();
    vi.mocked(desktopFrame).mockResolvedValueOnce({ ...frame, monitor: 'main' }).mockResolvedValue(null);
    render(<DesktopPage />);
    await act(async () => { fireEvent.click(screen.getByText('Подключиться')); });
    pointer(screen.getByAltText('Экран компьютера'), 'pointerdown', 30, 80);
    await act(async () => { await vi.advanceTimersByTimeAsync(700); });
    expect(commands().map(c => [c.action, c.monitor])).toEqual([['down', 'main'], ['up', 'main']]);
    expect(screen.queryByAltText('Экран компьютера')).toBeNull();
    expect(URL.revokeObjectURL).toHaveBeenCalledOnce();
    expect(screen.getByText(/Проверьте выбранный монитор/)).toBeTruthy();
  });

  it('honors permission denial from the monitor list while a frame is still loading', async () => {
    vi.mocked(desktopFrame).mockImplementationOnce(() => new Promise(() => {}));
    vi.mocked(desktopMonitors).mockRejectedValueOnce(new ApiError(403, 'forbidden', 'Denied'));
    const check = vi.spyOn(useAuthStore.getState(), 'checkSession').mockResolvedValue(false);
    render(<DesktopPage />);
    fireEvent.click(screen.getByText('Подключиться'));
    expect((await screen.findByRole('alert')).textContent).toBe('Denied');
    expect(vi.mocked(desktopFrame).mock.calls[0][0].aborted).toBe(true);
    expect(check).toHaveBeenCalledOnce();
  });

  it('changes monitors and persisted picture options and keeps the selected display on every action', async () => {
    await connect();
    fireEvent.click(screen.getByLabelText('Изображение'));
    fireEvent.click(screen.getByText('10 FPS'));
    fireEvent.click(screen.getByText('Чёткое'));
    fireEvent.click(screen.getByText('1080 × 1920'));
    fireEvent.click(screen.getByText('Готово'));
    await screen.findByAltText('Экран компьютера');
    expect(vi.mocked(desktopFrame).mock.calls[0][0].aborted).toBe(true);
    expect(vi.mocked(desktopFrame).mock.calls.at(-1)?.[2]).toMatchObject({ monitor: 'side', quality: 90 });
    expect(usePreferences.getState().fps).toBe(10);
    fireEvent.click(screen.getByText('Левый клик'));
    expect(commands()[0].monitor).toBe('side');
    fireEvent.click(screen.getByLabelText('Развернуть'));
    expect(screen.queryByLabelText('Поле тачпада')).toBeNull();
    fireEvent.click(screen.getByLabelText('Показать или скрыть панель'));
    expect(screen.queryByLabelText('Поле тачпада')).toBeTruthy();
  });
});
