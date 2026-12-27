const { test, expect } = require('@playwright/test');

const { identity, customer, authenticate } = require('./auth');

async function expectSignedIn(page) {
  await expect(page.locator('.account-menu > summary')).toBeVisible();
}

async function signOut(page) {
  await page.locator('.account-menu > summary').click();
  await page.getByRole('button', { name: 'Sign out' }).click();
}

async function signIn(page) {
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(page);
  await expectSignedIn(page);
}

test('a visitor signs in and the home page greets them by name', async ({ page }) => {
  await page.goto('/');
  await expect(page).toHaveTitle('Home - coop-market');
  await expect(page.getByRole('heading', { name: 'Welcome to coop-market' })).toBeVisible();
  await signIn(page);
  await expect(page.getByRole('heading', { name: 'Welcome, Test User' })).toBeVisible();
  // The page shows an alert unless the API accepts the website's access token.
  await expect(page.getByRole('alert')).toHaveCount(0);
});

test('signing out opens the sign-in page, needs the password again and leaves other browsers alone', async ({ page, browser, baseURL }) => {
  await signIn(page);
  const phone = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const other = await phone.newPage();
  await signIn(other);

  await signOut(page);
  await expect(page.getByLabel('Password')).toBeVisible();
  await page.goto('/');
  await expect(page.getByRole('link', { name: 'Sign in' })).toBeVisible();

  await other.reload();
  await expectSignedIn(other);
  await phone.close();
});

test('someone whose sign-out was interrupted can sign in again with their password', async ({ page }) => {
  await signIn(page);
  await page.route('**/connect/endsession**', route => route.abort());
  await signOut(page);
  await page.waitForTimeout(1100); // times in tokens are whole seconds
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(page);
  await expectSignedIn(page);
});

test('the website keeps the session only for someone who ticks Remember me', async ({ page, context }) => {
  const cookie = async () => (await context.cookies('https://localhost:7203')).find(c => c.name.startsWith('CoopMarket.Web.Auth'));
  await signIn(page);
  expect((await cookie()).expires).toBe(-1);
  await signOut(page);
  await page.getByLabel('Remember me').check();
  await authenticate(page);
  await expectSignedIn(page);
  const days = ((await cookie()).expires - Date.now() / 1000) / 86400;
  expect(days).toBeGreaterThan(29);
  expect(days).toBeLessThan(30.01);
});

test('an administrator can open the seeded customer record', async ({ page }) => {
  await page.goto(identity + '/Admin/Users?Filter=' + customer);
  await authenticate(page, true);
  await page.getByRole('link', { name: 'Test User', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Users\/Details/i);
  await expect(page.getByText(customer, { exact: true }).first()).toBeVisible();
});

test('a signed-out visitor who opens a profile signs in and lands on it', async ({ page }) => {
  await signIn(page);
  await page.getByRole('link', { name: 'See your profile' }).click();
  const profile = page.url();
  await page.goto('/');
  await signOut(page);
  await expect(page.getByLabel('Password')).toBeVisible();

  await page.goto(profile);
  await authenticate(page);
  await expect(page).toHaveURL(profile);
  await expect(page.getByText('Not yet verified')).toBeVisible();
});

test('a member is refused the admin console, and the audit log shows it', async ({ page, browser, baseURL }) => {
  const address = '/Admin/Clients/Create';
  await page.goto(identity + address);
  await authenticate(page);
  await expect(page.getByRole('heading', { name: 'Access denied' })).toBeVisible();

  const office = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const admin = await office.newPage();
  await admin.goto(identity + '/Admin/AuditLogs?Filter.Category=Access&Filter.Outcome=Denied');
  await authenticate(admin, true);
  await expect(admin.getByText(address, { exact: true }).first()).toBeVisible();
  await expect(admin.getByText(customer)).toHaveCount(0);
  await office.close();
});

test('header keyboard focus order matches visual layout across desktop and mobile viewports', async ({ page }) => {
  await signIn(page);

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
