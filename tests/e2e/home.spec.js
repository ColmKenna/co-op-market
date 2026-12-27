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

test('header dropdown menus dismiss on Tab, Escape, mutual exclusion, and outside clicks', async ({ page, browser, baseURL }) => {
  await signIn(page);

  const notifications = page.locator('details.notifications-menu[data-header-dropdown]');
  const notificationsSummary = notifications.locator('> summary');
  const account = page.locator('details.account-menu[data-header-dropdown]');
  const accountSummary = account.locator('> summary');

  // Mutual exclusion: opening Account closes Notifications.
  await notificationsSummary.click();
  await expect(notifications).toHaveAttribute('open', '');
  await accountSummary.click();
  await expect(account).toHaveAttribute('open', '');
  await expect(notifications).not.toHaveAttribute('open', '');

  // Clicking non-focusable text inside the panel keeps it open.
  await account.locator('.account-menu-identity strong').click();
  await expect(account).toHaveAttribute('open', '');

  // Escape with focus inside closes the menu and restores focus to <summary>.
  await account.getByRole('button', { name: 'Sign out' }).focus();
  await page.keyboard.press('Escape');
  await expect(account).not.toHaveAttribute('open', '');
  await expect(accountSummary).toBeFocused();

  // Tabbing past the last item in Notifications closes it before focus moves on.
  await notificationsSummary.click();
  await expect(notifications).toHaveAttribute('open', '');
  await notifications.locator('a').last().focus();
  await page.keyboard.press('Tab');
  await expect(notifications).not.toHaveAttribute('open', '');
  await expect(page.locator('.cart-link')).toHaveCount(0);
  await expect(accountSummary).toBeFocused();

  // Escape while focus is outside closes the open menu without moving focus.
  await notificationsSummary.click();
  await expect(notifications).toHaveAttribute('open', '');
  const brand = page.locator('a.brand');
  await brand.evaluate(el => el.focus());
  await expect(brand).toBeFocused();
  // Re-open programmatically to verify Escape preserves outside focus.
  await notifications.evaluate(el => { el.open = true; });
  await expect(notifications).toHaveAttribute('open', '');
  await page.keyboard.press('Escape');
  await expect(notifications).not.toHaveAttribute('open', '');
  await expect(brand).toBeFocused();

  // Outside click closes an open menu without blocking the click.
  await accountSummary.click();
  await expect(account).toHaveAttribute('open', '');
  // The menu can cover the heading below it. The adjacent search stays visible.
  const search = page.locator('#header-search-input');
  await search.click();
  await expect(account).not.toHaveAttribute('open', '');
  await expect(search).toBeFocused();

  // Native <details> remains operable via Enter/Space when JavaScript is disabled.
  const noJsContext = await browser.newContext({ baseURL, ignoreHTTPSErrors: true, javaScriptEnabled: false });
  const cookies = await page.context().cookies();
  await noJsContext.addCookies(cookies);
  const noJsPage = await noJsContext.newPage();
  await noJsPage.goto('/');
  const noJsNotifications = noJsPage.locator('details.notifications-menu[data-header-dropdown]');
  const noJsSummary = noJsNotifications.locator('> summary');
  await noJsSummary.focus();
  await noJsPage.keyboard.press('Enter');
  await expect(noJsNotifications).toHaveAttribute('open', '');
  await noJsPage.keyboard.press('Space');
  await expect(noJsNotifications).not.toHaveAttribute('open', '');
  await noJsContext.close();
});
