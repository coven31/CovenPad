import { expect, test, type Page } from '@playwright/test';
import { fits, phone, picture, secureOrigin, touchPair } from './phone';
import type { PointerCommand } from '../src/services/apiClient';

const monitors = [
  { id: 'display_A', primary: true, width: 1920, height: 1080 },
  { id: 'display_B', primary: false, width: 1080, height: 1920 },
];

/** Generate a JPEG inside the isolated test browser. No screen capture API is involved. */
async function sample(page: Page, portrait: boolean) {
  const uri = await page.evaluate(vertical => {
    const canvas = document.createElement('canvas');
    const w = canvas.width = vertical ? 720 : 1280;
    const h = canvas.height = vertical ? 1280 : 720;
    const ctx = canvas.getContext('2d')!;
    ctx.save();
    ctx.scale(w / 1280, h / 720);
    const sky = ctx.createLinearGradient(0, 0, 600, 730);
    sky.addColorStop(0, '#36326e');
    sky.addColorStop(.55, '#af78ab');
    sky.addColorStop(1, '#ffc187');
    ctx.fillStyle = sky;
    ctx.fillRect(0, 0, 1280, 720);
    ctx.fillStyle = '#ffdbab';
    ctx.beginPath();
    ctx.ellipse(942, 250, 96, 96 * (w / 1280) / (h / 720), 0, 0, 2 * Math.PI);
    ctx.fill();
    const layers = ['#7a5a92', '#503d7c', '#302e65', '#202449', '#151b3d'];
    layers.forEach((color, i) => {
      ctx.fillStyle = color;
      ctx.beginPath();
      ctx.moveTo(0, 720);
      for (let x = 0; x <= 1280; x += 16) {
        ctx.lineTo(x, 336 + 65 * i + Math.cos(x / 180 + i) * 55 + Math.sin(x / 98 - i * 2) * 32 + Math.sin(x / 24) * 4);
      }
      ctx.lineTo(1280, 720);
      ctx.fill();
    });
    const panel = (x: number, y: number, width: number, height: number, color: string, r = 18) => {
      ctx.fillStyle = color;
      ctx.beginPath();
      ctx.roundRect(x, y, width, height, r);
      ctx.fill();
    };
    ctx.restore();
    ctx.save();
    if (vertical) ctx.translate(-64, 322);
    ctx.shadowColor = '#11122d66';
    ctx.shadowBlur = 35;
    ctx.shadowOffsetY = 12;
    panel(136, 104, 575, 446, '#f7f6fc');
    ctx.shadowColor = 'transparent';
    const text = (value: string, x: number, y: number, px: number, color = '#202449') => {
      ctx.font = `600 ${px}px Segoe UI, sans-serif`;
      ctx.fillStyle = color;
      ctx.fillText(value, x, y);
    };
    text('CovenPad', 172, 171, 37);
    text('DEMO', 603, 164, 18, '#636986');
    ['Coastline.jpg', 'Travel notes.pdf', 'Road trip.mov'].forEach((value, i) => {
      const y = 206 + i * 106;
      panel(166, y, 515, 88, i === 1 ? '#e5e0ff' : '#ebeef7', 12);
      panel(188, y + 16, 54, 56, ['#ba70ad', '#6554da', '#357da6'][i], 9);
      text(['JPG', 'PDF', 'MOV'][i], 194, y + 50, 17, '#ffffff');
      text(value, 267, y + 53, 26);
    });
    ctx.restore();
    panel(0, h - 61, w, 61, '#101632bf', 0);
    ['#6285e8', '#dda753', '#7361f2', '#4bb99a'].forEach((color, i) => panel(w / 2 - 110 + 60 * i, h - 49, 36, 36, color, 9));
    text('16:25', w - 89, h - 23, 21, '#ffffff');
    return canvas.toDataURL('image/jpeg', .94);
  }, portrait);
  return Buffer.from(uri.split(',')[1], 'base64');
}

