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

test('signing out ends the web session and requires fresh credentials', async ({ page }) => {
  await signIn(page);
  await page.getByRole('button', { name: 'Sign out' }).click();
  const confirm = page.getByRole('button', { name: 'Yes, Sign out' });
  const back = page.getByRole('link', { name: 'Return to application' });
  await expect(confirm.or(back)).toBeVisible();
  if (await confirm.isVisible()) await confirm.click();
  await back.click();
  await page.getByRole('link', { name: 'Sign in' }).click();
  await expect(page.getByLabel('Email address')).toBeVisible();
});

test('an administrator can open the seeded customer record', async ({ page }) => {
  await page.goto(identity + '/Admin/Users');
  await authenticate(page, true);
  await page.getByRole('link', { name: 'Test User', exact: true }).click();
  await expect(page).toHaveURL(/\/Admin\/Users\/Details/i);
  await expect(page.getByText(customer, { exact: true }).first()).toBeVisible();
});
