import { mkdir } from 'node:fs/promises';
import { join } from 'node:path';
import { expect, type Locator, type Page, type Route, type WebSocketRoute } from '@playwright/test';

type Handler = (route: Route, path: string, method: string) => Promise<void>;
type Options = { https?: boolean; media?: object; audio?: object; paired?: () => boolean };

export const secureOrigin = 'https://covenpad.test';

export async function touchPair(target: Locator, pinch: boolean) {
  await target.evaluate((node, zoom) => {
    const send = (type: string, x: number, y: number) => {
      const event = new Event(type, { bubbles: true, cancelable: true });
      Object.defineProperty(event, 'touches', { value: type === 'touchend' ? [] : [
        { clientX: 80, clientY: y }, { clientX: x, clientY: y },
      ] });
      node.dispatchEvent(event);
    };
    send('touchstart', 130, 120);
    send('touchmove', zoom ? 180 : 130, zoom ? 120 : 80);
    send('touchend', 0, 0);
  }, pinch);
}

export async function picture(page: Page, name: string) {
  const dir = process.env.COVENPAD_SCREENSHOTS;
  if (!dir || page.context().browser()?.browserType().name() !== 'webkit') return;
  await mkdir(dir, { recursive: true });
  await page.screenshot({ path: join(dir, `phone-${name}.png`), scale: 'device', animations: 'disabled' });
}

export async function fits(page: Page) {
  await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)).toBeLessThanOrEqual(1);
}

/** Everything outside Vite's production assets is synthetic, including the SignalR handshake. */
export async function phone(page: Page, permissions: string[], respond: Handler, options: Options = {}) {
  const device = { deviceId: 'demo-phone', displayName: 'iPhone', serverVersion: '1.1.0', permissions,
    clientPlatform: 'iOS', installationShortId: 'A703F5D1' };
  if (options.https) {
    // Secure origin for the browser APIs. No real DNS, certificates or connections to a desktop.
    await page.route(`${secureOrigin}/**`, route => {
      const { pathname } = new URL(route.request().url());
      const asset = /^\/(?:assets|icons)\/[a-zA-Z0-9._-]+\.(?:js|css|png)$|^\/(?:manifest\.webmanifest|favicon\.ico)$/.test(pathname);
      if (!asset && !route.request().isNavigationRequest()) return route.abort();
      return route.fulfill({ path: join('dist', asset ? pathname.slice(1) : 'index.html') });
    });
  }
  let connection: WebSocketRoute | undefined;
  await page.routeWebSocket('**/hubs/state**', ws => {
    ws.onMessage(message => {
      if (String(message).includes('"protocol"')) {
        connection = ws;
        ws.send('{}\u001e');
      }
    });
  });
  await page.route('**/hubs/**', route => route.fulfill({ json: {
    negotiateVersion: 1, connectionId: 'test', connectionToken: 'test',
    availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text'] }],
  } }));
  await page.route('**/api/**', route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace(/^\/api\/v1/, '');
    if (path === '/me') return options.paired && !options.paired()
      ? route.fulfill({ status: 401, json: { type: 'unauthorized' } }) : route.fulfill({ json: device });
    if (path === '/state') return route.fulfill({ json: { revision: 1, audio: options.audio ?? null, media: options.media ?? null } });
    return respond(route, path, request.method());
  });
  return async (type: string) => {
    await expect.poll(() => !!connection).toBe(true);
    connection!.send(JSON.stringify({ type: 1, target: 'state', arguments: [{ revision: 2, type }] }) + '\u001e');
  };
}
