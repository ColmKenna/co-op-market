const { createHmac, randomUUID } = require('node:crypto');
const { readFileSync } = require('node:fs');
const { inflateRawSync } = require('node:zlib');
const { test, expect } = require('@playwright/test');
const { identity, authenticate } = require('./auth');

const mailbox = 'http://localhost:8025';
const password = 'Browser123!';

/** Waits for an email in the development mailbox and returns its last link. */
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

/** The code an authenticator app would show (RFC 6238). */
function totp(key) {
  const alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';
  const bits = [...key.replaceAll(' ', '').toUpperCase()]
    .map(letter => alphabet.indexOf(letter).toString(2).padStart(5, '0')).join('');
  const secret = Buffer.from(bits.match(/.{8}/g).map(byte => parseInt(byte, 2)));
  const counter = Buffer.alloc(8);
  counter.writeBigUInt64BE(BigInt(Math.floor(Date.now() / 30000)));
  const hash = createHmac('sha1', secret).update(counter).digest();
  const value = hash.readUInt32BE(hash.at(-1) & 0xf) & 0x7fffffff;
  return String(value % 1000000).padStart(6, '0');
}

/** Reads the text of one file in a ZIP file. */
function unzip(path, name) {
  const zip = readFileSync(path);
  for (let at = zip.indexOf('PK\x01\x02'); at >= 0; at = zip.indexOf('PK\x01\x02', at + 4)) {
    if (zip.toString('utf8', at + 46, at + 46 + zip.readUInt16LE(at + 28)) !== name) continue;
    const size = zip.readUInt32LE(at + 20);
    const header = zip.readUInt32LE(at + 42);
    const start = header + 30 + zip.readUInt16LE(header + 26) + zip.readUInt16LE(header + 28);
    return inflateRawSync(zip.subarray(start, start + size)).toString('utf8');
  }
  throw new Error(`${name} is not in the ZIP file`);
}

async function openActivity(page) {
  await page.locator('.notifications-menu > summary').click();
  await page.getByRole('link', { name: 'See all' }).click();
}

async function signIn(page, address, secret) {
  await page.goto(identity + '/Account/Login');
  await page.getByLabel('Email address').fill(address);
  await page.getByLabel('Password').fill(secret);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

async function register(page, address, fullName, displayName) {
  await page.getByLabel('Full name').fill(fullName);
  await page.getByLabel('Name others will see').fill(displayName);
  await page.getByLabel('Email').fill(address);
  await page.getByLabel('Password', { exact: false }).first().fill(password);
  await page.getByLabel('Confirm password').fill(password);
  await page.getByLabel('I am 18 or older').check();
  await page.getByText('Read the privacy notice').click();
  await expect(page.getByRole('heading', { name: 'What we keep' })).toBeVisible();
  await page.getByLabel('I agree to the privacy notice').check();
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page.getByRole('heading', { name: 'Check your email' })).toBeVisible();
}

