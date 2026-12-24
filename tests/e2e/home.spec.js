const { test, expect } = require('@playwright/test');

const { identity, customer, authenticate } = require('./auth');

async function signIn(page) {
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(page);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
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

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByLabel('Password')).toBeVisible();
  await page.goto('/');
  await expect(page.getByRole('link', { name: 'Sign in' })).toBeVisible();

  await other.reload();
  await expect(other.getByRole('button', { name: 'Sign out' })).toBeVisible();
  await phone.close();
});

test('someone whose sign-out was interrupted can sign in again with their password', async ({ page }) => {
  await signIn(page);
  await page.route('**/connect/endsession**', route => route.abort());
  await page.getByRole('button', { name: 'Sign out' }).click();
  await page.waitForTimeout(1100); // times in tokens are whole seconds
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(page);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
});

test('the website keeps the session only for someone who ticks Remember me', async ({ page, context }) => {
  const cookie = async () => (await context.cookies('https://localhost:7203')).find(c => c.name.startsWith('CoopMarket.Web.Auth'));
  await signIn(page);
  expect((await cookie()).expires).toBe(-1);
  await page.getByRole('button', { name: 'Sign out' }).click();
  await page.getByLabel('Remember me').check();
  await authenticate(page);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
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
  await page.getByRole('button', { name: 'Sign out' }).click();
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
