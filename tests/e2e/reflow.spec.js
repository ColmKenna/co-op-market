const { randomUUID } = require('node:crypto');
const { test, expect } = require('@playwright/test');

const mailbox = 'http://localhost:8025';
const password = randomUUID() + 'aA1!';

async function linkFromEmail(request, address, subject) {
  let link;
  await expect(async () => {
    const query = encodeURIComponent(`to:"${address}" subject:"${subject}"`);
    const { messages } = await (await request.get(`${mailbox}/api/v1/search?query=${query}`)).json();
    expect(messages.length).toBe(1);
    const { Text } = await (await request.get(`${mailbox}/api/v1/message/${messages[0].ID}`)).json();
    link = Text.match(/https:\/\/\S+/g).at(-1);
  }).toPass();
  return link;
}

async function signInWithMultipleRoles(page, request) {
  const address = `reflow-${randomUUID()}@example.com`;

  await page.goto('/');
  await page.getByRole('link', { name: 'Create an account' }).click();
  await page.getByLabel('Full name').fill('Riley Reflow');
  await page.getByLabel('Name others will see').fill('Riley');
  await page.getByLabel('Email').fill(address);
  await page.getByLabel('Password', { exact: false }).first().fill(password);
  await page.getByLabel('Confirm password').fill(password);
  await page.getByLabel('I am 18 or older').check();
  await page.getByText('Read the privacy notice').click();
  await page.getByLabel('I agree to the privacy notice').check();
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible();

  await page.goto(await linkFromEmail(request, address, 'Confirm'));
  await page.getByRole('button', { name: 'Confirm email address' }).click();
  await page.getByRole('link', { name: 'Sign in to coop-market' }).click();
  await page.getByLabel('Email address').fill(address);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();

  await expect(page.getByRole('heading', { name: 'Welcome, Riley Reflow' })).toBeVisible();
  await page.getByRole('link', { name: 'Choose marketplace roles' }).click();
  await page.getByRole('checkbox', { name: /^Wholesaler\b/ }).check();
  await page.getByRole('checkbox', { name: /^Customer\b/ }).check();
  await page.getByRole('radio', { name: 'Wholesaler' }).check();
  await page.locator('summary', { hasText: 'Save roles' }).click();
  await page.getByLabel('I understand that added marketplace roles cannot be removed.').check();
  await page.getByRole('button', { name: 'Confirm and save roles' }).click();
  await expect(page.getByText(/Your marketplace roles are saved/)).toBeVisible();
  await page.goto('/');
  await expect(page.locator('.account-menu > summary')).toBeVisible();
}

async function expectNoHorizontalOverflow(page) {
  const metrics = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    innerWidth: window.innerWidth
  }));
  expect(metrics.scrollWidth).toBeLessThanOrEqual(metrics.innerWidth);
}

async function expectWithinViewport(page, locator) {
  const box = await locator.boundingBox();
  const innerWidth = await page.evaluate(() => window.innerWidth);
  expect(box).not.toBeNull();
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(innerWidth + 0.5);
  return box;
}

test('header dropdown panels reflow in-flow on narrow viewports without clipping or horizontal scroll', async ({ page, request, browser, baseURL }) => {
  test.setTimeout(120000);
  await signInWithMultipleRoles(page, request);

  // Native disclosures can both stay open when the enhancement script is disabled.
  const native = await browser.newContext({
    baseURL, javaScriptEnabled: false, ignoreHTTPSErrors: true,
    storageState: await page.context().storageState()
  });
  const plain = await native.newPage();
  for (const viewport of [
    { width: 320, height: 568 },
    { width: 375, height: 667 },
    { width: 640, height: 480 },
    { width: 731, height: 549 },
    { width: 853, height: 640 }
  ]) {
    await page.setViewportSize(viewport);
    await page.goto('/');
    await expectNoHorizontalOverflow(page);

    // Open notifications panel and verify containment and See all link visibility.
    const notificationsTrigger = page.locator('.notifications-menu > summary');
    const notificationsPanel = page.locator('.notifications-panel');
    await notificationsTrigger.click();
    await expect(notificationsPanel).toBeVisible();
    await expect(notificationsPanel).toHaveCSS('position', 'static');
    await expectWithinViewport(page, notificationsPanel);
    await expectNoHorizontalOverflow(page);

    const seeAllLink = notificationsPanel.locator('.notifications-footer a');
    await expect(seeAllLink).toBeVisible();
    const seeAllBox = await expectWithinViewport(page, seeAllLink);
    expect(seeAllBox.x).toBeGreaterThan(0);

    await plain.setViewportSize(viewport);
    await plain.goto('/');
    await plain.locator('.notifications-menu > summary').click();
    await plain.locator('.account-menu > summary').click();
    for (const panel of ['.notifications-panel', '.account-menu-panel']) {
      await expect(plain.locator(panel)).toBeVisible();
      await expectWithinViewport(plain, plain.locator(panel));
    }
    await expectNoHorizontalOverflow(plain);

    // Check the account controls with progressive enhancement enabled.
    const accountTrigger = page.locator('.account-menu > summary');
    const accountPanel = page.locator('.account-menu-panel');
    await accountTrigger.click();
    await expect(accountPanel).toBeVisible();
    const accountPanelBox = await expectWithinViewport(page, accountPanel);
    await expectNoHorizontalOverflow(page);

    // Verify every role-switch button, account link, and Sign out button fits inside the panel.
    const controls = accountPanel.locator('button, a');
    const count = await controls.count();
    expect(count).toBeGreaterThanOrEqual(4);
    for (let i = 0; i < count; i++) {
      const control = controls.nth(i);
      await expect(control).toBeVisible();
      const box = await control.boundingBox();
      expect(box).not.toBeNull();
      expect(box.x).toBeGreaterThanOrEqual(accountPanelBox.x - 0.5);
      expect(box.x + box.width).toBeLessThanOrEqual(accountPanelBox.x + accountPanelBox.width + 0.5);
    }

    // Verify the See all link is clickable without horizontal scrolling.
    await accountTrigger.click();
    if (!(await notificationsPanel.isVisible())) await notificationsTrigger.click();
    await expect(seeAllLink).toBeVisible();
    await seeAllLink.click();
    await expect(page).toHaveURL(/\/activity/i);
    await expectNoHorizontalOverflow(page);
  }

  await native.close();

  // Enlarging the text alone can also wrap the header controls.
  await page.setViewportSize({ width: 1280, height: 720 });
  await page.goto('/');
  await page.evaluate(() => { document.documentElement.style.fontSize = '200%'; });
  for (const menu of ['.notifications-menu', '.account-menu']) {
    const trigger = page.locator(menu + ' > summary');
    await trigger.press('Enter');
    const panel = page.locator(menu + ' .dropdown-panel');
    await expect(panel).toHaveCSS('position', 'static');
    await expectWithinViewport(page, panel);
    await trigger.press('Escape');
    await expect(trigger).toBeFocused();
    await expect(panel).toBeHidden();
  }

  // At normal desktop text size the panels float to the right.
  await page.goto('/');
  await page.locator('.notifications-menu > summary').click();
  await expect(page.locator('.notifications-panel')).toBeVisible();
  const desktopStyles = await page.locator('.notifications-panel').evaluate(el => {
    const styles = window.getComputedStyle(el);
    return { position: styles.position, right: styles.right };
  });
  expect(desktopStyles.position).toBe('absolute');
  expect(desktopStyles.right).toBe('0px');
});