test('a visitor registers, confirms in another browser, gets a member profile, resets the password, downloads their data and deletes the account', async ({ page, request, browser, baseURL }) => {
  test.setTimeout(300000);
  const address = `member-${randomUUID()}@example.com`;
  await page.goto('/');
  await page.getByRole('link', { name: 'Create an account' }).click();
  await register(page, address, 'Mary Member', 'Mairead');

  const phone = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const other = await phone.newPage();
  await other.goto(await linkFromEmail(request, address, 'Confirm'));
  await other.getByRole('button', { name: 'Confirm email address' }).click();
  await other.getByRole('link', { name: 'Sign in to coop-market' }).click();
  await other.getByLabel('Email address').fill(address);
  await other.getByLabel('Password').fill(password);
  await other.getByRole('button', { name: 'Sign in' }).click();

  await expect(other.getByRole('heading', { name: 'Welcome, Mary Member' })).toBeVisible();
  await other.getByRole('link', { name: 'See your profile' }).click();
  await expect(other.getByRole('heading', { name: 'Mairead' })).toBeVisible();
  await expect(other.getByText('Not yet verified')).toBeVisible();
  await expect(other.locator('main')).not.toContainText('Mary Member');
  await expect(other.locator('main')).not.toContainText(address);

  // Someone who resets their password here is signed out of the website there.
  await page.goto('/');
  await page.getByRole('link', { name: 'Sign in' }).click();
  await page.getByRole('link', { name: 'Forgot your password?' }).click();
  await page.getByLabel('Email').fill(address);
  await page.getByRole('button', { name: 'Send link' }).click();
  await page.goto(await linkFromEmail(request, address, 'Reset'));
  await page.getByLabel('New password', { exact: true }).fill(password + '2');
  await page.getByLabel('Confirm new password').fill(password + '2');
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByText('Your password was changed')).toBeVisible();
  await other.goto('/');
  await expect(other.getByRole('link', { name: 'Sign in' })).toBeVisible();

  // Signing in with the new password still works, and goes back to the website.
  await page.getByLabel('Email address').fill(address);
  await page.getByLabel('Password').fill(password + '2');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: 'Welcome, Mary Member' })).toBeVisible();

  // The member deletes the account, which signs them out on both devices.
  await other.getByRole('link', { name: 'Sign in' }).click();
  await other.getByLabel('Email address').fill(address);
  await other.getByLabel('Password').fill(password + '2');
  await other.getByRole('button', { name: 'Sign in' }).click();
  await expect(other.getByRole('heading', { name: 'Welcome, Mary Member' })).toBeVisible();
  await page.getByRole('link', { name: 'See your profile' }).click();
  const profile = page.url();
  await page.getByRole('link', { name: 'Pause or delete my account' }).click();
  await page.getByRole('link', { name: 'download your data' }).click();
  const downloading = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download my data' }).click();
  const download = await downloading;
  expect(download.suggestedFilename()).toMatch(/^coop-market-data-\d{4}-\d\d-\d\d\.zip$/);
  const file = await download.path();
  const data = JSON.parse(unzip(file, 'your-data.json'));
  expect([data.account.fullName, data.account.emailAddress, data.profile.name]).toEqual(['Mary Member', address, 'Mairead']);
  const copy = await phone.newPage();
  await copy.setContent(unzip(file, 'your-data.html'));
  await expect(copy.getByRole('heading', { name: 'Your coop-market data' })).toBeVisible();
  await expect(copy.getByText('Mary Member')).toBeVisible();
  await copy.close();
  await page.goto(profile);
  await page.getByRole('link', { name: 'Pause or delete my account' }).click();
  await page.locator('summary', { hasText: 'Delete my account for good' }).click();
  await page.getByRole('button', { name: 'Confirm permanent deletion' }).click();
  await expect(page.getByRole('heading', { name: 'We are deleting your account' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Sign in' })).toBeVisible();
  await other.goto('/');
  await expect(other.getByRole('link', { name: 'Sign in' })).toBeVisible();

  // It takes a minute or two until everything is gone. One email confirms it, and the password no longer works.
  await expect.poll(async () => {
    const query = encodeURIComponent(`to:"${address}" subject:"deleted"`);
    return (await (await request.get(`${mailbox}/api/v1/search?query=${query}`)).json()).messages.length;
  }, { timeout: 180000 }).toBe(1);
  await page.goto(profile);
  await page.getByLabel('Email address').fill(address);
  await page.getByLabel('Password').fill(password + '2');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByLabel('Password')).toBeVisible();
  await expect(page).toHaveURL(/Account\/Login/);
  await phone.close();
});

