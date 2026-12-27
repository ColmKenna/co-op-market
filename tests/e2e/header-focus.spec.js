const { test, expect } = require('@playwright/test');
const { authenticate } = require('./auth');

test('header keyboard focus order matches visual layout across desktop and mobile viewports', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(page);
  await expect(page.locator('.account-menu > summary')).toBeVisible();

  const viewports = [
    { width: 1280, height: 720 },
    { width: 640, height: 720 },
    { width: 320, height: 568 }
  ];

  for (const viewport of viewports) {
    await page.setViewportSize(viewport);
    await page.locator('.brand').focus();

    const stops = [];
    for (let i = 0; i < 12; i++) {
      const current = await page.evaluate(() => {
        const el = document.activeElement;
        if (!el || !el.closest('.site-header')) {
          return null;
        }
        const rect = el.getBoundingClientRect();
        let key = el.tagName.toLowerCase();
        if (el.classList.contains('brand')) key = 'brand';
        else if (el.closest('.nav-links')) key = 'home';
        else if (el.classList.contains('notifications-trigger')) key = 'notifications';
        else if (el.classList.contains('account-menu-trigger')) key = 'account';
        else if (el.id === 'header-search-input') key = 'search-input';
        else if (el.closest('.header-search') && el.tagName === 'BUTTON') key = 'search-submit';
        return {
          key,
          x: rect.x,
          y: rect.y,
          width: rect.width,
          height: rect.height,
          centerY: rect.y + rect.height / 2
        };
      });

      if (!current) {
        break;
      }

      stops.push(current);
      await page.keyboard.press('Tab');
    }

    expect(
      stops.map(s => s.key),
      `Tab order at ${viewport.width}x${viewport.height}`
    ).toEqual([
      'brand',
      'home',
      'notifications',
      'account',
      'search-input',
      'search-submit'
    ]);

    const rowTolerance = 12;
    for (let i = 1; i < stops.length; i++) {
      const prev = stops[i - 1];
      const curr = stops[i];
      const sameRow = Math.abs(curr.centerY - prev.centerY) <= rowTolerance;
      if (sameRow) {
        expect(
          curr.x,
          `${curr.key} should be to the right of ${prev.key} at ${viewport.width}x${viewport.height}`
        ).toBeGreaterThanOrEqual(prev.x);
      } else {
        expect(
          curr.centerY,
          `${curr.key} should not jump above ${prev.key} at ${viewport.width}x${viewport.height}`
        ).toBeGreaterThan(prev.centerY + rowTolerance);
      }
    }
  }
});
