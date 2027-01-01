import { expect, test } from '@playwright/test';
import { fits, phone, picture, secureOrigin } from './phone';

const permissions = ['MediaRead', 'MediaControl', 'AudioRead', 'AudioControl', 'FileSend', 'FileReceive',
  'TextSend', 'TextReceive', 'DesktopControl', 'DesktopKeyboard'];
const media = { title: 'Ocean Light', artist: 'CovenPad Demo', applicationName: 'Player', sessionId: 'demo',
  playbackStatus: 'Paused', positionMs: 74000, durationMs: 204000,
  capabilities: { canGoPrevious: true, canGoNext: true, canToggle: true, canSeek: true } };
const audio = { masterVolume: 42, muted: false, outputDeviceName: 'Speakers' };
const transfers = [
  { id: 'notes', originalName: 'Travel notes.pdf', state: 'Completed', direction: 'Download', sizeBytes: 1363148 },
  { id: 'photo', originalName: 'Coastline.jpg', state: 'Completed', direction: 'Upload', sizeBytes: 5242880 },
  { id: 'movie', originalName: 'Road trip.mov', state: 'Uploading', direction: 'Upload', sizeBytes: 536870912, progressPercent: 37.5 },
];

test('switches themes and languages, persists choices and fits the mobile layouts', async ({ page }) => {
  const errors: string[] = [];
  page.on('pageerror', e => errors.push(e.message));
  const requests: string[] = [];
  page.on('request', request => requests.push(request.url()));
  await phone(page, permissions, async (route, path) => {
    switch (path) {
      case '/media': return route.fulfill({ json: media });
      case '/media/sessions': return route.fulfill({ json: [media] });
      case '/audio': return route.fulfill({ json: audio });
      case '/audio/sessions': return route.fulfill({ json: [{ sessionId: 'player', displayName: 'Player', volume: 56 }] });
      case '/transfers': return route.fulfill({ json: transfers });
      case '/text': return route.fulfill({ json: [{ id: 'msg', content: 'Travel notes', direction: 'Download', createdAt: 1798715400000 }] });
      default: return route.fulfill({ status: 204 });
    }
  }, { media, audio, https: true });
  await page.goto(secureOrigin);
  const root = page.locator('html');
  await expect(root).toHaveAttribute('lang', 'ru');
  await expect(root).toHaveAttribute('data-theme', 'dark');
  await expect(page.getByText('Подключено')).toBeVisible();
  await expect(page.getByText('Ocean Light')).toBeVisible();
  await fits(page);
  await picture(page, 'home-ru');
  const nav = page.getByRole('navigation');
  await nav.getByText('Файлы').click();
  await expect(page.getByRole('link', { name: 'Скачать Travel notes.pdf' })).toBeVisible();
  await expect(page.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '37');
  await picture(page, 'files-ru');
  await nav.getByText('Настройки').click();
  await expect(page.getByText('Подключено')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'CovenPad 1.1.0' })).toBeAttached();
  await expect(page.getByText('Клавиатура Windows')).toBeVisible();
  await picture(page, 'settings-ru');
  await page.getByRole('button', { name: 'English' }).click();
  await expect(root).toHaveAttribute('lang', 'en');
  await page.getByRole('button', { name: 'System' }).click();
  await page.emulateMedia({ colorScheme: 'light' });
  await expect(root).toHaveAttribute('data-theme', 'light');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expect(root).toHaveAttribute('data-theme', 'dark');
  await page.getByRole('button', { name: 'Light' }).click();
  await page.reload();
  await expect(page.getByRole('heading', { name: 'Settings' })).toBeVisible();
  await expect(page.getByText('Connected')).toBeVisible();
  await expect(root).toHaveAttribute('data-theme', 'light');
  await expect(page.locator('meta[name=theme-color]')).toHaveAttribute('content', '#f3f5fa');
  await expect(page.getByRole('link', { name: 'Latest release on GitHub' })).toHaveAttribute('href',
    'https://github.com/coven31/CovenPad/releases/latest');
  await picture(page, 'settings-en');
  await nav.getByText('Home').click();
  await expect(page.getByText('Ocean Light')).toBeVisible();
  await picture(page, 'home-en');
  await nav.getByText('Files').click();
  await expect(page.getByText('Road trip.mov')).toBeVisible();
  await picture(page, 'files-en');
  await page.setViewportSize({ width: 320, height: 568 });
  for (const [url, title, content] of [
    ['/settings', 'Settings', 'My permissions'], ['/', 'CovenPad', 'Quick actions'],
    ['/media', 'Media', 'Ocean Light'], ['/audio', 'Audio', 'Master volume'],
    ['/clipboard', 'Clipboard', 'Travel notes'], ['/files', 'Files', 'Road trip.mov'], ['/desktop', 'Desktop', 'Windows displays'],
  ]) {
    await page.goto(secureOrigin + url);
    await expect(page.getByRole('heading', { name: title, exact: true })).toBeVisible();
    await expect(page.getByText(content, { exact: true })).toBeVisible();
    // Both language names remain in their native scripts.
    expect((await page.locator('body').innerText()).replace('Русский', '')).not.toMatch(/[а-яё]/i);
    await fits(page);
  }
  expect(requests.filter(url => url.includes('github.com'))).toEqual([]);
  expect(errors).toEqual([]);
});