test('a visitor who wants to borrow joins, confirms on another device and returns to the item', async ({ page, request, browser, baseURL }) => {
  // The seeded member lends something.
  const lender = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const lending = await lender.newPage();
  await lending.goto('/listings/new');
  await authenticate(lending);
  const title = `Tent ${Date.now()}`;
  await lending.getByLabel('What is it?').fill(title);
  await lending.getByLabel('Description').fill('Sleeps four.');
  await lending.getByLabel('Pickup area').fill('Westport, Co. Mayo');
  await lending.getByLabel('Photos').setInputFiles({ name: 'tent.png', mimeType: 'image/png', buffer: await lending.screenshot() });
  await lending.getByRole('button', { name: 'Publish' }).click();
  await expect(lending.getByRole('heading', { name: title })).toBeVisible();

  await page.goto('/listings?place=Westport, Co. Mayo&radius=10');
  await page.getByRole('link', { name: title }).click();
  const item = page.url();
  await page.getByText('Ask to borrow', { exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Join to borrow this' })).toBeVisible();

  // Changing your mind leads back to the item, and from there to the same search.
  await page.getByRole('link', { name: 'Create an account' }).click();
  await page.getByRole('link', { name: 'Back to coop-market' }).click();
  await expect(page).toHaveURL(item);
  await page.getByRole('link', { name: 'Back to what\'s near Westport, Co. Mayo' }).click();
  await expect(page.getByLabel('Distance')).toHaveValue('10');
  await expect(page.getByLabel('Town or village')).toHaveValue('Westport, Co. Mayo');

  await page.getByRole('link', { name: title }).click();
  await page.getByText('Ask to borrow', { exact: true }).click();
  await page.getByRole('link', { name: 'Create an account' }).click();
  const address = `borrower-${randomUUID()}@example.com`;
  await register(page, address, 'Bríd Borrower', 'Bríd');

  const phone = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const other = await phone.newPage();
  await other.goto(await linkFromEmail(request, address, 'Confirm'));
  await other.getByRole('button', { name: 'Confirm email address' }).click();
  await other.getByRole('link', { name: 'Sign in to coop-market' }).click();
  await other.getByLabel('Email address').fill(address);
  await other.getByLabel('Password').fill(password);
  await other.getByRole('button', { name: 'Sign in' }).click();
  await expect(other).toHaveURL(item);
  await expect(other.getByRole('heading', { name: title })).toBeVisible();
  await expect(other.locator('.account-menu > summary')).toBeVisible();

  // The new member asks for it, and the owner says yes.
  await other.getByRole('link', { name: 'Ask to borrow' }).click();
  await other.getByLabel('What do you need it for?').fill('A weekend in Achill.');
  await other.getByLabel('When would suit you?').fill('Friday to Sunday');
  await other.getByRole('button', { name: 'Send request' }).click();
  await expect(other.getByText('to answer. It closes on')).toBeVisible();
  await other.goto(item);
  await expect(other.getByText('You have asked for this.')).toBeVisible();
  await expect(other.getByRole('link', { name: 'Ask to borrow' })).toHaveCount(0);

  await lending.reload();
  await expect(lending.locator('.notifications-menu > summary')).toHaveText(/Notifications\s+\d+\s*new/);
  await lending.locator('.notifications-menu > summary').click();
  await expect(lending.locator('.notifications-list li').filter({ hasText: `Bríd asked for your listing: ${title}` })).toContainText('New. ');
  await lending.getByRole('link', { name: 'See all' }).click();
  await expect(lending.locator('.notifications-menu > summary')).toHaveText(/^\s*Notifications\s*$/);
  await lending.locator('.notifications-menu > summary').click();
  await expect(lending.locator('.notifications-list li').filter({ hasText: `Bríd asked for your listing: ${title}` })).not.toContainText('New. ');
  await lending.locator('.notifications-menu > summary').click();
  await lending.getByRole('link', { name: `Bríd asked for your listing: ${title}` }).click();
  await expect(lending.getByText('A weekend in Achill.')).toBeVisible();
  await expect(lending.getByText('Not yet verified.')).toBeVisible();
  await lending.getByRole('button', { name: 'Say yes' }).click();
  await expect(lending.getByText('You said yes.')).toBeVisible();

  await other.reload();
  await expect(other.locator('.notifications-menu > summary')).toHaveText(/Notifications\s+1\s*new/);
  await openActivity(other);
  await other.getByRole('link', { name: `said yes to your request: ${title}` }).click();
  await expect(other.getByText('said yes.')).toBeVisible();

  // They agree terms, and nobody else can find the item. Cancelling offers it again.
  await other.getByLabel(/^Write to /).fill('Is six o’clock on Friday all right?');
  await other.getByRole('button', { name: 'Send message' }).click();
  await expect(other.getByRole('listitem').filter({ hasText: 'six o’clock' })).toBeVisible();
  await other.getByLabel('What do you give in return?').fill('A jar of honey');
  await other.getByLabel('Back by').fill(new Date(Date.now() + 3 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10));
  await other.getByRole('button', { name: 'Send proposal' }).click();
  await expect(other.getByRole('heading', { name: /to accept$/ })).toBeVisible();

  await lending.reload();
  await expect(lending.getByText('Is six o’clock on Friday all right?')).toBeVisible();
  await lending.getByRole('button', { name: 'Accept these terms' }).click();
  await expect(lending.getByText('You and Bríd agreed terms.')).toBeVisible();
  await page.goto('/listings?place=Westport, Co. Mayo&radius=10');
  await expect(page.getByLabel('Distance')).toHaveValue('10');
  await expect(page.getByRole('link', { name: title })).toHaveCount(0);

  await other.reload();
  await other.getByText('Cancel what you agreed').click();
  await other.getByLabel('Why?').fill('It will rain all weekend.');
  await other.getByRole('button', { name: 'Cancel for good' }).click();
  await expect(other.getByText('You ended this.')).toBeVisible();
  await lending.reload();
  await expect(lending.getByText('It will rain all weekend.')).toBeVisible();
  await page.reload();
  await expect(page.getByRole('link', { name: title })).toBeVisible();

  // The borrower reports what was written. A moderator reads it, and warns the owner.
  await other.getByRole('link', { name: 'Report this conversation' }).click();
  await other.getByLabel('What is wrong?').selectOption('It is dishonest');
  await other.getByLabel('What happened?').fill('The tent was promised twice.');
  await other.getByRole('button', { name: 'Send report' }).click();
  await expect(other.getByText('We received your report.')).toBeVisible();
  const desk = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const moderator = await desk.newPage();
  await moderator.goto('/activity');
  await authenticate(moderator, true);
  await moderator.getByRole('link', { name: 'Reports to review' }).click();
  await moderator.getByRole('link', { name: new RegExp(`^Conversation with .*${title}`) }).click();
  await expect(moderator.getByText('The tent was promised twice.')).toBeVisible();
  await expect(moderator.getByText('Is six o’clock on Friday all right?')).toHaveCount(0);
  await moderator.locator('summary', { hasText: 'Read the conversation' }).click();
  await moderator.getByRole('button', { name: 'Confirm and read conversation' }).click();
  await expect(moderator.getByText('Is six o’clock on Friday all right?')).toBeVisible();
  await expect(moderator.getByText('Conversation read')).toBeVisible();
  await moderator.getByLabel('Severity').selectOption('Low');
  await moderator.getByRole('button', { name: 'Save severity' }).click();
  await expect(moderator.getByText('Severity set to low')).toBeVisible();
  await moderator.getByLabel('What should happen?').selectOption('Warn the member');
  await moderator.locator('summary', { hasText: 'Close the case' }).click();
  await moderator.getByRole('button', { name: 'Confirm and close the case' }).click();
  await expect(moderator.getByText('Give the reason.')).toBeVisible();
  await moderator.getByLabel('Why?').fill('Promise an item to one member at a time.');
  await moderator.locator('summary', { hasText: 'Close the case' }).click();
  await moderator.getByRole('button', { name: 'Confirm and close the case' }).click();
  await expect(moderator.getByText('Member warned.')).toBeVisible();

  await lending.goto('/activity');
  await lending.getByRole('link', { name: 'You received a formal warning' }).first().click();
  await expect(lending.getByText('Promise an item to one member at a time.')).toBeVisible();
  await expect(lending.getByText('promised twice')).toHaveCount(0);
  await other.goto('/activity');
  await other.getByRole('link', { name: `We acted on your report about ${title}` }).click();
  await expect(other.getByText('A moderator agreed with you and acted on it.')).toBeVisible();

  // The borrower gets verified, and the owner sees it.
  await other.goto('/members/verify');
  await other.getByLabel('Who I am').check();
  await other.getByLabel('Photos').setInputFiles({ name: 'passport.png', mimeType: 'image/png', buffer: await other.screenshot() });
  await other.getByRole('button', { name: 'Send for checking' }).click();
  await expect(other.getByRole('heading', { name: 'Verification pending' })).toBeVisible();
  const office = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const administrator = await office.newPage();
  await administrator.goto('/activity');
  await authenticate(administrator, true);
  await administrator.getByRole('link', { name: 'Members to verify' }).click();
  await administrator.getByRole('link', { name: 'Bríd' }).last().click();
  await expect(administrator.getByText('Bríd Borrower')).toBeVisible();
  const evidence = administrator.getByRole('img', { name: 'Photo 1 of 1' });
  await expect.poll(() => evidence.evaluate(element => element.naturalWidth)).toBeGreaterThan(0);
  await administrator.locator('summary', { hasText: 'Approve' }).click();
  await administrator.getByRole('button', { name: 'Confirm approval' }).click();
  await expect(administrator.getByRole('heading', { name: 'Approved' })).toBeVisible();
  await expect(evidence).toHaveCount(0);
  await office.close();
  await other.goto('/activity');
  await other.getByRole('link', { name: 'You are verified now' }).click();
  await expect(other.getByText(/Identity verified on/)).toBeVisible();
  const borrower = other.url();
  await lending.goto(borrower);
  await expect(lending.getByText(/Identity verified on/)).toBeVisible();
  await expect(lending.getByText('you need to have your own identity or address verified first')).toBeVisible();

  // Now that they are verified, they can vouch for the owner, and take that back.
  await other.goto(item);
  await other.getByRole('link', { name: 'Test User' }).click();
  await other.getByRole('button', { name: 'Vouch for Test User' }).click();
  await expect(other.getByText(/vouch(es)? for them\./)).toBeVisible();
  await lending.goto('/activity');
  await lending.getByRole('link', { name: 'Bríd vouches for you' }).first().click();
  await expect(lending.getByRole('link', { name: 'Bríd' }).first()).toBeVisible();
  await other.getByRole('button', { name: 'Withdraw your vouch' }).click();
  await expect(other.getByRole('button', { name: 'Vouch for Test User' })).toBeVisible();

  // While the owner blocks them, the item looks unavailable to them.
  await lending.goto(borrower);
  await lending.getByText('Block this member').click();
  await lending.getByRole('button', { name: 'Block Bríd' }).click();
  await expect(lending.getByText('You blocked Bríd')).toBeVisible();
  await other.goto(item);
  await expect(other.getByText('Not available at the moment')).toBeVisible();
  await expect(other.getByRole('link', { name: 'Ask to borrow' })).toHaveCount(0);
  await lending.goto('/members/blocked');
  await lending.getByRole('button', { name: 'Unblock Bríd' }).first().click();
  await expect(lending.getByText("You haven't blocked anyone.")).toBeVisible();

  // They try again. Once both confirm the handover, the item is on loan.
  await other.goto(item);
  await other.getByRole('link', { name: 'Ask to borrow' }).click();
  await other.getByLabel('What do you need it for?').fill('The sun is back.');
  await other.getByLabel('When would suit you?').fill('Today');
  await other.getByRole('button', { name: 'Send request' }).click();
  await expect(other.getByText('to answer. It closes on')).toBeVisible();
  await lending.goto(other.url());
  await lending.getByRole('button', { name: 'Say yes' }).click();
  await lending.getByLabel(/give in return\?$/).fill('Nothing');
  await lending.getByLabel('Back by').fill(new Date(Date.now() + 5 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10));
  await lending.getByRole('button', { name: 'Send proposal' }).click();
  await expect(lending.getByRole('heading', { name: 'Waiting for Bríd to accept' })).toBeVisible();
  await other.reload();
  await other.getByRole('button', { name: 'Accept these terms' }).click();
  await other.getByText('Suggest when and where').click();
  await other.getByLabel(/You collect it from /).check();
  await other.getByLabel('Day').fill(new Date(Date.now() + 24 * 60 * 60 * 1000).toISOString().slice(0, 10));
  await other.getByLabel('Time').fill('18:30');
  await other.getByLabel('Where', { exact: true }).fill('The blue gate');
  await other.getByRole('button', { name: 'Suggest this' }).click();
  await expect(other.getByRole('heading', { name: /to agree$/ })).toBeVisible();
  await lending.goto('/activity');
  await lending.getByRole('link', { name: `Bríd suggests when and where to hand this over: ${title}` }).click();
  await expect(lending.getByText('The blue gate')).toBeVisible();
  await lending.getByRole('button', { name: 'That works' }).click();
  await expect(lending.getByRole('button', { name: 'That works' })).toHaveCount(0);
  await other.reload();
  await other.getByRole('button', { name: 'It changed hands' }).click();
  await expect(other.getByText('You said that it changed hands.')).toBeVisible();
  await lending.reload();
  await expect(lending.getByText('Bríd says that it changed hands.')).toBeVisible();
  await lending.getByText('It changed hands', { exact: true }).click();
  await lending.getByRole('button', { name: 'Confirm it changed hands' }).click();
  await expect(lending.getByText('You lent this to Bríd.')).toBeVisible();
  await expect(lending.getByText('Cancel what you agreed')).toHaveCount(0);

  await openActivity(other);
  await other.getByRole('link', { name: 'What you have borrowed' }).click();
  await expect(other.getByRole('listitem').filter({ hasText: title })).toContainText('Due back by');
  await page.reload();
  await expect(page.getByRole('listitem').filter({ hasText: title })).toContainText('On loan');
  await page.getByLabel('Available now').check();
  await page.getByRole('button', { name: 'Search' }).click();
  await expect(page.getByLabel('Available now')).toBeChecked();
  await expect(page.getByRole('link', { name: title })).toHaveCount(0);

  // The borrower asks for more time. The owner says no to the first day, and yes to a sooner one.
  const dayFromNow = days => new Date(Date.now() + days * 24 * 60 * 60 * 1000).toISOString().slice(0, 10);
  await other.goto('/borrowed');
  await other.getByRole('link', { name: title }).click();
  await other.getByText('Ask for more time').click();
  await other.getByLabel('When can you return it?').fill(dayFromNow(30));
  await other.getByRole('button', { name: /^Ask / }).click();
  await expect(other.getByText(/^You asked to keep it until /)).toBeVisible();
  await lending.goto('/activity');
  await lending.getByRole('link', { name: `Bríd asks for more time to return this: ${title}` }).click();
  await lending.getByRole('button', { name: 'No, keep the due date' }).click();
  await expect(lending.getByRole('button', { name: 'No, keep the due date' })).toHaveCount(0);
  await other.goto('/activity');
  await other.getByRole('link', { name: new RegExp(`can't give you more time to return this: ${title}`) }).click();
  await other.getByText('Ask for more time').click();
  await other.getByLabel('When can you return it?').fill(dayFromNow(9));
  await other.getByRole('button', { name: /^Ask / }).click();
  await expect(other.getByText(/^You asked to keep it until /)).toBeVisible();
  await lending.reload();
  await lending.locator('summary', { hasText: /^Yes, until / }).click();
  await lending.getByRole('button', { name: /^Confirm extension until / }).click();
  await expect(lending.locator('summary', { hasText: /^Yes, until / })).toHaveCount(0);
  await other.reload();
  await expect(other.getByText(/^You asked to keep it until /)).toHaveCount(0);

  // The owner reports the borrower. A moderator passes it on, and an administrator suspends them while the loan runs.
  await lending.getByRole('link', { name: 'Bríd', exact: true }).click();
  await lending.getByRole('link', { name: 'Report this member' }).click();
  await lending.getByLabel('What is wrong?').selectOption('It is dishonest');
  await lending.getByLabel('What happened?').fill(`Offered to sell it. ${title}`);
  await lending.getByRole('button', { name: 'Send report' }).click();
  await expect(lending.getByText('We received your report.')).toBeVisible();
  const board = await browser.newContext({ baseURL, ignoreHTTPSErrors: true });
  const judge = await board.newPage();
  await judge.goto('/activity');
  await authenticate(judge, true);
  await judge.getByRole('link', { name: 'Reports to review' }).click();
  await judge.getByRole('link', { name: /Bríd/ }).last().click();
  await expect(judge.getByText(`Offered to sell it. ${title}`)).toBeVisible();
  await judge.getByLabel('What should happen?').selectOption('Ask an administrator to suspend the member');
  await judge.getByLabel('Why?').fill('Please suspend them.');
  await judge.locator('summary', { hasText: 'Close the case' }).click();
  await judge.getByRole('button', { name: 'Confirm and close the case' }).click();
  const decision = judge.url();
  await judge.goto('/activity');
  await judge.getByRole('link', { name: 'Members to review' }).click();
  await judge.locator(`a[href="${new URL(decision).pathname}"]`).click();
  await judge.getByRole('link', { name: /^Suspend, or see/ }).click();
  await judge.getByLabel('Why?').fill('You offered to sell an item that you borrowed.');
  await judge.getByLabel('Private note (optional)').fill('Seen in a second report.');
  await judge.locator('summary', { hasText: 'Suspend Bríd' }).click();
  await judge.getByRole('button', { name: 'Confirm the suspension of Bríd' }).click();
  await expect(judge.getByText('Suspended now.')).toBeVisible();

  // The borrower is told why, and can only see to the loan. The owner confirms the return.
  await other.goto('/');
  await expect(other.getByRole('link', { name: 'Lend an item' })).toHaveCount(0);
  await other.goto('/listings/new');
  await expect(other.getByRole('heading', { name: 'Your account is suspended' })).toBeVisible();
  await expect(other.getByText('You offered to sell an item that you borrowed.')).toBeVisible();
  await expect(other.getByText('Seen in a second report.')).toHaveCount(0);
  await other.getByRole('link', { name: title }).click();
  await other.getByLabel(/^Write to /).fill('I can bring it back on Friday.');
  await other.getByRole('button', { name: 'Send message' }).click();
  await expect(other.getByText('I can bring it back on Friday.')).toBeVisible();
  await lending.goto('/activity');
  await lending.getByRole('link', { name: `Bríd was suspended, but your loan carries on: ${title}` }).click();
  await expect(lending.getByText('Bríd is suspended, but this loan carries on.')).toBeVisible();
  await lending.locator('summary', { hasText: "It's back" }).click();
  await lending.getByRole('button', { name: "Confirm it's back" }).click();
  await judge.getByRole('button', { name: 'Reinstate Bríd' }).click();
  await expect(judge.getByText('Not suspended.')).toBeVisible();
  await expect(judge.getByText('Seen in a second report.')).toBeVisible();
  await board.close();
  await expect(lending.getByText('Bríd returned this.')).toBeVisible();
  await page.reload();
  await expect(page.getByRole('link', { name: title })).toBeVisible();

  // It came back broken. The owner raises a claim, and reviews wait until the borrower has answered it.
  await lending.getByRole('link', { name: 'Raise a claim' }).click();
  await lending.getByLabel('It is damaged, or part of it is missing').check();
  await lending.getByLabel('Tell us more').fill('Two of the ribs are bent.');
  await lending.getByLabel('What would put it right?').fill('Mend the ribs');
  await lending.getByLabel('Photos (optional)').setInputFiles({
    name: 'ribs.png', mimeType: 'image/png', buffer: await lending.screenshot()
  });
  await lending.getByRole('button', { name: 'Raise the claim' }).click();
  await expect(lending.getByText('Waiting for Bríd to answer.')).toBeVisible();
  await expect.poll(() => lending.getByRole('img', { name: 'Photo 1 of 1' }).evaluate(element => element.naturalWidth)).toBeGreaterThan(0);
  await lending.getByRole('link', { name: 'See the loan, and write to Bríd' }).click();
  await expect(lending.getByText('You can write or change a review once the claim is closed.')).toBeVisible();
  await expect(lending.getByRole('button', { name: 'Publish review' })).toHaveCount(0);

  await openActivity(other);
  await other.getByRole('link', { name: new RegExp(`raised a claim .*${title}`) }).click();
  await expect.poll(() => other.getByRole('img', { name: 'Photo 1 of 1' }).evaluate(element => element.naturalWidth)).toBeGreaterThan(0);
  await other.getByText('Disagree', { exact: true }).click();
  await other.getByLabel('What happened?').fill('One of them was bent before.');
  await other.locator('summary', { hasText: 'Send your side' }).click();
  await other.getByRole('button', { name: 'Confirm and send your side' }).click();
  await expect(other.getByText('You disagreed.')).toBeVisible();
  await lending.goto('/activity');
  await lending.getByRole('link', { name: `Bríd disagrees with your claim: ${title}` }).click();
  await expect(lending.getByText('One of them was bent before.')).toBeVisible();
  await lending.getByText('Ask for something else').click();
  await lending.getByLabel('What would put it right?').fill('Mend one rib');
  await lending.getByRole('button', { name: 'Change what you ask for' }).click();
  await expect(lending.getByRole('definition').filter({ hasText: 'Mend one rib' })).toBeVisible();

  // They can't settle it, so a moderator asks the borrower, waits for the answer and decides.
  await moderator.goto('/activity');
  await moderator.getByRole('link', { name: 'Claims to review' }).click();
  await moderator.getByRole('link', { name: title }).click();
  await expect(moderator.getByText('One of them was bent before.')).toBeVisible();
  await expect.poll(() => moderator.getByRole('img', { name: /^Photo 1 of 1/ }).evaluate(element => element.naturalWidth)).toBeGreaterThan(0);
  await moderator.getByLabel('Bríd, the borrower', { exact: true }).check();
  await moderator.getByLabel('What do you want to know?').fill('Did you tell the owner about it?');
  await moderator.getByRole('button', { name: 'Send question' }).click();
  await expect(moderator.getByText('No answer yet.')).toBeVisible();
  await expect(moderator.locator('summary', { hasText: 'Close the claim' })).toHaveCount(0);

  await openActivity(other);
  await other.getByRole('link', { name: `A moderator has a question about a claim. Please answer it: ${title}` }).click();
  await other.getByLabel('Your answer').fill('No, I forgot to.');
  await other.locator('summary', { hasText: 'Send answer' }).click();
  await other.getByRole('button', { name: 'Confirm and send your answer' }).click();
  await expect(other.getByText('No, I forgot to.')).toBeVisible();
  await expect(other.locator('summary', { hasText: 'Send answer' })).toHaveCount(0);

  await moderator.reload();
  await expect(moderator.getByText('No, I forgot to.')).toBeVisible();
  await moderator.getByLabel('Bríd, the borrower, is responsible').check();
  await moderator.getByLabel('Why?').fill('The second rib bent during the loan.');
  await moderator.locator('summary', { hasText: 'Close the claim' }).click();
  await moderator.getByRole('button', { name: 'Confirm and close the claim' }).click();
  await expect(moderator.getByText('Decided: Bríd is responsible.')).toBeVisible();
  await desk.close();

  await openActivity(other);
  await other.getByRole('link', { name: `A moderator decided the claim about: ${title}` }).click();
  await expect(other.getByText('you are responsible.')).toBeVisible();
  await expect(other.getByText('The second rib bent during the loan.')).toBeVisible();
  await lending.reload();
  await lending.getByRole('link', { name: /^See the loan/ }).click();
  await expect(lending.getByText('Bríd is responsible.')).toBeVisible();
  await lending.getByRole('link', { name: 'Bríd', exact: true }).first().click();
  await expect(lending.getByText(/^1 dispute decided against this member, /)).toBeVisible();
  await lending.goBack();
  await lending.getByLabel('How did it go with Bríd?').selectOption('5');
  await lending.getByLabel('What should others know?').fill('It came back clean and dry.');
  await lending.getByRole('button', { name: 'Publish review' }).click();
  await expect(lending.getByRole('heading', { name: 'What you wrote about Bríd' })).toBeVisible();

  await openActivity(other);
  await other.getByRole('link', { name: new RegExp(`reviewed you after: ${title}`) }).click();
  await expect(other.getByText('It came back clean and dry.')).toBeVisible();
  await other.getByLabel(/^How did it go with /).selectOption('4');
  const comment = `Kept us dry. ${title}`;
  await other.getByLabel('What should others know?').fill(comment);
  await other.getByRole('button', { name: 'Publish review' }).click();
  await expect(other.getByRole('heading', { name: /^What you wrote about/ })).toBeVisible();
  await page.goto(item);
  await expect(page.getByText(/Rated .* out of 5 in \d+ review/)).toBeVisible();
  await expect(page.getByText(comment)).toHaveCount(0);

  await lending.goto(item);
  await lending.getByText('Delete this listing').click();
  await lending.getByRole('button', { name: 'Delete for good' }).click();
  await page.goto('/listings?place=Westport, Co. Mayo&radius=10');
  await expect(page.getByRole('link', { name: title })).toHaveCount(0);
  await phone.close();
  await lender.close();
});

test('a visitor can register, reset the password and turn on two-factor sign-in', async ({ page, request }) => {
  const address = `visitor-${randomUUID()}@example.com`;

  await page.goto(identity + '/Account/Login');
  await page.getByRole('link', { name: 'Create an account' }).click();
  await register(page, address, 'Vera Visitor', 'Vera');

  await page.goto(await linkFromEmail(request, address, 'Confirm'));
  await page.getByRole('button', { name: 'Confirm email address' }).click();
  await expect(page.getByRole('heading', { name: 'Email address confirmed' })).toBeVisible();

  await page.goto(identity + '/Account/ForgotPassword');
  await page.getByLabel('Email').fill(address);
  await page.getByRole('button', { name: 'Send link' }).click();
  await page.goto(await linkFromEmail(request, address, 'Reset'));
  const newPassword = password + '2';
  await page.getByLabel('New password', { exact: true }).fill(newPassword);
  await page.getByLabel('Confirm new password').fill(newPassword);
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByText('Your password was changed')).toBeVisible();

  await signIn(page, address, newPassword);
  await expect(page.getByRole('heading', { name: 'Your account' })).toBeVisible();
  await page.getByRole('link', { name: 'Turn on two-factor sign-in' }).click();
  await expect(page.getByRole('img', { name: /QR code/ })).toBeVisible();
  const key = await page.locator('p.form-text code').textContent();
  await page.getByLabel('6-digit code').fill(totp(key));
  await page.getByRole('button', { name: 'Turn on' }).click();
  await expect(page.locator('.recovery-codes li')).toHaveCount(10);
  await page.getByRole('link', { name: 'I have saved them' }).click();
  await page.getByRole('button', { name: 'Sign out' }).click();

  await signIn(page, address, newPassword);
  await page.getByLabel('Code').fill(totp(key));
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('You have 10 recovery codes left')).toBeVisible();
});
