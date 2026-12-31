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

async function register(page, request, address, fullName, displayName) {
  await page.goto('/');
  await page.getByRole('link', { name: 'Create an account' }).click();
  await page.getByLabel('Full name').fill(fullName);
  await page.getByLabel('Name others will see').fill(displayName);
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

  await expect(page.getByRole('heading', { name: `Welcome, ${fullName}` })).toBeVisible();
}

test('a member takes two roles, completes a business profile, switches roles and is refused a page', async ({ page, request, browser }) => {
  test.setTimeout(240000);
  const address = `commerce-${randomUUID()}@example.com`;

  await register(page, request, address, 'Cora Commerce', 'Cora');
  await page.getByRole('link', { name: 'Choose marketplace roles' }).click();

  // Select Wholesaler and Customer with Wholesaler as the starting role.
  await page.getByRole('checkbox', { name: /^Wholesaler\b/ }).check();
  await page.getByRole('checkbox', { name: /^Customer\b/ }).check();
  await page.getByRole('radio', { name: 'Wholesaler' }).check();
  await page.locator('summary', { hasText: 'Save roles' }).click();
  await page.getByLabel('I understand that added marketplace roles cannot be removed.').check();
  await page.getByRole('button', { name: 'Confirm and save roles' }).click();

  await expect(page).toHaveURL(/\/commerce\/business/i);
  await expect(page.getByText('Shown publicly:')).toBeVisible();

  await page.goto('/');
  await page.getByRole('link', { name: 'View your checklist' }).click();
  await expect(page.locator('#completion')).toContainText('0 of 5 complete');
  await page.getByRole('link', { name: 'Continue setup' }).click();

  // On a form page, switching asks for confirmation first.
  await page.locator('.account-menu > summary').click();
  await page.getByRole('link', { name: 'Switch to Customer' }).click();
  await expect(page.getByRole('heading', { name: 'Switch to Customer?' })).toBeVisible();
  await expect(page.getByText('Any unsaved input on the previous page will be lost')).toBeVisible();
  await page.getByRole('link', { name: 'Go back' }).click();
  await expect(page).toHaveURL(/\/commerce\/business/i);

  // Complete the business profile.
  await page.getByLabel('Business name').fill('Shannon Valley Foods');
  await page.getByLabel('Contact email').fill('trade@shannonvalley.ie');
  await page.getByLabel('Phone number').fill('061 555 0100');
  await page.getByLabel('VAT number').fill('IE1234567T');
  await page.getByLabel('Address line 1').fill('12 Quay Street');
  await page.getByLabel('Town or village').fill('Athlone, Co. Westmeath');
  await page.getByRole('button', { name: 'Save business profile' }).click();
  await expect(page.getByText('Your business profile is complete.')).toBeVisible();

  await page.locator('.side-rail').getByRole('link', { name: 'Products' }).click();
  await page.getByRole('link', { name: 'Delivery and collection' }).click();
  await page.getByLabel('Offer free collection').check();
  await page.getByLabel('Cork (€)', { exact: true }).fill('4.50');
  await page.getByLabel('Antrim (€)', { exact: true }).fill('0');
  await page.getByRole('button', { name: 'Save delivery settings' }).click();
  await expect(page.getByText('Delivery and collection saved.')).toBeVisible();
  await expect(page.getByLabel('Cork (€)', { exact: true })).toHaveValue(/^4[.]50?$/);
  await expect(page.getByLabel('Antrim (€)', { exact: true })).toHaveValue(/^0([.]00?)?$/);
  await expect(page.getByLabel('Dublin (€)', { exact: true })).toHaveValue('');
  await page.getByRole('link', { name: 'Back to my products' }).click();
  await page.getByLabel('Product name').fill('Carrots');
  await page.getByLabel('SKU', { exact: true }).fill('BOX-1');
  await page.getByLabel('New category', { exact: true }).fill('Vegetables');
  await page.getByLabel('Description', { exact: true }).fill('Fresh carrots');
  await page.getByLabel('Brand', { exact: true }).fill('Shannon');
  await page.getByLabel('Search tags (comma separated)').fill('seasonal, irish');
  await page.getByLabel('Unit of measure').fill('box');
  await page.getByLabel('Minimum order quantity').fill('5');
  await page.getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByText('Product saved as a draft.')).toBeVisible();
  await expect(page.getByText('DRAFT', { exact: true })).toBeVisible();
  await expect(page.getByText('BOX-1 · Vegetables')).toBeVisible();

  await page.getByRole('link', { name: 'Carrots', exact: true }).click();
  await page.getByRole('button', { name: 'Publish', exact: true }).click();
  await expect(page.getByText('At least one product image is required to publish.')).toBeVisible();
  const buffer = await page.getByRole('heading', { name: 'My products' }).screenshot();
  await page.getByLabel('Product images').setInputFiles({ name: 'carrots.png', mimeType: 'image/png', buffer });
  await page.getByRole('button', { name: 'Upload images' }).click();
  await expect(page.getByRole('img', { name: 'Carrots, image 1' })).toBeVisible();
  await page.getByRole('link', { name: 'Manage prices' }).click();
  await page.getByLabel('Unit price (€)').fill('10');
  await page.getByLabel('VAT rate (%)').fill('23');
  await page.getByLabel('From quantity').fill('10');
  await page.getByLabel('Price per unit (€)').fill('8');
  await page.getByRole('button', { name: 'Save prices' }).click();
  await expect(page.getByText('Prices saved.')).toBeVisible();
  await expect(page.getByText(/Customer · €12[.,]30 · Includes VAT/)).toBeVisible();
  await page.getByRole('link', { name: 'Back to product' }).click();
  await page.getByRole('button', { name: 'Publish', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Carrots · ACTIVE' })).toBeVisible();
  const sellerPage = page.url();
  await page.locator('#header-search-input').fill('Shannon seasonal');
  await page.locator('#header-search-input').press('Enter');
  await expect(page.getByRole('heading', { name: 'Product catalogue' })).toBeVisible();
  await expect(page.locator('.product-grid')).toContainText('Out of stock');
  await expect(page.getByLabel('Maximum price (€)')).toBeHidden();
  await page.locator('.catalogue-filters > summary').click();
  await page.getByLabel('Maximum price (€)').fill('9');
  await page.getByLabel('Delivery region').selectOption({ label: 'Cork' });
  await page.getByLabel('Minimum price (€)').fill('10');
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await expect(page.getByLabel('Minimum price (€)')).toHaveAccessibleDescription(/no higher than the maximum price/);
  await expect(page.getByLabel('Maximum price (€)')).toHaveValue('9');
  await expect(page.getByLabel('Delivery region')).toHaveValue('Cork');
  await expect(page.getByLabel('Find products')).toHaveValue('Shannon seasonal');
  await page.getByLabel('Minimum price (€)').clear();
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await expect(page.getByRole('heading', { name: 'No matching products' })).toBeVisible();
  await page.getByRole('link', { name: 'Remove Up to €9' }).click();
  await expect(page.locator('.product-grid')).toContainText('Carrots');
  const resultsUrl = page.url();
  const resultCard = page.locator('.product-grid .card').first();
  await expect(page.getByRole('radio', { name: 'Grid' })).toBeChecked();
  await page.getByRole('radio', { name: 'List' }).check();
  await expect(resultCard).toHaveCSS('display', 'grid');
  await expect(page).toHaveURL(resultsUrl);
  await page.getByRole('radio', { name: 'Grid' }).check();
  await expect(resultCard).toHaveCSS('display', 'block');
  await expect(page).toHaveURL(resultsUrl);
  await page.getByRole('link', { name: 'Clear all filters' }).click();
  await expect(page.getByLabel('Find products')).toHaveValue('Shannon seasonal');
  await page.getByRole('navigation', { name: 'Browse categories' }).getByRole('link', { name: /^Vegetables \(/ }).click();
  await expect(page.getByRole('navigation', { name: 'Category path' })).toContainText('Vegetables');
  await page.locator('.product-grid').getByRole('link', { name: 'Carrots', exact: true }).click();
  await expect(page.getByRole('img', { name: 'Carrots, image 1' })).toBeVisible();
  await page.getByRole('button', { name: 'Notify me when available' }).click();
  await expect(page.getByText(/notify you once/)).toBeVisible();
  const buyerPage = page.url();
  await page.goto('/catalogue');
  await page.getByRole('link', { name: 'My restock notifications' }).click();
  await expect(page.getByRole('heading', { name: 'Carrots', exact: true })).toBeVisible();
  await page.getByRole('region', { name: 'Carrots' })
    .getByRole('button', { name: /Cancel restock notification for Carrots/ }).click();
  await expect(page.getByText('You have no pending restock notifications.')).toBeVisible();
  await page.goto(buyerPage);
  await expect(page.getByRole('button', { name: 'Notify me when available' })).toBeVisible();
  await expect(page.getByText("This is your own product, so you can't buy it.")).toBeVisible();
  await expect(page.getByRole('button', { name: 'Add to cart' })).toHaveCount(0);
  await expect(page.getByRole('table')).toContainText('Volume prices');
  await page.getByLabel('Quantity', { exact: true }).fill('10');
  await page.getByRole('button', { name: 'Update price' }).click();
  await expect(page.locator('.product-overview strong').last()).toHaveText(/€8[.,]00/);
  await page.getByRole('button', { name: 'Shannon Valley Foods' }).click();
  await expect(page.locator('#seller')).toContainText('Not yet rated');
  await page.locator('#seller').getByRole('button', { name: 'Close' }).click();
  await expect(page.locator('#seller')).toBeHidden();
  await page.getByRole('button', { name: 'Shannon Valley Foods' }).click();
  await page.getByRole('link', { name: 'Full seller profile' }).click();
  await expect(page.getByText('Free delivery', { exact: true })).toBeVisible();
  await expect(page.getByText('VAT number IE1234567T')).toBeVisible();
  await page.goto(sellerPage);
  await page.locator('summary', { hasText: 'Remove image 1' }).click();
  await expect(page.getByText(/Removing the last image will return this product to draft/)).toBeVisible();
  await page.getByRole('button', { name: 'Confirm removal of image 1' }).click();
  await expect(page.getByRole('heading', { name: 'Carrots · DRAFT' })).toBeVisible();

  await page.getByRole('link', { name: 'Inventory', exact: true }).click();
  await expect(page.getByText(/No stock set/)).toBeVisible();
  for (const [label, id, bad, good] of [
    ['Available quantity', 'available-error', '-1', '30'],
    ['Low-stock threshold', 'threshold-error', '0', '20']
  ]) {
    const field = page.getByLabel(label);
    const error = page.locator('#' + id);
    await field.fill(bad);
    await page.getByRole('button', { name: 'Save inventory' }).click();
    await expect(error).toBeVisible();
    await expect(error).toContainText('whole number');
    await expect(error).toHaveAttribute('aria-live', 'polite');
    await expect(error).toHaveClass(/field-validation-error/);
    await expect(field).toHaveAttribute('aria-invalid', 'true');
    await expect(field).toHaveClass(/input-validation-error/);
    await field.fill(good);
    await expect(error).toBeEmpty();
    await expect(error).toHaveClass(/field-validation-valid/);
    await expect(field).not.toHaveAttribute('aria-invalid');
    await expect(field).not.toHaveClass(/input-validation-error/);
  }
  await page.getByRole('button', { name: 'Save inventory' }).click();
  await expect(page.getByRole('heading', { name: 'In stock · 30 sellable' })).toBeVisible();
  await page.getByLabel('Available quantity').fill('20');
  await page.getByRole('button', { name: 'Save inventory' }).click();
  await expect(page.getByRole('heading', { name: 'Low stock · 20 sellable' })).toBeVisible();
  await page.getByRole('link', { name: 'Back to my products' }).click();
  await expect(page.getByText(/Low stock · 20 sellable/)).toBeVisible();

  // Switch to Customer in one click from the home page, and verify US-061 chrome adapts.
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Wholesaler dashboard' })).toBeVisible();
  await expect(page.locator('#completion')).toHaveCount(0);
  await expect(page.locator('.role-pill')).toHaveText('Wholesaler');
  await expect(page.locator('#header-search-input')).toHaveAttribute('placeholder', 'Search products, orders and customers');
  await expect(page.locator('.side-rail').getByRole('link', { name: 'Affiliations' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Business profile' })).toBeVisible();
  await page.locator('.account-menu > summary').click();
  await expect(page.locator('.account-menu-panel').getByRole('link', { name: 'Account settings' })).toBeVisible();
  await expect(page.locator('.account-menu-panel').getByRole('link', { name: 'Local sharing' })).toBeVisible();
  await page.getByRole('button', { name: 'Switch to Customer' }).click();
  await expect(page.locator('.role-pill')).toHaveText('Customer');
  await expect(page.locator('#header-search-input')).toHaveAttribute('placeholder', 'Search products, buying groups and local sharing');
  await expect(page.locator('.side-rail').getByRole('link', { name: 'Local sharing' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Business profile' })).toHaveCount(0);

  // Business profile page is refused while active role is Customer.
  const denied = await page.goto('/commerce/business');
  expect(denied.status()).toBe(403);
  await expect(page.getByRole('heading', { name: "You can't open this page" })).toBeVisible();

  // Switch back to Wholesaler without signing in again.
  await page.locator('.account-menu > summary').click();
  await page.getByRole('button', { name: 'Switch to Wholesaler' }).click();
  await expect(page.locator('.role-pill')).toHaveText('Wholesaler');
  await expect(page.locator('.side-rail').getByRole('link', { name: 'Affiliations' })).toBeVisible();
  await page.locator('.side-rail').getByRole('link', { name: 'Affiliations' }).click();
  await expect(page).toHaveURL(/\/commerce\/affiliations/i);
  await expect(page.getByRole('heading', { name: 'Affiliations' })).toBeVisible();
  await page.goto('/commerce/business');
  await expect(page.getByLabel('Business name')).toHaveValue('Shannon Valley Foods');

  // Put the carrots in a child of Vegetables before the next buyer arrives.
  await page.goto(sellerPage);
  await page.getByLabel('New category', { exact: true }).fill('Root vegetables');
  await page.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.getByText('Product updated.')).toBeVisible();
  await page.getByLabel('Product images').setInputFiles({ name: 'carrots.png', mimeType: 'image/png', buffer });
  await page.getByRole('button', { name: 'Upload images' }).click();
  await expect(page.getByRole('img', { name: 'Carrots, image 1' })).toBeVisible();
  await page.getByRole('button', { name: 'Publish', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Carrots · ACTIVE' })).toBeVisible();

  await page.locator('.side-rail').getByRole('link', { name: 'Customers' }).click();
  await expect(page.getByLabel('Private customers pay')).toHaveValue('DueOnReceipt');
  await page.getByLabel('Private customers pay').selectOption({ label: 'Within 14 days' });
  await page.getByLabel('Credit limit (€)').fill('500');
  await page.getByRole('button', { name: 'Save payment terms' }).click();
  await expect(page.getByText('Payment terms saved.')).toBeVisible();
  await page.goto(sellerPage);

  const context = await browser.newContext({ ignoreHTTPSErrors: true });
  const buyer = await context.newPage();
  const buyerAddress = `buyer-${randomUUID()}@example.com`;
  await register(buyer, request, buyerAddress, 'Brid Buyer', 'Brid');
  await expect(buyer.locator('.cart-link')).toHaveCount(0);
  await buyer.getByRole('link', { name: 'Choose marketplace roles' }).click();
  await buyer.getByRole('checkbox', { name: /^Customer\b/ }).check();
  await buyer.locator('summary', { hasText: 'Save roles' }).click();
  await buyer.getByLabel('I understand that added marketplace roles cannot be removed.').check();
  await buyer.getByRole('button', { name: 'Confirm and save roles' }).click();

  await buyer.goto('/');
  const categories = buyer.getByRole('navigation', { name: 'Browse by category' });
  const vegetables = categories.getByRole('link', { name: 'Vegetables', exact: true });
  await expect(buyer.getByRole('heading', { name: 'Frequent categories' })).toHaveCount(0);
  await vegetables.press('Enter');
  const back = categories.getByRole('link').first();
  await expect(back).toHaveAccessibleName('Vegetables');
  await expect(back).toBeFocused();
  await back.click();
  await expect(vegetables).toBeFocused();
  await vegetables.click();
  await categories.getByRole('link', { name: 'Root vegetables', exact: true }).click();
  await expect(buyer.getByRole('navigation', { name: 'Category path' })).toContainText('Root vegetables');
  await buyer.goto('/');
  await expect(buyer.getByRole('navigation', { name: 'Frequent categories' })).toContainText('Root vegetables');

  // The seller changes the price and stock, which shows on the line in the cart.
  await buyer.goto(buyerPage);
  await expect(buyer.locator('.cart-link')).toContainText('0 products');
  // With a marketplace role the cart is the next focus stop after notifications.
  await buyer.locator('.notifications-menu > summary').click();
  await buyer.locator('.notifications-menu a').last().focus();
  await buyer.keyboard.press('Tab');
  await expect(buyer.locator('.notifications-menu')).not.toHaveAttribute('open', '');
  await expect(buyer.locator('.cart-link')).toBeFocused();
  await buyer.keyboard.press('Tab');
  await expect(buyer.locator('.account-menu > summary')).toBeFocused();
  await expect(buyer.locator('.side-rail').getByRole('link', { name: 'Cart' })).toHaveCount(0);
  await buyer.getByLabel('Quantity', { exact: true }).fill('21');
  await buyer.getByRole('button', { name: 'Add to cart' }).click();
  await expect(buyer.getByText('Only 20 left. Enter a smaller quantity.')).toBeVisible();
  await buyer.getByLabel('Quantity', { exact: true }).fill('6');
  await buyer.getByRole('button', { name: 'Add to cart' }).click();
  await expect(buyer.getByText('Added to your cart.')).toBeVisible();
  await expect(buyer.locator('.cart-link')).toContainText('1 product');
  await buyer.locator('.cart-link').click();
  await expect(buyer.getByRole('heading', { name: 'Shannon Valley Foods' })).toBeVisible();
  await expect(buyer.getByText('Payment: Within 14 days')).toBeVisible();
  await expect(buyer.locator('.cart-line-total')).toHaveText('€73.80');
  await buyer.getByLabel('Quantity of Carrots').fill('10');
  await buyer.getByRole('button', { name: 'Update quantity of Carrots' }).click();
  await expect(buyer.getByText('Quantity changed.')).toBeVisible();
  await expect(buyer.locator('.cart-line-total')).toHaveText('€98.40');

  await page.getByRole('link', { name: 'Manage prices' }).click();
  await page.getByLabel('Price per unit (€)').first().fill('9');
  await page.getByRole('button', { name: 'Save prices' }).click();
  await expect(page.getByText('Prices saved.')).toBeVisible();
  await page.goto(sellerPage);
  await page.getByRole('link', { name: 'Inventory', exact: true }).click();
  await page.getByLabel('Available quantity').fill('7');
  await page.getByRole('button', { name: 'Save inventory' }).click();
  await expect(page.getByRole('heading', { name: 'Low stock · 7 sellable' })).toBeVisible();
  await buyer.reload();
  await expect(buyer.getByText('The price changed from €9.84 to €11.07 per box.')).toBeVisible();
  await expect(buyer.getByText('Only 7 left. Choose a smaller quantity.')).toBeVisible();

  // Checkout says the same, and repairs the cart. The buyer then orders with an address that wasn't on file.
  await buyer.getByRole('link', { name: 'Go to checkout' }).click();
  await expect(buyer.getByText('You want 10, but only 7 left.')).toBeVisible();
  const place = buyer.getByRole('button', { name: 'Place order with obligation to pay' });
  await expect(place).toBeDisabled();
  await buyer.getByRole('button', { name: 'Fix my cart' }).click();
  await expect(buyer.getByLabel('Quantity of Carrots')).toHaveValue('7');
  await buyer.getByRole('link', { name: 'Go to checkout' }).click();
  await expect(buyer.getByText('Fill in the address above to see what delivery costs.')).toBeVisible();
  await buyer.getByLabel('Name', { exact: true }).fill('Brid Buyer');
  await buyer.getByLabel('Address line 1').fill('3 Patrick Street');
  await buyer.getByLabel('Town or village').fill('Cork');
  await buyer.getByLabel('County').selectOption('Mayo');
  await buyer.getByLabel('Remember this for my next order').check();
  await buyer.getByRole('button', { name: 'Show the cost for this address' }).click();
  await expect(buyer.getByText("This seller doesn't deliver to Mayo.")).toBeVisible();
  await buyer.getByLabel('County').selectOption('Cork');
  await buyer.getByRole('button', { name: 'Show the cost for this address' }).click();
  await expect(buyer.locator('.totals-sum')).toContainText('€90.60');
  await buyer.getByText('Review and confirm order', { exact: true }).click();
  await buyer.getByLabel('I agree to pay for this order.').check();
  await place.click();
  await expect(buyer.getByText('Enter a phone number, for example')).toBeVisible();
  await buyer.getByLabel('Phone number').fill('021 123 4567');
  await buyer.getByLabel('Your reference').fill('Party');
  await place.click();
  await expect(buyer.getByRole('heading', { name: 'Your order is placed' })).toBeVisible();
  await expect(buyer.locator('.cart-link')).toContainText('0 products');
  await buyer.getByRole('link', { name: /^Order \d+ from Shannon Valley Foods/ }).click();
  await expect(buyer.getByRole('heading', { name: 'Invoice INV-000001' })).toBeVisible();
  const originalViewport = buyer.viewportSize();
  await buyer.setViewportSize({ width: 320, height: 640 });
  const invoiceItems = buyer.getByRole('region', { name: 'Invoice items' });
  await invoiceItems.focus();
  await buyer.keyboard.press('ArrowRight');
  await expect.poll(() => invoiceItems.evaluate(el => el.scrollLeft)).toBeGreaterThan(0);
  await expect(invoiceItems).toHaveCSS('outline-style', 'solid');
  for (const size of ['100%', '200%']) {
    await buyer.evaluate(value => { document.documentElement.style.fontSize = value; }, size);
    const parties = buyer.locator('.parties');
    await expect.poll(() => parties.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true);
  }
  await buyer.evaluate(() => { document.documentElement.style.fontSize = ''; });
  await buyer.setViewportSize(originalViewport);
  await expect(buyer.getByText('Includes €16.94 VAT.')).toBeVisible();
  const order = buyer.url();
  const downloading = buyer.waitForEvent('download');
  await buyer.getByRole('link', { name: 'Download the invoice (PDF)' }).click();
  expect((await downloading).suggestedFilename()).toMatch(/^invoice-000001-order-\d+\.pdf$/);

  // The seller's home page shows the order, the stock that is left and what they earned.
  await page.goto('/');
  await expect(page.getByRole('heading', { name: 'Pending orders 1' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Low stock alerts 1' })).toBeVisible();
  await expect(page.getByText('0 left · alert at 20')).toBeVisible();
  await expect(page.getByText('€73.66', { exact: true })).toBeVisible();
  await expect(page.getByText('Carrots · 7 sold')).toBeVisible();
  await page.getByRole('link', { name: 'View all pending orders' }).click();
  await expect(page.getByRole('row', { name: /Brid Buyer/ })).toBeVisible();
  await page.goto('/activity');
  await page.getByRole('link', { name: /^Brid placed an order with you: order \d+, €90.60/ }).click();
  await expect(page).toHaveURL(order);
  await expect(page.getByText('Brid Buyer, 3 Patrick Street, Cork, Co. Cork')).toBeVisible();
  // The seller sends it, and finds it in the list.
  await page.getByRole('button', { name: 'Start preparing' }).click();
  const nextWeek = new Date(Date.now() + 7 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10);
  await page.getByLabel('Expected delivery date').fill(nextWeek);
  await page.getByLabel('Tracking number (optional)').fill('AB123');
  await page.locator('summary', { hasText: 'Mark as sent' }).click();
  await page.getByLabel('I understand that I cannot cancel this order afterwards.').check();
  await page.getByRole('button', { name: 'Confirm it is sent' }).click();
  await expect(page.locator('summary', { hasText: 'Mark as delivered' })).toBeVisible();
  await page.getByRole('link', { name: 'Orders received' }).click();
  await page.getByLabel('Buyer or order number').fill('Brid');
  await page.getByRole('combobox', { name: 'Order' }).selectOption({ label: 'Sent' });
  await page.getByRole('button', { name: 'Filter' }).click();
  await expect(page.getByRole('row', { name: /Brid Buyer/ })).toContainText('due in 14 days');
  await page.goto(order);
  await page.locator('summary', { hasText: 'Mark as delivered' }).click();
  await page.getByRole('button', { name: 'Confirm delivery' }).click();
  await expect(page.getByText('The buyer has 14 days to say that something is wrong.')).toBeVisible();
  // The buyer says what is wrong, and the seller answers.
  await buyer.goto(order);
  await buyer.getByText('Something is wrong').click();
  await buyer.getByLabel('What is wrong?').fill('One box is damaged.');
  await buyer.getByRole('button', { name: 'Tell the seller' }).click();
  await expect(buyer.getByRole('heading', { name: 'You said that something is wrong' })).toBeVisible();
  await page.reload();
  await expect(page.getByText('One box is damaged.')).toBeVisible();
  await page.getByLabel('Write to Brid Buyer').fill('Sorry. You get a credit note for it.');
  await page.getByRole('button', { name: 'Send', exact: true }).click();
  await expect(page.getByText('Your message is sent.')).toBeVisible();
  // The buyer pays a part, and gets a credit note for some of the rest.
  await page.getByLabel('Amount (€)').fill('20.60');
  await page.getByLabel('Reference (optional)').fill('SEPA 7781');
  await page.getByRole('button', { name: 'Record the payment' }).click();
  await expect(page.getByText('The payment is recorded, and the buyer knows.')).toBeVisible();
  await expect(page.getByLabel('Amount (€)')).toHaveValue('70.00');
  await page.getByText('Give a credit note', { exact: true }).click();
  await page.getByLabel('Amount with VAT (€)').fill('10');
  await page.getByLabel('What is it for?').fill('One box was damaged.');
  await page.getByLabel(/I have checked the amount/).check();
  await page.getByRole('button', { name: 'Give the credit note for good' }).click();
  await expect(page.getByText('€60.00 is left to pay.')).toBeVisible();
  await expect(page.getByRole('link', { name: 'Download credit note CN-000001 (PDF)' })).toBeVisible();
  const undoPayment = page.locator('summary', { hasText: 'Undo this payment' });
  await expect(undoPayment).toHaveAccessibleName(/^Undo this payment of €/);
  await undoPayment.click();
  await page.getByLabel('Why do you undo it?').fill('It was for another order.');
  await page.getByRole('button', { name: 'Undo it' }).click();
  await expect(page.getByText('€80.60 is left to pay.')).toBeVisible();
  await expect(page.getByText('It was for another order.')).toBeVisible();
  await page.getByRole('link', { name: 'Payment terms for this buyer' }).click();
  await expect(page.getByRole('heading', { name: 'Brid', exact: true })).toBeVisible();
  await page.goto('/buyers');
  await expect(page.getByRole('row', { name: /Brid/ })).toContainText('€80.60');

  // That settles it. Later the buyer changes their mind about all of it.
  await buyer.reload();
  await expect(buyer.getByText('Sorry. You get a credit note for it.')).toBeVisible();
  await buyer.getByText('It is settled').click();
  await buyer.getByRole('button', { name: 'Close the dispute' }).click();
  await expect(buyer.getByText('The dispute is closed, and the order is complete.')).toBeVisible();
  // Both rate each other, and nobody sees who wrote it.
  await buyer.getByLabel('Your rating').selectOption({ label: '4, good' });
  await buyer.getByLabel('Quality of the products').check();
  await buyer.getByLabel('What should others know? (optional)').fill('Tasty, but some were frozen.');
  await buyer.locator('summary', { hasText: 'Publish rating' }).click();
  await buyer.getByLabel('I understand that I can rate this order only once.').check();
  await buyer.getByRole('button', { name: 'Confirm and publish' }).click();
  await expect(buyer.getByRole('heading', { name: 'Your rating of Shannon Valley Foods' })).toBeVisible();
  await page.goto(order);
  await expect(page.getByText('Rated by sellers: Not yet rated')).toBeVisible();
  await page.getByLabel('Your rating').selectOption({ label: '5, excellent' });
  await page.locator('summary', { hasText: 'Publish rating' }).click();
  await page.getByLabel('I understand that I can rate this order only once.').check();
  await page.getByRole('button', { name: 'Confirm and publish' }).click();
  await expect(page.getByText('Rated by sellers: 5.0 out of 5 (1 rating)')).toBeVisible();
  await buyer.getByRole('link', { name: 'Withdraw from contract here' }).click();
  await buyer.getByLabel(/I have reviewed the selected products/).check();
  await buyer.getByRole('button', { name: 'Confirm withdrawal' }).click();
  await expect(buyer.getByText('Choose at least one product.')).toBeVisible();
  await expect(buyer.getByLabel(/Carrots, 7 × box/)).toHaveAccessibleDescription('Choose at least one product.');
  await buyer.getByLabel(/Carrots, 7 × box/).check();
  await buyer.getByLabel(/I have reviewed the selected products/).check();
  await buyer.getByRole('button', { name: 'Confirm withdrawal' }).click();
  await expect(buyer.getByText('This invoice is void, so nothing has to be paid.')).toBeVisible();
  await expect(buyer.getByText('You changed your mind', { exact: true })).toBeVisible();
  await linkFromEmail(request, buyerAddress, 'You withdrew from your purchase');
  // They order it again after all, and find it in the cart.
  await buyer.getByRole('link', { name: 'Order again' }).click();
  await buyer.getByRole('button', { name: 'Copy into my cart' }).click();
  await expect(buyer.getByText("Nothing was copied. You can't buy now: Carrots.")).toBeVisible();
  await page.goto(sellerPage);
  await page.getByRole('link', { name: 'Inventory', exact: true }).click();
  await page.getByLabel('Available quantity').fill('6');
  await page.getByRole('button', { name: 'Save inventory' }).click();
  await expect(page.getByRole('heading', { name: 'Low stock · 6 sellable' })).toBeVisible();
  await buyer.goto(order);
  await buyer.getByRole('link', { name: 'Order again' }).click();
  await buyer.getByRole('button', { name: 'Copy into my cart' }).click();
  await expect(buyer.getByText('Quantities changed to what you can buy: Carrots (6 instead of 7).')).toBeVisible();
  await expect(buyer.getByLabel('Quantity of Carrots')).toHaveValue('6');
  await buyer.getByRole('link', { name: 'Shannon Valley Foods' }).click();
  await expect(buyer.getByText('Tasty, but some were frozen.')).toBeVisible();
  const [businessId] = buyer.url().match(/[0-9a-f-]{36}/);
  await expect(buyer.getByText(/^A customer, /)).toBeVisible();
  await buyer.getByRole('link', { name: 'Report this rating' }).click();
  await expect(buyer.getByRole('heading', { name: 'Report this rating' })).toBeVisible();
  await context.close();
  await page.goto('/buyers');
  await page.getByLabel('How to pay you').fill('Bank transfer to Shannon Valley Foods\nIBAN IE29 AIBK 9311 5212 3456 78');
  await page.getByRole('button', { name: 'Save payment terms' }).click();
  await expect(page.getByLabel('How to pay you')).toHaveValue(/IBAN IE29/);

  // A salesperson asks to represent the wholesaler, who accepts on their home page.
  const salesContext = await browser.newContext({ ignoreHTTPSErrors: true });
  const sales = await salesContext.newPage();
  await register(sales, request, `sales-${randomUUID()}@example.com`, 'Sam Sales', 'Sam');
  await sales.getByRole('link', { name: 'Choose marketplace roles' }).click();
  await sales.getByRole('checkbox', { name: /^Salesperson\b/ }).check();
  await sales.locator('summary', { hasText: 'Save roles' }).click();
  await sales.getByLabel('I understand that added marketplace roles cannot be removed.').check();
  await sales.getByRole('button', { name: 'Confirm and save roles' }).click();
  await sales.goto('/commerce/wholesalers?query=Shannon%20Valley%20Foods');
  await sales.locator('form', { has: sales.locator(`input[value="${businessId}"]`) }).getByRole('button', { name: 'Ask to represent' }).click();
  await expect(sales.getByText('Affiliation request sent.')).toBeVisible();
  await expect(sales.getByRole('link', { name: /^Manage products/ })).toHaveCount(0);
  await page.goto('/');
  await page.getByRole('button', { name: 'Accept Sam' }).click();
  await expect(page.getByText('Affiliation request accepted.')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Affiliation requests 0' })).toBeVisible();
  // They now edit the wholesaler's product, and the wholesaler sees who did it.
  await sales.goto('/');
  await sales.getByRole('link', { name: 'Shannon Valley Foods' }).click();
  await expect(sales.getByRole('heading', { name: 'Products of Shannon Valley Foods' })).toBeVisible();
  await sales.getByRole('link', { name: 'Carrots', exact: true }).click();
  await expect(sales.getByText('Delete product')).toHaveCount(0);
  await sales.getByLabel('Brand').fill('Shannon');
  await sales.getByRole('button', { name: 'Save changes' }).click();
  await expect(sales.getByText('Product updated.')).toBeVisible();
  await sales.getByRole('link', { name: 'Inventory', exact: true }).click();
  await sales.getByRole('link', { name: 'Back to the products' }).click();
  await expect(sales.getByRole('heading', { name: 'Products of Shannon Valley Foods' })).toBeVisible();
  await salesContext.close();
  await page.goto(sellerPage);
  await page.getByText('Who changed this product').click();
  await expect(page.getByText(/^Details changed by Sam, /)).toBeVisible();

  // Leave nothing for sale, so that the test can run again on the same database.
  await page.goto(sellerPage);
  await page.getByRole('button', { name: 'Pause', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Carrots · PAUSED' })).toBeVisible();
});
