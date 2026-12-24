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

test('a member sets a location, lends an item, marks it unavailable and deletes it', async ({ page }) => {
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

  await page.getByRole('button', { name: 'Mark unavailable' }).click();
  await expect(page.getByText('Not available at the moment')).toBeVisible();
  const listing = page.url();
  await page.goto(profile);
  await expect(page.getByRole('listitem').filter({ hasText: title })).toContainText('Not available at the moment');

  await page.goto(listing);
  await page.getByText('Delete this listing').click();
  await page.getByRole('button', { name: 'Delete for good' }).click();
  await page.goto(listing);
  await expect(page.getByRole('heading', { name: 'Listing not found' })).toBeVisible();
});
