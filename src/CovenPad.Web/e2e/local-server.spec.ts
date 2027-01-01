import { spawn } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import { createInterface } from 'node:readline';
import { resolve } from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { touchPair } from './phone';

// Each test owns a new loopback-only server, key ring and database. Do not trust its
// temporary certificate globally or keep a trace of the temporary pairing session.
test.use({ ignoreHTTPSErrors: true, trace: 'off', screenshot: 'off' });

type Owner = (command: string) => Promise<void>;

async function paired(page: Page, exercise: (owner: Owner) => Promise<void>,
  openInvite?: (origin: string, link: string) => Promise<void>) {
  test.setTimeout(60_000);
  const dll = resolve('../../tests/CovenPad.BrowserHost/bin/Release/net10.0-windows10.0.19041.0/CovenPad.BrowserHost.dll');
  const host = spawn('dotnet', [dll], { stdio: ['pipe', 'pipe', 'inherit'], windowsHide: true });
  const exited = new Promise<number | null>((ok, fail) => {
    host.once('close', ok);
    host.once('error', fail);
  });
  const output = createInterface({ input: host.stdout })[Symbol.asyncIterator]();
  const owner = async (command: string) => {
    host.stdin.write(command + '\n');
    expect((await output.next()).value).toBe('ok');
  };
  const errors: string[] = [];
  page.on('pageerror', e => errors.push(e.message));
  try {
    const ready = await output.next();
    if (ready.done) throw new Error('The local test server exited before it created an invitation.');
    const { port, Id, VerificationCode } = JSON.parse(ready.value);
    const origin = `https://127.0.0.1:${port}`;
    const link = `${origin}/pairing?invite=${encodeURIComponent(Id)}`;
    if (openInvite) await openInvite(origin, link);
    else await page.goto(link);
    await page.getByLabel('Код с экрана').fill(VerificationCode);
    await page.getByRole('button', { name: 'Отправить запрос на сопряжение' }).click();
    await expect(page.getByText('Ожидание подтверждения', { exact: false })).toBeVisible();
    await owner('approve');
    await expect(page.getByText('Подключено')).toBeVisible({ timeout: 12_000 });
    await exercise(owner);
    expect(errors).toEqual([]);
  } finally {
    await page.close().catch(() => {});
    host.stdin.end();
    const timeout = setTimeout(() => host.kill(), 10_000);
    try { expect(await exited).toBe(0); }
    finally { clearTimeout(timeout); }
  }
}

test('pairs from a fresh Home Screen start without relying on cookies from Safari', async ({ page }) => {
  await paired(page, async () => {
    await expect(page).toHaveURL(/\/$/);
    await page.reload();
    await expect(page.getByText('Подключено')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'CovenPad', exact: true })).toBeVisible();
    await expect(page.getByLabel('Код с экрана')).toHaveCount(0);
  }, async (origin, link) => {
    await page.goto(origin);
    await expect(page).toHaveTitle('CovenPad');
    await expect(page.locator('meta[name=apple-mobile-web-app-title]')).toHaveAttribute('content', 'CovenPad');
    const manifest = await page.evaluate(async () => {
      const response = await fetch(document.querySelector<HTMLLinkElement>('link[rel=manifest]')!.href);
      return { type: response.headers.get('Content-Type'), data: await response.json() };
    });
    expect(manifest.type).toContain('manifest+json');
    expect(manifest.data).toMatchObject({ name: 'CovenPad', short_name: 'CovenPad', start_url: '/',
      display: 'standalone', display_override: ['fullscreen', 'standalone'] });
    await page.getByRole('link', { name: 'Вставить ссылку из QR-кода' }).click();
    const input = page.getByLabel('Ссылка из QR-кода');
    const next = page.getByRole('button', { name: 'Далее' });
    for (const invalid of ['incomplete', `${origin}/pairing?invite=abc`, link.replace('https:', 'http:'),
      link.replace(origin, 'https://other.invalid'), link + '&invite=another']) {
      await input.fill(invalid);
      await next.click();
      await expect(page.getByRole('alert')).toContainText('полную ссылку');
      await expect(page).toHaveURL(`${origin}/pairing`);
    }
    await input.fill(link + '&code=000000');
    await next.click();
    await expect(page).toHaveURL(link);
    await expect(page.getByLabel('Код с экрана')).toHaveValue('');
  });
});