async function desktop(page: Page, english = false) {
  const frames: URLSearchParams[] = [];
  const pointers: PointerCommand[] = [];
  const errors: string[] = [];
  const permissions = ['DesktopControl', 'DesktopKeyboard'];
  const keys: { monitor: string; key?: string; text?: string }[] = [];
  const images = [await sample(page, false), await sample(page, true)];
  page.on('pageerror', e => errors.push(e.message));
  const push = await phone(page, permissions, async (route, path) => {
    if (!path.startsWith('/desktop/')) return route.fulfill({ json: [] });
    expect(route.request().headers()['x-covenpad-desktop']).toBe('1');
    if (path === '/desktop/monitors') return route.fulfill({ json: monitors });
    if (path === '/desktop/keyboard') {
      keys.push(route.request().postDataJSON());
      return route.fulfill({ status: 204 });
    }
    if (path === '/desktop/pointer') {
      pointers.push(route.request().postDataJSON());
      return route.fulfill({ status: 204 });
    }
    expect(path).toBe('/desktop/frame');
    const q = new URL(route.request().url()).searchParams;
    frames.push(q);
    const index = q.get('monitor') === monitors[1].id ? 1 : 0;
    const monitor = monitors[index];
    const id = `ab230000-0000-4000-8000-00000000000${index}`;
    const headers = {
      'X-CovenPad-Frame-Id': id, 'X-CovenPad-Monitor': monitor.id,
      'X-CovenPad-Width': String(monitor.width), 'X-CovenPad-Height': String(monitor.height),
      'X-CovenPad-Cursor-X': String(Math.round(monitor.width * .45)), 'X-CovenPad-Cursor-Y': String(Math.round(monitor.height * .5)),
    };
    if (q.get('since') === id) return route.fulfill({ status: 204, headers });
    return route.fulfill({ body: images[index], contentType: 'image/jpeg', headers });
  }, { https: true });
  if (english) {
    await page.goto(secureOrigin + '/settings');
    await page.getByRole('button', { name: 'English' }).click();
    await page.getByRole('button', { name: 'Light' }).click();
    await page.getByRole('navigation').getByText('Screen').click();
  } else await page.goto(secureOrigin + '/desktop');
  const connect = page.getByRole('button', { name: english ? 'Connect' : 'Подключиться', exact: true });
  await expect(connect).toBeVisible();
  expect(frames).toHaveLength(0);
  await connect.click();
  const image = page.getByRole('img', { name: english ? 'Computer screen' : 'Экран компьютера' });
  await expect(image).toBeVisible();
  await expect.poll(() => image.evaluate(node => (node as HTMLImageElement).naturalWidth)).toBe(1280);
  return { frames, pointers, image, errors, permissions, push, keys };
}

