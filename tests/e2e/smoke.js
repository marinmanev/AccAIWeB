// Clicks through the web app like a new office would. Run against a started server:
//   ACCAI_URL=http://127.0.0.1:5080 node tests/e2e/smoke.js
const { chromium } = require('playwright');
const BASE = process.env.ACCAI_URL || 'http://127.0.0.1:5080';
const fs = require('fs'); fs.mkdirSync('/tmp/shots', { recursive: true });
const problems = [];
(async () => {
  const browser = await chromium.launch();
  const ctx = await browser.newContext({ acceptDownloads: true, viewport: { width: 1400, height: 900 } });
  const page = await ctx.newPage();
  // Chrome reports Blazor's own unload handler; it is harmless.
  page.on('console', m => { if (m.type() === 'error' && !m.text().includes('unload is not allowed')) problems.push(`console: ${m.text()}`); });
  page.on('pageerror', e => problems.push(`pageerror: ${e.message}`));
  const step = async (name, fn) => {
    try { await fn(); console.log('ok  ', name); }
    catch (e) { problems.push(`${name}: ${e.message.split('\n')[0]}`); console.log('FAIL', name, e.message.split('\n')[0]); }
    await page.screenshot({ path: `/tmp/shots/${name.replace(/\W+/g, '_')}.png` });
  };
  const blazorError = async () => {
    if (await page.locator('#blazor-error-ui').isVisible().catch(() => false)) throw new Error('Blazor error UI shown');
    const err = page.locator('.alert.error');
    if (await err.count()) throw new Error('error alert: ' + (await err.first().innerText()));
  };
  const email = `test${Date.now()}@example.com`;
  await step('signup', async () => {
    await page.goto(BASE + '/account/signup');
    await page.fill('input[name=office]', 'Тест офис');
    await page.fill('input[name=fullName]', 'Тест Тестов');
    await page.fill('input[name=email]', email);
    await page.fill('input[name=password]', 'parola123');
    await page.fill('input[name=confirm]', 'parola123');
    await page.check('input[name=terms]');
    await page.click('button[type=submit]');
    await page.waitForURL(u => !u.pathname.startsWith('/account'));
    await page.waitForSelector('text=Нова фирма');
    await page.waitForTimeout(2500);
  });
  await step('create company', async () => {
    await page.click('button:has-text("Нова фирма")');
    await page.getByLabel('Наименование').fill('Алфа ООД');
    await page.getByLabel('ЕИК').fill('121684727');
    await page.getByLabel('Регистрирана по ЗДДС').check();
    await page.getByLabel('ДДС номер').fill('BG121684727');
    await page.getByLabel('Лице, подаващо справките по ЗДДС: ЕГН').fill('7501020018');
    await page.getByLabel('Лице, подаващо справките по ЗДДС: име').fill('Тест Тестов');
    await page.click('.modal button:has-text("Създай")');
    await page.waitForSelector('.modal', { state: 'detached' });
    await page.waitForSelector('select >> text=Алфа ООД', { state: 'attached' }).catch(() => {});
    await blazorError();
  });
  const pages = ['/', '/purchases', '/bank', '/inventory', '/assets', '/contacts', '/journal', '/trial-balance', '/vat', '/payroll', '/closing', '/saft', '/reports', '/accounts', '/assistant', '/archive', '/office', '/about'];
  for (const p of pages) {
    await step('page ' + p, async () => {
      await page.click(`a[href="${p}"]`);
      await page.waitForTimeout(700);
      await blazorError();
      const h1 = await page.locator('h1').first().innerText();
      if (!h1) throw new Error('no heading');
    });
  }
  await step('add contact', async () => {
    await page.click('a[href="/contacts"]');
    await page.getByLabel('Име', { exact: true }).fill('Клиент АД');
    await page.getByLabel('ЕИК / ЕГН').fill('831641791');
    await page.click('button:has-text("Запиши")');
    await page.waitForSelector('text=Контрагентът е записан.');
    await page.waitForSelector('td:has-text("Клиент АД")');
  });
  await step('post sales invoice', async () => {
    await page.click('a[href="/"]');
    await page.click('button:has-text("Нов документ")');
    await page.waitForSelector('.modal');
    await page.getByLabel('Контрагент').selectOption({ label: 'Клиент АД (831641791)' });
    const row = page.locator('.modal table tbody tr').first();
    if (!(await row.count())) await page.click('button:has-text("+ Ред")');
    const r = page.locator('.modal table tbody tr').first();
    await r.locator('td:nth-child(2) input').fill('Счетоводна услуга');
    await r.locator('td:nth-child(4) input').fill('2');
    await r.locator('td:nth-child(5) input').fill('150');
    // The reduced-VAT legal-basis column is now column 8; account selector moved to column 9.
    const acc = r.locator('td:nth-child(9) select');
    const opt = await acc.locator('option', { hasText: '703' }).first().getAttribute('value');
    await acc.selectOption(opt);
    await page.click('.modal button:has-text("Запиши и осчетоводи")');
    await page.waitForTimeout(1500);
    await blazorError();
    if (await page.locator('.modal .alert.error').count()) throw new Error(await page.locator('.modal .alert.error').innerText());
    if (await page.locator('.modal').count()) await page.click('.modal button:has-text("Затвори")');
    await page.waitForSelector('td:has-text("Клиент АД")');
  });
  await step('invoice pdf', async () => {
    await page.locator('tr:has-text("Клиент АД")').first().click();
    const [d] = await Promise.all([page.waitForEvent('download'), page.click('button:has-text("Печат (PDF)")')]);
    await d.saveAs('/tmp/shots/invoice.pdf');
  });
  await step('trial balance after invoice', async () => {
    await page.click('a[href="/trial-balance"]');
    await page.waitForTimeout(1000);
    await page.waitForSelector('td:has-text("411")');
    await blazorError();
  });
  await step('vat nap zip', async () => {
    await page.click('a[href="/vat"]');
    await page.waitForTimeout(800);
    await page.getByLabel('Месец').selectOption('12');
    await page.click('button:has-text("Покажи")');
    await page.waitForTimeout(800);
    await page.waitForSelector('text=Дневник за продажбите (1)');
    const [d] = await Promise.all([page.waitForEvent('download'), page.click('button:has-text("Файлове за НАП")')]);
    await d.saveAs('/tmp/shots/nap.zip');
  });
  await step('saft xml', async () => {
    await page.click('a[href="/saft"]');
    await page.waitForTimeout(800);
    await page.screenshot({ path: '/tmp/shots/saft_before.png' });
  });
  let accai;
  await step('export company', async () => {
    await page.click('a[href="/archive"]');
    const [d] = await Promise.all([page.waitForEvent('download'), page.click('button:has-text("Изтегли .accai")')]);
    accai = '/tmp/shots/' + d.suggestedFilename();
    await d.saveAs(accai);
    await blazorError();
  });
  await step('import company (replace)', async () => {
    await page.setInputFiles('input[type=file]', accai);
    await page.waitForSelector('text=Замени фирмата');
    page.once('dialog', d => d.accept());
    await page.click('button:has-text("Замени фирмата")');
    await page.waitForSelector('text=е качена и отворена');
    await page.click('a[href="/contacts"]');
    await page.waitForSelector('td:has-text("Клиент АД")');
  });
  await step('add office user', async () => {
    await page.click('a[href="/office"]');
    await page.click('button:has-text("Нов потребител")');
    await page.getByLabel('Имейл (с него влиза)').fill('colleague' + email);
    await page.getByLabel('Име и фамилия').fill('Колега');
    await page.click('.modal button:has-text("Запиши")');
    await page.waitForSelector('text=Временна парола за');
  });
  await step('office export zip', async () => {
    const [d] = await Promise.all([page.waitForEvent('download'), page.click('button:has-text("Изтегли всички данни")')]);
    await d.saveAs('/tmp/shots/office.zip');
  });
  await step('sign out', async () => {
    await page.click('button:has-text("Изход")');
    await page.waitForURL(u => u.pathname.startsWith('/account/login'));
  });
  await browser.close();
  console.log(problems.length ? 'PROBLEMS:\n' + problems.join('\n') : 'ALL OK');
  process.exitCode = problems.length ? 1 : 0;
})();