test('pairs with Kestrel, exchanges files and text over HTTPS, and receives revocation over SignalR', async ({ page }) => {
  await paired(page, async owner => {
    await page.getByRole('navigation').getByText('Файлы').click();
    await expect(page.getByText('Передач пока нет')).toBeVisible();
    await owner('prepare');
    const link = page.getByRole('link', { name: 'Скачать from-pc.txt' });
    await expect(link).toBeVisible();
    const downloaded = page.waitForEvent('download', { timeout: 10_000 });
    await link.click();
    const download = await downloaded;
    expect(download.suggestedFilename()).toBe('from-pc.txt');
    expect(await readFile(await download.path(), 'utf8')).toBe('CovenPad: Windows → phone');
    await download.delete();

    // Reload to exercise the stored browser session and the client's actual chunk plan.
    await page.reload();
    const chunks: string[] = [];
    page.on('request', request => {
      if (request.method() === 'PUT' && request.url().includes('/chunks/')) chunks.push(request.url().split('/').at(-1)!);
    });
    await page.getByRole('button', { name: 'Продолжить', exact: true }).click();
    const mimeType = 'application/octet-stream';
    await page.locator('input[type=file]:not([multiple])').setInputFiles({
      name: 'partial.bin', buffer: Buffer.alloc(2 * 65536 + 1, 42), mimeType,
    });
    const finished = page.getByText('Передано · 100%', { exact: false });
    await expect(finished).toHaveCount(1);
    expect(chunks).toEqual(['1', '2']);
    await page.locator('input[multiple]').setInputFiles([
      { name: 'phone.txt', buffer: Buffer.from('Hello from iPhone'), mimeType: 'text/plain' },
      { name: 'empty.bin', buffer: Buffer.alloc(0), mimeType },
    ]);
    await expect(finished).toHaveCount(3);
    expect(chunks).toEqual(['1', '2', '0']);
    await owner('verify');

    await page.getByRole('navigation').getByText('Главная').click();
    await expect(page.getByText('Подключено')).toBeVisible();
    await page.getByRole('link', { name: 'Буфер обмена' }).click();
    await page.getByRole('textbox').fill('Hello, PC!');
    await page.getByRole('button', { name: 'Отправить', exact: true }).click();
    await expect(page.getByRole('status')).toHaveText('Отправлено');
    await expect(page.getByRole('textbox')).toHaveValue('');
    await expect(page.getByText('Hello, PC!', { exact: true })).toBeVisible();
    await owner('reply');
    await expect(page.getByText('Hello, iPhone!', { exact: true })).toBeVisible();
    const second = await page.context().newPage();
    try {
      await second.goto(page.url());
      await expect(second.getByText('Hello, PC!', { exact: true })).toBeVisible();
      await second.locator('.card', { hasText: 'Hello, PC!' }).getByRole('button', { name: 'Удалить сообщение' }).click();
      await expect(second.getByText('Hello, PC!', { exact: true })).toHaveCount(0);
      await expect(page.getByText('Hello, PC!', { exact: true })).toHaveCount(0);
      await expect(page.getByText('Hello, iPhone!', { exact: true })).toBeVisible();
    } finally { await second.close(); }
    await owner('revoke');
    await expect(page.getByRole('heading', { name: 'Доступ отозван' })).toBeVisible();
    await expect(page.getByText('Hello, iPhone!')).toHaveCount(0);
  });
});

test('resumes a full queue on another page when Windows cancels a previous upload', async ({ page }) => {
  await paired(page, async owner => {
    await owner('fill-uploads');
    const nav = page.getByRole('navigation');
    await nav.getByText('Файлы').click();
    await expect(page.getByText('Не завершено', { exact: false })).toHaveCount(2);
    await page.locator('input[multiple]').setInputFiles({
      name: 'waiting.txt', mimeType: 'text/plain', buffer: Buffer.from('Hello again'),
    });
    await expect(page.getByRole('status')).toContainText('Очередь ждёт');
    await nav.getByText('Главная').click();
    await expect(page.getByText('Подключено')).toBeVisible();
    const done = page.waitForResponse(response => response.url().endsWith('/complete'));
    await owner('free-upload');
    expect((await done).status()).toBe(200);
    await nav.getByText('Файлы').click();
    await expect(page.getByText('Передано · 100%', { exact: false })).toBeVisible();
    await expect(page.getByText('Не завершено', { exact: false })).toHaveCount(1);
    await expect(page.getByText('Отменено', { exact: false })).toBeVisible();
  });
});