test('starts a new live connection and clears the old draft if a different device is paired', async ({ page }) => {
  const connections: string[] = [];
  let deviceId = 'first-phone';
  page.on('request', request => {
    if (new URL(request.url()).pathname === '/hubs/state/negotiate') connections.push(deviceId);
  });
  await phone(page, ['TextSend'], async route => route.fulfill({ json: [] }));
  await page.route('**/api/v1/me', route => route.fulfill({ json: {
    deviceId, displayName: 'Test', serverVersion: '1.1.0', permissions: ['TextSend'],
  } }));
  await page.goto('/');
  await expect(page.getByText('Подключено')).toBeVisible();
  await page.getByRole('link', { name: 'Буфер обмена' }).click();
  const draft = page.getByRole('textbox');
  await draft.fill('Draft for the first pairing');
  deviceId = 'second-phone';
  await page.evaluate(() => window.dispatchEvent(new Event('online')));
  await expect(draft).toHaveValue('');
  await page.getByRole('navigation').getByText('Главная').click();
  await expect(page.getByText('Подключено')).toBeVisible();
  expect(connections).toEqual(['first-phone', 'second-phone']);
});

test('validates pairing, translates errors and restores an approved request', async ({ page }) => {
  let authenticated = false;
  let approval = false;
  let attempts = 0;
  await phone(page, [], async (route, path) => {
    if (path === '/pairing/request') {
      attempts++;
      const body = route.request().postDataJSON();
      if (body.verificationCode !== '234567')
        return route.fulfill({ status: 410, json: { type: 'invite_invalid', title: 'Служебное сообщение' } });
      expect(body.deviceName).toBe('Demo');
      return route.fulfill({ json: { requestId: 'request', status: 'Pending' } });
    }
    if (path === '/pairing/request/request') return route.fulfill({ json: { status: approval ? 'Approved' : 'Pending' } });
    if (path === '/pairing/complete') {
      authenticated = true;
      return route.fulfill({ json: { deviceId: 'demo-phone' } });
    }
    return route.fulfill({ status: 404 });
  }, { paired: () => authenticated });
  await page.goto('/pairing?invite=test');
  await page.getByRole('button', { name: 'English' }).click();
  await expect(page.getByLabel('Enter a name')).toHaveValue('My iPhone');
  await page.getByLabel('Enter a name').fill('Demo');
  await page.getByRole('button', { name: 'Request pairing' }).click();
  await expect(page.getByRole('alert')).toContainText('six-digit');
  expect(attempts).toBe(0);
  await page.getByLabel('Code shown').fill('123456');
  await page.getByRole('button', { name: 'Request pairing' }).click();
  await expect(page.getByRole('alert')).toContainText('Check the code');
  await page.getByRole('button', { name: 'Русский' }).click();
  await expect(page.getByRole('alert')).toContainText('Проверьте код');
  await page.getByRole('button', { name: 'Повторить' }).click();
  await page.getByLabel('Код с экрана').fill('234567');
  await page.getByRole('button', { name: 'Отправить запрос на сопряжение' }).click();
  await expect(page.getByText(/Ожидание подтверждения/)).toBeVisible();
  await page.reload();
  await expect(page.getByText(/Подтвердите заявку «Demo»/)).toBeVisible();
  approval = true;
  await expect(page.getByRole('heading', { name: 'CovenPad' })).toBeVisible();
  expect(attempts).toBe(2);
  expect(await page.evaluate(() => sessionStorage.getItem('covenpad.pendingPairing'))).toBeNull();
});