test('requires HTTPS even when the paired phone has desktop permission', async ({ page }) => {
  const requests: string[] = [];
  await phone(page, ['DesktopControl'], async (route, path) => {
    requests.push(path);
    return route.fulfill({ status: 204 });
  });
  await page.goto('/desktop');
  await expect(page.getByText(/сохраните сертификат/)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Подключиться' })).toHaveCount(0);
  expect(requests).toEqual([]);
});

test('renders JPEG and cursor-only updates, changes monitors, saves FPS and image quality', async ({ page }) => {
  const { frames, image, pointers, errors } = await desktop(page);
  await expect.poll(() => frames.at(-1)?.get('since')).toBeTruthy();
  await expect(page.locator('.desktop-cursor')).toBeVisible();
  await expect(page.locator('.desktop-pad')).toBeVisible();
  await fits(page);
  await picture(page, 'screen-ru');
  await touchPair(image, false);
  await expect.poll(() => pointers[0]).toMatchObject({ action: 'wheel', wheel: -240, monitor: 'display_A' });
  await touchPair(image, true);
  await expect(page.getByRole('button', { name: 'Вписать экран' })).toHaveText('2×');
  await page.getByRole('button', { name: 'Изображение' }).click();
  const options = page.getByRole('dialog');
  await expect(options.getByText('5 FPS', { exact: true })).toHaveAttribute('aria-pressed', 'true');
  await options.getByText('30 FPS').click();
  await expect(options.getByText('30 FPS')).toHaveAttribute('aria-pressed', 'true');
  await options.getByText('60 FPS').click();
  await options.getByText('Чёткое').click();
  await picture(page, 'options-ru');
  await options.getByText('1080 × 1920').click();
  await options.getByText('Готово').click();
  await expect.poll(() => image.evaluate(node => (node as HTMLImageElement).naturalWidth)).toBe(720);
  await expect(page.getByRole('button', { name: 'Вписать экран' })).toHaveText('1×');
  await expect.poll(() => frames.at(-1)?.get('monitor')).toBe('display_B');
  expect(frames.at(-1)?.get('quality')).toBe('90');
  await page.getByRole('button', { name: 'Касание' }).click();
  await image.tap();
  await expect.poll(() => pointers.at(-1)).toMatchObject({ action: 'left', monitor: 'display_B' });
  expect(pointers).toHaveLength(2);
  await page.reload();
  await page.getByRole('button', { name: 'Подключиться' }).click();
  await expect(image).toBeVisible();
  await page.getByRole('button', { name: 'Изображение' }).click();
  await expect(options.getByText('60 FPS')).toHaveAttribute('aria-pressed', 'true');
  await expect(options.getByText('Чёткое')).toHaveAttribute('aria-pressed', 'true');
  await options.getByRole('button', { name: 'Экономия', exact: true }).click();
  await options.getByText('Готово').click();
  await expect.poll(() => frames.at(-1)?.get('quality')).toBe('45');
  expect(Number(frames.at(-1)?.get('maxEdge'))).toBeLessThanOrEqual(960);
  await expect(image).toBeVisible();
  expect(errors).toEqual([]);
});

test('types on the selected monitor and fits the keyboard controls above the iOS visual viewport edge', async ({ page }) => {
  const { keys, image, errors } = await desktop(page, true);
  const button = (name: string) => page.getByRole('button', { name, exact: true });
  await button('Display settings').tap();
  await page.getByText('1080 × 1920').tap();
  await button('Done').tap();
  await expect.poll(() => image.evaluate(node => (node as HTMLImageElement).naturalWidth)).toBe(720);
  await button('Keyboard').tap();
  const input = page.getByRole('textbox', { name: 'Type in the active window' });
  await expect(input).toBeFocused();
  await page.keyboard.insertText('Hello');
  await button('Tab').tap();
  await page.keyboard.insertText('Мир');
  await button('Escape').tap();
  await expect.poll(() => keys).toEqual([
    { monitor: 'display_B', text: 'Hello' }, { monitor: 'display_B', key: 'Tab' },
    { monitor: 'display_B', text: 'Мир' }, { monitor: 'display_B', key: 'Escape' },
  ]);
  await picture(page, 'keyboard-en');
  await button('Ctrl shortcuts').tap();
  for (const [width, height, visible] of [[320, 568, 260], [390, 844, 480], [844, 390, 155], [568, 320, 108]]) {
    await page.setViewportSize({ width, height });
    await page.evaluate(h => {
      const viewport = window.visualViewport!;
      Object.defineProperty(viewport, 'height', { configurable: true, value: h });
      Object.defineProperty(viewport, 'offsetTop', { configurable: true, value: 12 });
      viewport.dispatchEvent(new Event('resize'));
    }, visible);
    await expect.poll(() => page.locator('.desktop-keyboard').evaluate(el => {
      const box = el.getBoundingClientRect();
      return box.bottom <= window.visualViewport!.height + 12 && box.top >= 12 &&
        [...el.querySelectorAll('button')].every(b => b.scrollWidth <= b.clientWidth + 1);
    })).toBe(true);
    await expect(image).toBeVisible();
    await fits(page);
  }
  await button('Close keyboard').tap();
  await expect(input).toHaveCount(0);
  await expect(button('Display settings')).toBeVisible();
  expect(errors).toEqual([]);
});

test('drags with a heartbeat and releases on rotation and permission changes', async ({ page }) => {
  const { image, pointers, errors, permissions, push } = await desktop(page);
  const press = async () => {
    const box = (await image.boundingBox())!;
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
    await page.mouse.down();
    await expect(page.getByText('Перетаскивание')).toBeVisible();
  };
  await press();
  await expect.poll(() => pointers.some(command => command.action === 'hold')).toBe(true);
  await page.mouse.move(222, 155);
  await expect.poll(() => pointers.some(command => command.action === 'move')).toBe(true);
  await page.setViewportSize({ width: 844, height: 390 });
  await expect.poll(() => pointers.at(-1)?.action).toBe('up');
  await page.mouse.up();
  const id = pointers[0].dragId;
  expect(id).toBeTruthy();
  expect(pointers.every(command => command.dragId === id && command.monitor === 'display_A')).toBe(true);
  expect(pointers.filter(c => c.action === 'up')).toHaveLength(1);
  await expect(page.locator('.desktop-pad')).toHaveCount(0);
  await fits(page);
  await press();
  await expect.poll(() => pointers.filter(command => command.action === 'down').length).toBe(2);
  permissions.length = 0;
  await push('PermissionsChanged');
  await expect(image).toHaveCount(0);
  await expect.poll(() => pointers.filter(c => c.action === 'up').length).toBe(2);
  await page.mouse.up();
  expect(pointers.at(-1)?.dragId).not.toBe(id);
  await expect(page.getByRole('button', { name: 'Подключиться' })).toHaveCount(0);
  expect(errors).toEqual([]);
});

test('fills the iPhone viewport without native fullscreen and exits on pagehide', async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(document, 'fullscreenEnabled', { value: false }));
  const { image, errors } = await desktop(page);
  const nav = page.getByRole('navigation');
  const compact = page.locator('.desktop-live.compact');
  await page.getByRole('button', { name: 'Развернуть' }).tap();
  await expect(compact).toBeVisible();
  await expect(nav).toBeHidden();
  for (const [width, height] of [[320, 568], [568, 320], [390, 844], [844, 390]]) {
    await page.setViewportSize({ width, height });
    await expect.poll(async () => Math.round((await compact.boundingBox())?.height ?? 0)).toBe(height);
    await expect.poll(async () => Math.round((await image.boundingBox())?.width ?? 0)).toBe(Math.round(Math.min(width, height * 16 / 9)));
    await fits(page);
  }
  await picture(page, 'fullscreen-ru');
  await page.getByRole('button', { name: 'Показать или скрыть панель' }).tap();
  await expect(page.getByRole('button', { name: 'Левый клик' })).toBeVisible();
  await picture(page, 'landscape-ru');
  await page.getByRole('button', { name: 'Свернуть' }).tap();
  await expect(nav).toBeVisible();
  await page.getByRole('button', { name: 'Развернуть' }).tap();
  await page.evaluate(() => window.dispatchEvent(new Event('pagehide')));
  await expect(image).toHaveCount(0);
  await expect(nav).toBeVisible();
  await expect(page.getByRole('button', { name: 'Подключиться' })).toBeVisible();
  expect(errors).toEqual([]);
});