test('forgetting the PC also closes other tabs of the same pairing and clears their queues', async ({ page }) => {
  await paired(page, async owner => {
    await owner('fill-uploads');
    await page.getByRole('navigation').getByText('Файлы').click();
    await expect(page.getByText('Не завершено', { exact: false })).toHaveCount(2);
    await page.locator('input[multiple]').setInputFiles({
      name: 'waiting.txt', mimeType: 'text/plain', buffer: Buffer.from('Waiting'),
    });
    await expect(page.getByRole('status')).toContainText('Очередь ждёт');
    const second = await page.context().newPage();
    try {
      await second.goto(new URL('/settings', page.url()).href);
      await expect(second.getByText('Подключено')).toBeVisible();
      second.once('dialog', dialog => dialog.accept());
      await second.getByRole('button', { name: 'Забыть подключение' }).click();
      for (const tab of [second, page]) {
        await expect(tab.getByRole('heading', { name: 'iPhone не сопряжён' })).toBeVisible();
        await expect(tab.getByText('waiting.txt')).toHaveCount(0);
      }
      await page.reload();
      await expect(page.getByRole('heading', { name: 'iPhone не сопряжён' })).toBeVisible();
    } finally { await second.close(); }
  });
});

test('streams changing JPEGs over HTTPS at both high rate settings and returns to idle polling', async ({ page }) => {
  await paired(page, async owner => {
    const button = (name: string) => page.getByRole('button', { name, exact: true });
    const canvas = page.locator('.desktop-screen canvas');
    const image = page.getByRole('img', { name: 'Экран компьютера' });
    const stream = (fps: number, monitor: string) => page.waitForResponse(r => {
      const { pathname, searchParams } = new URL(r.url());
      return pathname.endsWith('/desktop/stream') && searchParams.get('fps') === String(fps)
        && searchParams.get('monitor') === monitor && r.status() === 200;
    });
    await page.getByRole('navigation').getByText('Экран').click();
    await owner('allow-screen');
    await owner('animate');
    await button('Подключиться').click();
    await expect(image).toBeVisible();
    await expect(image).toHaveCSS('opacity', '1');
    await button('Изображение').click();
    const first = stream(60, 'A');
    await button('60 FPS').click();
    await button('Готово').click();
    expect((await first).headers()['content-type']).toBe('application/vnd.covenpad.frames');
    await expect(canvas).toBeVisible();
    await expect(canvas).toHaveAttribute('width', '800');
    await expect(image).toHaveCSS('opacity', '0');
    const tap = page.waitForResponse(r => r.url().endsWith('/desktop/pointer') && r.request().postDataJSON().action === 'left');
    await image.tap();
    expect((await tap).status()).toBe(204);
    // See both actual decoded JPEG colors, not just network activity.
    const colors = new Set<boolean>();
    await expect.poll(async () => {
      colors.add(await canvas.evaluate(node => (node as HTMLCanvasElement).getContext('2d')!
        .getImageData(2, 2, 1, 1).data[0] > 200));
      return colors.size;
    }, { intervals: [20, 45, 70] }).toBe(2);
    await button('Изображение').click();
    const second = stream(30, 'B');
    await button('30 FPS').click();
    await button('Экономия').click();
    await page.getByText('400 × 640').click();
    await button('Готово').click();
    expect(new URL((await second).url()).searchParams.get('quality')).toBe('45');
    await expect(canvas).toBeVisible();
    await expect(canvas).toHaveAttribute('width', '400');
    await expect(canvas).toHaveAttribute('height', '640');
    const idle = page.waitForResponse(r => r.url().includes('/desktop/frame?') && r.status() === 204);
    await owner('still');
    await idle;
    const resumed = stream(30, 'B');
    await owner('animate');
    await resumed;
    await owner('revoke');
    await expect(canvas).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Доступ отозван' })).toBeVisible();
  });
});

test('types over HTTPS during a 60 FPS stream only while keyboard access is granted', async ({ page }) => {
  await paired(page, async owner => {
    await page.getByRole('navigation').getByText('Экран').click();
    await owner('allow-screen');
    await page.getByRole('button', { name: 'Подключиться', exact: true }).click();
    const image = page.getByRole('img', { name: 'Экран компьютера' });
    await expect(image).toBeVisible();
    await owner('animate');
    await page.getByRole('button', { name: 'Изображение', exact: true }).tap();
    await page.getByRole('button', { name: '60 FPS' }).tap();
    await page.getByRole('button', { name: 'Готово' }).tap();
    const canvas = page.locator('.desktop-screen canvas');
    await expect(canvas).toBeVisible();
    const keyboard = page.getByRole('button', { name: 'Клавиатура', exact: true });
    await expect(keyboard).toHaveCount(0);
    await owner('allow-keyboard');
    await keyboard.tap();
    const input = page.getByRole('textbox', { name: 'Ввод в активное окно Windows' });
    await expect(input).toBeFocused();
    const enter = page.waitForResponse(r => r.url().endsWith('/desktop/keyboard') && r.request().postDataJSON().key === 'Enter');
    await page.keyboard.insertText('Привет, Windows!🌍');
    await input.press('Backspace');
    await page.getByRole('button', { name: 'ArrowLeft' }).tap();
    await page.getByRole('button', { name: 'Сочетания Ctrl' }).tap();
    await page.getByRole('button', { name: /Ctrl\+A/ }).tap();
    await page.getByRole('button', { name: 'Enter' }).tap();
    expect((await enter).status()).toBe(204);
    await owner('verify-keyboard');
    await expect(canvas).toBeVisible();
    await owner('disable-keyboard');
    await expect(input).toHaveCount(0);
    await expect(keyboard).toHaveCount(0);
    await expect(image).toBeVisible();
    await expect(canvas).toBeVisible();
    await expect(page.getByRole('button', { name: 'Левый клик' })).toBeEnabled();
  });
});

