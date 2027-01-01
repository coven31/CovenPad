import { expect, test } from '@playwright/test';

test('a fresh browser shows pairing instructions and can check again', async ({ page }) => {
  let attempts = 0;
  await page.route('**/api/**', route => {
    attempts++;
    return route.fulfill({ status: 401, json: { code: 'UNAUTHORIZED' } });
  });
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'iPhone не сопряжён' })).toBeVisible();
  const first = attempts;
  await page.getByRole('button', { name: 'Проверить снова' }).click();
  await expect.poll(() => attempts).toBeGreaterThan(first);
  await expect(page.getByRole('button', { name: 'Проверить снова' })).toBeVisible();
});