test('handles native fullscreen, a temporarily unavailable monitor and recovery without a stale image', async ({ page }) => {
  const { image, frames, errors } = await desktop(page, true);
  await picture(page, 'screen-en');
  await page.getByRole('button', { name: 'Display settings' }).tap();
  await expect(page.getByText('1080 × 1920')).toBeVisible();
  await picture(page, 'options-en');
  await page.getByRole('button', { name: 'Done' }).tap();
  const native = await page.evaluate(() => document.fullscreenEnabled);
  await page.getByRole('button', { name: 'Fullscreen', exact: true }).click();
  await expect(page.locator('.desktop-live.compact')).toBeVisible();
  if (native) {
    await expect.poll(() => page.evaluate(() => document.fullscreenElement?.classList.contains('desktop-live'))).toBe(true);
    await page.evaluate(() => document.exitFullscreen());
  } else await page.getByRole('button', { name: 'Exit fullscreen' }).tap();
  await expect(page.getByRole('navigation')).toBeVisible();
  await expect.poll(() => frames.at(-1)?.get('since')).toBeTruthy();
  const pattern = '**/api/v1/desktop/frame**';
  await page.route(pattern, route => route.fulfill({ status: 204 }));
  await expect(page.getByText(/Check the selected monitor/)).toBeVisible({ timeout: 8000 });
  await expect(image).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Left click' })).toBeDisabled();
  const previous = frames.length;
  await page.unroute(pattern);
  await expect(image).toBeVisible();
  expect(frames[previous].get('since')).toBeNull();
  await page.getByRole('button', { name: 'Stop' }).tap();
  await expect(image).toHaveCount(0);
  expect(errors).toEqual([]);
});