test('switches from a live canvas to individual JPEGs after a decoder failure and after lowering FPS', async ({ page }) => {
  await paired(page, async owner => {
    const button = (name: string) => page.getByRole('button', { name, exact: true });
    const canvas = page.locator('.desktop-screen canvas');
    const image = page.locator('.desktop-screen img');
    const setRate = async (rate: number) => {
      await button('Изображение').tap();
      await button(`${rate} FPS`).tap();
      await button('Готово').tap();
    };
    const jpeg = () => page.waitForResponse(r => r.url().includes('/desktop/frame?') && r.status() === 200);
    const seePolling = async () => {
      await expect(canvas).toBeHidden();
      await expect(image).toHaveCSS('opacity', '1');
      const old = await image.getAttribute('src');
      await jpeg();
      await expect(image).not.toHaveAttribute('src', old!);
      await expect.poll(() => image.evaluate(node => (node as HTMLImageElement).naturalWidth)).toBe(800);
      await expect(canvas).toBeHidden();
    };
    await page.getByRole('navigation').getByText('Экран').tap();
    await owner('allow-screen');
    await owner('animate');
    await button('Подключиться').tap();
    await expect(image).toBeVisible();
    await setRate(60);
    await expect(canvas).toBeVisible();
    await page.evaluate(() => {
      const original = window.createImageBitmap;
      window.createImageBitmap = async () => {
        window.createImageBitmap = original;
        throw new DOMException('Simulated decode failure', 'InvalidStateError');
      };
    });
    await seePolling();
    // The failed decoder was temporary. Recover without another tap or a new connection.
    await expect(canvas).toBeVisible({ timeout: 10_000 });
    await expect(image).toHaveCSS('opacity', '0');
    await setRate(30);
    await expect(canvas).toBeVisible();
    await setRate(5);
    await seePolling();
    await button('Остановить').tap();
    await expect(image).toHaveCount(0);
    await expect(canvas).toHaveCount(0);
  });
});

test('controls a second synthetic monitor through Kestrel and releases a drag on permission change', async ({ page }) => {
  await paired(page, async owner => {
    await page.getByRole('navigation').getByText('Экран').click();
    const connect = page.getByRole('button', { name: 'Подключиться', exact: true });
    await expect(connect).toHaveCount(0);
    await owner('allow-screen');
    await connect.click();
    const image = page.getByRole('img', { name: 'Экран компьютера' });
    const width = () => image.evaluate(node => (node as HTMLImageElement).naturalWidth);
    await expect.poll(width).toBe(800);
    const staticFrame = await page.waitForResponse(r => r.url().includes('/desktop/frame?') && r.status() === 204);
    expect(staticFrame.headers()['x-covenpad-frame-id']).toBeTruthy();
    const pointer = (action: string) => page.waitForResponse(r =>
      r.url().endsWith('/desktop/pointer') && r.request().postDataJSON().action === action);
    const wheel = pointer('wheel');
    await touchPair(image, false);
    expect((await wheel).status()).toBe(204);
    await page.getByRole('button', { name: 'Изображение' }).click();
    await page.getByText('400 × 640').click();
    await page.getByText('Готово').click();
    await expect.poll(width).toBe(400);
    await expect(page.getByRole('button', { name: 'Левый клик' })).toBeDisabled();
    await page.getByRole('button', { name: 'Касание', exact: true }).click();
    const rect = (await image.boundingBox())!;
    const x = rect.x + rect.width * .5;
    const y = rect.y + rect.height * .5;
    await page.mouse.move(x, y);
    const press = pointer('down');
    await page.mouse.down();
    await expect(page.getByText('Перетаскивание')).toBeVisible();
    expect((await press).status()).toBe(204);
    const move = pointer('move');
    await page.mouse.move(x + 24, y + 20);
    expect((await move).status()).toBe(204);
    await owner('disable-screen');
    await expect(image).toHaveCount(0);
    await page.mouse.up();
    await expect(connect).toHaveCount(0);
    await expect(page.getByText(/Разрешить рабочий стол/)).toBeVisible();
    await page.getByRole('navigation').getByText('Файлы').click();
    await expect(page.getByText('Передач пока нет')).toBeVisible();
  });
});
