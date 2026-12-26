const { test, expect } = require('@playwright/test');
const { authenticate } = require('./auth');

/** A small photo, drawn in the browser. */
async function photo(page, name, colour) {
  const data = await page.evaluate(fill => {
    const canvas = document.createElement('canvas');
    canvas.width = 640;
    canvas.height = 480;
    const context = canvas.getContext('2d');
    context.fillStyle = fill;
    context.fillRect(0, 0, 640, 480);
    return canvas.toDataURL('image/png').split(',')[1];
  }, colour);
  return { name, mimeType: 'image/png', buffer: Buffer.from(data, 'base64') };
}

test('a member lends an item, a visitor finds it nearby, and it goes when marked unavailable', async ({ page, browser }) => {
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(page);
  await page.getByRole('link', { name: 'See your profile' }).click();
  await page.getByRole('link', { name: /your location/ }).click();
  await page.getByLabel('Town or village').fill('Mullingar, Co. Westmeath');
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Near Mullingar, Co. Westmeath')).toBeVisible();
  const profile = page.url();

  const title = `Ladder ${Date.now()}`;
  await page.goto('/');
  await page.getByRole('link', { name: 'Lend an item' }).click();
  await expect(page.getByLabel('Pickup area')).toHaveValue('Mullingar, Co. Westmeath');
  await page.getByLabel('What is it?').fill(title);
  await page.getByLabel('Description').fill('Six metres.\nCollect at the weekend.');
  const photos = [await photo(page, 'front.png', 'teal'), await photo(page, 'back.png', 'orange')];
  await page.getByLabel('Photos').setInputFiles(photos);
  await page.getByLabel('Pickup area').fill('Somewhere');
  await page.getByRole('button', { name: 'Publish' }).click();
  await expect(page.getByText('Choose a place from the list.')).toBeVisible();

  await page.getByLabel('Pickup area').fill('Athlone, Co. Westmeath');
  await page.getByLabel('Photos').setInputFiles(photos);
  await page.getByRole('button', { name: 'Publish' }).click();
  await expect(page.getByRole('heading', { name: title })).toBeVisible();
  await expect(page.getByText('Available to borrow')).toBeVisible();
  for (const image of await page.getByRole('img').all())
    await expect.poll(() => image.evaluate(element => element.naturalWidth)).toBe(640);

  const listing = page.url();

  const visitorContext = await browser.newContext();
  const visitor = await visitorContext.newPage();
  await visitor.goto('/');
  await visitor.getByRole('link', { name: 'Browse near you' }).click();
  await visitor.getByLabel('Town or village').fill('mullingar, co. westmeath');
  await visitor.getByLabel('Distance').selectOption('Within 10 km');
  await visitor.getByRole('button', { name: 'Search' }).click();
  await expect(visitor.getByRole('heading', { name: 'Mullingar, Co. Westmeath' })).toBeVisible();
  await expect(visitor.getByRole('link', { name: title })).toHaveCount(0);
  await visitor.getByLabel('Distance').selectOption('Within 50 km');
  await visitor.getByRole('button', { name: 'Search' }).click();
  const search = visitor.url();
  await expect(visitor.getByRole('listitem').filter({ hasText: title })).toContainText('Athlone, Co. Westmeath, about');
  await visitor.getByRole('link', { name: title }).click();
  await expect(visitor.getByRole('heading', { name: title })).toBeVisible();
  await expect.poll(() => visitor.getByRole('img').first().evaluate(element => element.naturalWidth)).toBe(640);
  await expect(visitor.getByRole('button', { name: 'Mark unavailable' })).toHaveCount(0);

  await page.getByRole('button', { name: 'Mark unavailable' }).click();
  await expect(page.getByText('Not available at the moment')).toBeVisible();
  await visitor.goto(search);
  await expect(visitor.getByRole('heading', { name: 'Mullingar, Co. Westmeath' })).toBeVisible();
  await expect(visitor.getByRole('link', { name: title })).toHaveCount(0);

  await visitor.getByRole('link', { name: 'Sign in' }).click();
  await authenticate(visitor);
  await expect(visitor).toHaveURL(search);
  await visitorContext.close();
  await page.goto(profile);
  await expect(page.getByRole('listitem').filter({ hasText: title })).toContainText('Not available at the moment');

  await page.goto(listing);
  await page.getByText('Delete this listing').click();
  await page.getByRole('button', { name: 'Delete for good' }).click();
  await page.goto(listing);
  await expect(page.getByRole('heading', { name: 'Listing not found' })).toBeVisible();
});

test('a member shares produce, and edits it', async ({ page }) => {
  await page.goto('/listings/new?kind=Produce');
  await authenticate(page);
  const title = `Apples ${Date.now()}`;
  const tomorrow = new Date(Date.now() + 24 * 60 * 60 * 1000).toISOString().slice(0, 10);
  await page.getByLabel('What is it?').fill(title);
  await page.getByLabel('Description').fill('Bramleys.');
  await page.getByLabel('How much is there?').fill('3 kg');
  await page.getByLabel('Use by').fill(tomorrow);
  await page.getByLabel('Photos').setInputFiles([await photo(page, 'one.png', 'green'), await photo(page, 'two.png', 'red')]);
  await page.getByLabel('Pickup area').fill('Birr, Co. Offaly');
  await page.getByRole('button', { name: 'Publish' }).click();
  await expect(page.getByText('3 kg. Use by')).toBeVisible();

  await page.getByRole('link', { name: 'Edit', exact: true }).click();
  await expect(page.getByLabel('Use by')).toHaveValue(tomorrow);
  await page.getByLabel('How much is there?').fill('1 bag');
  await page.getByRole('checkbox', { name: 'Photo 1' }).uncheck();
  await page.getByRole('checkbox', { name: 'Photo 2' }).uncheck();
  await page.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.getByText('Have 1 to 5 photos.')).toBeVisible();
  await expect(page.getByLabel('How much is there?')).toHaveValue('1 bag');
  await page.getByRole('checkbox', { name: 'Photo 2' }).check();
  await page.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.getByText('1 bag. Use by')).toBeVisible();
  await expect(page.getByRole('img')).toHaveCount(1);

  await page.goto('/listings?place=Birr, Co. Offaly&radius=10');
  await expect(page.getByRole('listitem').filter({ hasText: title })).toContainText('1 bag, use by');
  await page.getByLabel('Show').selectOption('Items to borrow');
  await page.locator('main').getByRole('button', { name: 'Search' }).click();
  await expect(page.getByLabel('Show')).toHaveValue('Item');
  await expect(page.getByRole('link', { name: title })).toHaveCount(0);

  await page.goBack();
  await page.getByRole('link', { name: title }).click();
  await page.getByText('Delete this listing').click();
  await page.getByRole('button', { name: 'Delete for good' }).click();
});
