import { createHash } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { fits, phone, picture } from './phone';

const hash = (bytes: Buffer) => createHash('sha256').update(bytes).digest('hex');
const chunkSize = 65536;
const sample = { name: 'summer.bin', mimeType: 'application/octet-stream',
  buffer: Buffer.concat([Buffer.alloc(chunkSize, 7), Buffer.alloc(chunkSize, 24), Buffer.from('end')]) };

test('uploads multiple files in order using the shipped worker, including a zero byte file', async ({ page }) => {
  const empty = { name: 'empty.txt', mimeType: 'text/plain', buffer: Buffer.alloc(0) };
  const files = [sample, empty];
  const operations: string[] = [];
  let index = 0;
  await phone(page, ['FileSend'], async (route, path, method) => {
    if (method === 'GET') return route.fulfill({ json: [] });
    const file = files[index];
    if (path === '/transfers') {
      const request = route.request().postDataJSON();
      expect(request).toMatchObject({ fileName: file.name, sizeBytes: file.buffer.length, sha256: hash(file.buffer) });
      operations.push(request.fileName);
      return route.fulfill({ json: { transferId: `file${index}`, chunkSize,
        chunkCount: Math.ceil(file.buffer.length / chunkSize), receivedChunks: [] } });
    }
    if (method === 'PUT') {
      expect(route.request().headers()['content-type']).toBe('application/octet-stream');
      operations.push(path.split('/').at(-1)!);
      return route.fulfill({ json: { accepted: true } });
    }
    expect(path).toBe(`/transfers/file${index}/complete`);
    expect(route.request().postDataJSON().sha256).toBe(hash(file.buffer));
    operations.push('complete');
    index++;
    return route.fulfill({ json: { sha256: hash(file.buffer) } });
  });
  await page.goto('/files');
  await page.locator('input[multiple]').setInputFiles(files);
  await expect(page.getByText('Передано · 100%', { exact: false })).toHaveCount(2);
  expect(operations).toEqual(['summer.bin', '0', '1', '2', 'complete', 'empty.txt', 'complete']);
});

test('after reloading, rejects the wrong selection and transmits only a missing range', async ({ page }) => {
  const transfer = { originalName: sample.name, sizeBytes: sample.buffer.length, sha256: hash(sample.buffer),
    id: 'existing', chunkSize, receivedChunks: [2, 0], state: 'Uploading', direction: 'Upload', progressPercent: 50 };
  const requests: string[] = [];
  await phone(page, ['FileSend'], async (route, path, method) => {
    if (method === 'GET') return route.fulfill({ json: path === '/transfers' ? [transfer] : transfer });
    requests.push(path);
    if (path.endsWith('/resume')) {
      expect(route.request().postDataJSON()).toEqual({
        fileName: sample.name, sizeBytes: sample.buffer.length, sha256: transfer.sha256, receivedCount: 2,
        receivedSha256: hash(Buffer.concat([sample.buffer.subarray(0, chunkSize), sample.buffer.subarray(-3)])),
      });
      return route.fulfill({ json: { transferId: transfer.id, chunkSize, chunkCount: 3, receivedChunks: [0, 2] } });
    }
    return route.fulfill({ json: { accepted: true, sha256: transfer.sha256 } });
  });
  await page.goto('/files');
  const resume = page.getByRole('button', { name: 'Продолжить', exact: true });
  await expect(resume).toBeVisible();
  await page.reload();
  const input = page.locator('input[type=file]:not([multiple])');
  await resume.click();
  await input.setInputFiles({ ...sample, buffer: Buffer.alloc(sample.buffer.length) });
  await expect(page.getByRole('alert')).toContainText('Содержимое отличается');
  expect(requests).toEqual([]);
  await page.getByText('Выбрать заново').click();
  await input.setInputFiles(sample);
  await expect(page.getByText('Передано · 100%', { exact: false })).toBeVisible();
  expect(requests).toEqual(['/transfers/existing/resume', '/transfers/existing/chunks/1', '/transfers/existing/complete']);
});

test('keeps new files queued until a previous upload releases a slot', async ({ page }) => {
  let blocked = true;
  const operations: string[] = [];
  await phone(page, ['FileSend'], async (route, path, method) => {
    if (method === 'GET') return route.fulfill({ json: blocked ? [{
      originalName: 'old.bin', id: 'old', direction: 'Upload', state: 'Uploading', sizeBytes: 1200, progressPercent: 0,
    }] : [] });
    operations.push(path);
    if (path === '/transfers/old/cancel') {
      blocked = false;
      return route.fulfill({ json: { cancelled: 'old' } });
    }
    if (blocked) return route.fulfill({ status: 409, json: { type: 'transfer_limit', limit: 1 } });
    if (path === '/transfers') return route.fulfill({ json: { transferId: 'new', chunkSize, chunkCount: 0, receivedChunks: [] } });
    return route.fulfill({ json: { sha256: hash(Buffer.alloc(0)) } });
  });
  await page.goto('/files');
  await page.locator('input[multiple]').setInputFiles({ name: 'new.bin', mimeType: 'application/octet-stream', buffer: Buffer.alloc(0) });
  await expect(page.getByRole('status')).toContainText('Очередь ждёт');
  await expect(page.getByText('В очереди · 0%', { exact: false })).toBeVisible();
  page.once('dialog', dialog => dialog.accept());
  await page.getByRole('button', { name: 'Отменить передачу old.bin' }).click();
  await expect(page.getByText('Передано · 100%', { exact: false })).toBeVisible();
  expect(operations).toEqual(['/transfers', '/transfers/old/cancel', '/transfers', '/transfers/new/complete']);
});

