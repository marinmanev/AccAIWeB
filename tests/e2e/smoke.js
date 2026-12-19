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
    // Main activity from the official КИД-2025: only a listed class can be picked.
    await page.getByLabel('Търсене в КИД-2025').fill('69.20');
    await page.click('.picker-results button:has-text("69.20")');
    await page.waitForSelector('.modal .picked >> text=69.20');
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
    const v = await page.locator('[data-testid=saft-schema-version]').innerText();
    if (!v.includes('1.0.3')) throw new Error('schema version: ' + v);
    await page.fill('[data-testid=saft-submission-date]', '2026-10-31');
    await page.locator('[data-testid=saft-submission-date]').blur();
    await page.waitForFunction(() => document.querySelector('[data-testid=saft-schema-version]').innerText.includes('1.0.2'));
    if (!(await page.locator('[data-testid=saft-schema-verified]').innerText()).includes('SHA-256')) throw new Error('no sha note');
    await blazorError();
  });
  await step('tax difference register', async () => {
    await page.click('a[href="/closing"]');
    const form = page.locator('[data-testid=tax-diff-form]');
    await form.getByLabel('Описание').fill('Глоба по НП');
    await form.getByLabel('Сума').fill('300');
    await form.getByLabel('Правно основание *').fill('чл. 26, т. 2 ЗКПО');
    await form.getByLabel('Документ / доказателство *').fill('НП № 15/2026');
    await page.click('button:has-text("Добави данъчна разлика")');
    await page.waitForSelector('td:has-text("Глоба по НП")');
    const totals = await page.locator('[data-testid=tax-diff-totals]').innerText();
    if (!totals.includes('300')) throw new Error('totals: ' + totals);
    await blazorError();
  });
  await step('payroll normative period', async () => {
    await page.click('a[href="/payroll"]');
    const text = await page.locator('[data-testid=payroll-normative]').innerText();
    if (!text.includes('ДВ')) throw new Error('no source: ' + text);
    await blazorError();
  });
  await step('payroll with official КИД, НКПД, МОД and ТЗПБ', async () => {
    await page.click('button:has-text("Служители")');
    await page.click('button:has-text("Нов служител")');
    await page.locator('.modal').getByLabel('Име', { exact: true }).fill('Мария');
    await page.locator('.modal').getByLabel('Презиме', { exact: true }).fill('Петрова');
    await page.locator('.modal').getByLabel('Фамилия', { exact: true }).fill('Георгиева');
    await page.locator('.modal').getByLabel('ЕГН', { exact: true }).fill('7501020018');
    await page.getByLabel('Търсене в НКПД-2011').fill('2411 6004');
    await page.click('.picker-results button:has-text("24116004")');
    await page.locator('.modal').getByLabel('Основна заплата за 8 ч. (бруто)', { exact: true }).fill('2000');
    await page.locator('.modal').getByLabel('Дата на постъпване', { exact: true }).fill('2026-01-01');
    await page.click('.modal button:has-text("Запиши")');
    await page.waitForSelector('.modal', { state: 'detached' });
    await page.waitForSelector('td >> text=24116004');
    await page.click('button:has-text("Ведомост")');
    // An explicit period covered by the imported ЗБДОО 2026 (2027 is refused until its budget law is promulgated).
    await page.getByLabel('Година', { exact: true }).fill('2026');
    await page.getByLabel('Година', { exact: true }).blur();
    await page.locator('label:has-text("Месец") select').first().selectOption('9');
    await page.waitForTimeout(500);
    await page.click('button:has-text("Изчисли")');
    await page.waitForSelector('text=Използвани КИД, НКПД, МОД и ТЗПБ');
    await page.click('summary:has-text("Използвани КИД, НКПД, МОД и ТЗПБ")');
    const table = page.locator('[data-testid=payroll-nomenclature] table');
    await table.waitFor();
    const basis = await table.innerText();
    for (const want of ['69.20', '24116004', 'Приложение № 1А', 'Приложение № 2А']) if (!basis.includes(want)) throw new Error(`no ${want}: ${basis}`);
    await blazorError();
  });
  await step('vat art. 97g deadline', async () => {
    await page.click('a[href="/vat"]');
    await page.getByLabel('Дата на възникване на данъка за доставката').fill('2027-03-15');
    await page.click('button:has-text("Провери срока")');
    // The smoke company is VAT-registered, so no separate art. 97g application is due.
    await page.waitForSelector('text=отделно заявление по чл. 97г не се подава');
    await blazorError();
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
  await step('delete company with verified copy', async () => {
    await page.click('a[href="/archive"]');
    const [d] = await Promise.all([page.waitForEvent('download'), page.click('button:has-text("1. Подготви и изтегли копие")')]);
    const copy = '/tmp/shots/delete-' + d.suggestedFilename();
    await d.saveAs(copy);
    await page.setInputFiles('label:has-text("2. Качи запазеното копие") input[type=file]', copy);
    await page.waitForSelector('text=SHA-256 съвпада');
    await page.getByLabel('Потвърждавам, че копието е съхранено').check();
    await page.getByLabel('За потвърждение напишете ЕИК на фирмата').fill('121684727');
    page.once('dialog', x => x.accept());
    await page.click('button:has-text("3. Изтрий фирмата")');
    await page.waitForSelector('text=е изтрита');
    await blazorError();
  });
  await step('restore company from office archive', async () => {
    await page.click('a[href="/office"]');
    await page.setInputFiles('label:has-text("Избери архив (ZIP)") input[type=file]', '/tmp/shots/office.zip');
    await page.waitForSelector('text=Възстановени фирми: 1');
    await page.click('a[href="/contacts"]');
    await page.waitForSelector('td:has-text("Клиент АД")');
    await blazorError();
  });
  await step('sign out', async () => {
    await page.click('button:has-text("Изход")');
    await page.waitForURL(u => u.pathname.startsWith('/account/login'));
  });
  const login = async () => {
    await page.goto(BASE + '/account/login');
    await page.fill('input[name=email]', email);
    await page.fill('input[name=password]', 'parola123');
    await page.click('button[type=submit]');
  };
  await step('sign in again', async () => {
    await login();
    await page.waitForURL(u => !u.pathname.startsWith('/account'));
    await page.waitForTimeout(1500);
  });
  await step('close office with verified archive', async () => {
    await page.click('a[href="/office"]');
    const [d] = await Promise.all([page.waitForEvent('download'), page.click('button:has-text("1. Подготви и изтегли архив")')]);
    await d.saveAs('/tmp/shots/office-close.zip');
    await page.setInputFiles('label:has-text("2. Качи запазения архив") input[type=file]', '/tmp/shots/office-close.zip');
    await page.waitForSelector('text=SHA-256 съвпада');
    await page.getByLabel('Потвърждавам, че архивът е съхранен').check();
    await page.getByLabel('За потвърждение напишете името на офиса').fill('Тест офис');
    page.once('dialog', x => x.accept());
    await page.click('button:has-text("3. Закрий офиса")');
    await page.waitForURL(u => u.pathname.startsWith('/account/login'), { timeout: 20000 });
  });
  await step('closed office cannot sign in', async () => {
    await login();
    await page.waitForTimeout(1500);
    if (!new URL(page.url()).pathname.startsWith('/account/login')) throw new Error('signed in after the office was closed: ' + page.url());
  });
  await browser.close();
  console.log(problems.length ? 'PROBLEMS:\n' + problems.join('\n') : 'ALL OK');
  process.exitCode = problems.length ? 1 : 0;
})();