test('recovers a waiting upload when HTTPS still works without SignalR', async ({ page }) => {
  let blocked = true;
  const posts: string[] = [];
  await page.clock.install();
  await phone(page, ['FileSend'], async (route, path, method) => {
    if (method === 'GET') return route.fulfill({ json: blocked ? [{
      originalName: 'previous.bin', id: 'old', direction: 'Upload', state: 'Uploading', sizeBytes: 1200, progressPercent: 0,
    }] : [] });
    posts.push(path);
    if (blocked) return route.fulfill({ status: 409, json: { type: 'transfer_limit', limit: 1 } });
    if (path === '/transfers') return route.fulfill({ json: { transferId: 'new', chunkSize, chunkCount: 0, receivedChunks: [] } });
    return route.fulfill({ json: { sha256: hash(Buffer.alloc(0)) } });
  });
  await page.route('**/hubs/**', route => route.fulfill({ status: 503 }));
  await page.goto('/files');
  await expect(page.getByText('previous.bin')).toBeVisible();
  await page.locator('input[multiple]').setInputFiles({ name: 'new.bin', mimeType: 'application/octet-stream', buffer: Buffer.alloc(0) });
  await expect(page.getByText(/Очередь ждёт/)).toBeVisible();
  blocked = false;
  await page.clock.fastForward(10_500);
  await expect(page.getByText(/Передано · 100%/)).toBeVisible();
  expect(posts).toEqual(['/transfers', '/transfers', '/transfers/new/complete']);
});

test('shows speed and ETA, handles a PC cancellation and releases queued sources when permission changes', async ({ page }) => {
  const permissions = ['FileSend', 'FileReceive'];
  const large = { ...sample, name: 'Road trip.mov', buffer: Buffer.alloc(4 * 1024 * 1024, 17) };
  const queued = { ...sample, name: 'Coastline.jpg' };
  const sent: string[] = [];
  let state = 'Uploading';
  let finish!: () => void;
  const pending = new Promise<void>(resolve => { finish = resolve; });
  await page.clock.install();
  const push = await phone(page, permissions, async (route, path, method) => {
    if (method === 'GET') return route.fulfill({ json: [
      { originalName: 'Travel notes.pdf', id: 'pdf', direction: 'Download', state: 'Completed', sizeBytes: 123000 },
      ...(sent.length ? [{ originalName: large.name, id: 'movie', direction: 'Upload', state, sizeBytes: large.buffer.length }] : []),
    ] });
    sent.push(path);
    if (path === '/transfers') return route.fulfill({ json: {
      transferId: 'movie', chunkSize: 1024 * 1024, chunkCount: 4, receivedChunks: [],
    } });
    if (path.endsWith('/0')) await page.clock.fastForward(1000);
    else await pending;
    return route.fulfill({ json: { accepted: true } });
  });
  await page.goto('/files');
  await expect(page.getByRole('link', { name: 'Скачать Travel notes.pdf' })).toBeVisible();
  await page.locator('input[multiple]').setInputFiles([large, queued]);
  try {
    await expect(page.getByText(/МиБ\/с · осталось:|КиБ\/с · осталось:/)).toBeVisible();
    await expect(page.getByText(/В очереди · 0%/)).toBeVisible();
    await expect.poll(() => sent.at(-1)).toBe('/transfers/movie/chunks/1');
    await picture(page, 'queue-ru');
    await page.getByRole('button', { name: 'Пауза Coastline.jpg' }).click();
    await page.getByRole('navigation').getByText('Настройки').click();
    await page.getByRole('button', { name: 'Светлая' }).click();
    await page.getByRole('navigation').getByText('Файлы').click();
    await expect(page.getByRole('button', { name: 'Продолжить Coastline.jpg' })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Скачать Travel notes.pdf' })).toBeVisible();
    await picture(page, 'queue-light-ru');
    await page.getByRole('navigation').getByText('Настройки').click();
    await page.getByRole('button', { name: 'English' }).click();
    await expect(page.getByRole('button', { name: 'Light' })).toHaveAttribute('aria-pressed', 'true');
    await page.getByRole('button', { name: 'Dark' }).click();
    await page.getByRole('navigation').getByText('Files').click();
    await expect(page.getByText(/iB\/s · .+ left/)).toBeVisible();
    await expect(page.getByRole('link', { name: 'Download Travel notes.pdf' })).toBeVisible();
    await picture(page, 'queue-dark-en');
    await page.setViewportSize({ width: 320, height: 568 });
    await fits(page);
    await page.getByRole('button', { name: 'Pause Road trip.mov' }).click();
    await expect(page.getByText(/Paused ·/)).toHaveCount(2);
    state = 'Cancelled';
    await push('TransferCancelled');
    await expect(page.getByText(/Cancelled ·/)).toBeVisible();
    await expect(page.getByRole('button', { name: 'Resume Road trip.mov' })).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Resume Coastline.jpg' })).toBeVisible();
    permissions.shift();
    await push('PermissionsChanged');
    await expect(page.getByText(queued.name)).toHaveCount(0);
    await expect(page.getByText(large.name)).toHaveCount(0);
    await expect(page.getByRole('link', { name: 'Download Travel notes.pdf' })).toBeVisible();
    expect(sent).toEqual(['/transfers', '/transfers/movie/chunks/0', '/transfers/movie/chunks/1']);
  } finally { finish(); }
});
