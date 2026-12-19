// Phone and tablet acceptance tests: the main work of an accounting office, done with touch on emulated devices.
// Run against a started server:
//   ACCAI_URL=http://127.0.0.1:5080 node tests/e2e/mobile.js            (all devices)
//   MOBILE_DEVICES=android-phone,iphone node tests/e2e/mobile.js        (some devices)
// WebKit devices (iPhone, iPad) need `npx playwright install webkit`; with WEBKIT_FALLBACK=1 they run in Chromium with
// the same screen, touch and user agent when WebKit is not installed (the result then says "chromium-emulated").
// Results: tests/e2e/results/mobile-matrix.{json,md} and screenshots in tests/e2e/results/shots/ (MOBILE_OUT to change).
// Device emulation checks layout, touch input and browser APIs; it does not replace a check on real phones and tablets.
const fs = require('fs');
const path = require('path');
const { chromium, webkit, devices } = require('playwright');
const { BASE, ROUTES, watch, blazorError, signUp, createCompany, layoutProblems } = require('./lib/helpers');

const OUT = process.env.MOBILE_OUT || path.join(__dirname, 'results');
fs.mkdirSync(path.join(OUT, 'shots'), { recursive: true });

const smallPhone = { ...devices['Pixel 5'], viewport: { width: 320, height: 640 }, screen: { width: 320, height: 640 } };
const CONFIGS = [
  { name: 'android-phone', label: 'Android Chrome · Pixel 7 (412×839)', engine: 'chromium', device: devices['Pixel 7'] },
  { name: 'small-phone', label: 'Android Chrome · малък телефон (320×640)', engine: 'chromium', device: smallPhone },
  { name: 'iphone', label: 'iPhone Safari · iPhone 14 (390×664)', engine: 'webkit', device: devices['iPhone 14'] },
  { name: 'iphone-landscape', label: 'iPhone Safari · iPhone 14 хоризонтално (750×340)', engine: 'webkit', device: devices['iPhone 14 landscape'] },
  { name: 'ipad-portrait', label: 'iPad Safari · iPad (gen 7) портрет (810×1080)', engine: 'webkit', device: devices['iPad (gen 7)'] },
  { name: 'ipad-landscape', label: 'iPad Safari · iPad Pro 11 хоризонтално (1194×834)', engine: 'webkit', device: devices['iPad Pro 11 landscape'] },
  { name: 'android-tablet-portrait', label: 'Chromium таблет · Galaxy Tab S4 портрет (712×1138)', engine: 'chromium', device: devices['Galaxy Tab S4'] },
  { name: 'android-tablet-landscape', label: 'Chromium таблет · Galaxy Tab S4 хоризонтално (1138×712)', engine: 'chromium', device: devices['Galaxy Tab S4 landscape'] },
];

const wanted = (process.env.MOBILE_DEVICES || '').split(',').map(s => s.trim()).filter(Boolean);
const configs = wanted.length ? CONFIGS.filter(c => wanted.includes(c.name)) : CONFIGS;
const parallel = Number(process.env.MOBILE_PARALLEL || 3);

/** One device: a fresh office, every screen, and scenarios A–E. Returns the steps with their results. */
async function runDevice(cfg, browsers) {
  const results = [];
  const problems = [];
  let engine = cfg.engine;
  let browser = browsers[cfg.engine];
  if (!browser) {
    if (!process.env.WEBKIT_FALLBACK) {
      results.push({ step: 'start', ok: false, detail: `${cfg.engine} is not installed` });
      return { cfg, engine, results };
    }
    browser = browsers.chromium;
    engine = 'chromium-emulated';
  }
  const ctx = await browser.newContext({ ...cfg.device, acceptDownloads: true, locale: 'bg-BG', timezoneId: 'Europe/Sofia' });
  ctx.setDefaultTimeout(20000);
  const page = await ctx.newPage();
  watch(page, problems, cfg.name);
  const vw = cfg.device.viewport.width;
  const phone = vw < 768;
  const drawer = vw < 1024;
  const tap = async (locator) => { await locator.scrollIntoViewIfNeeded(); await locator.tap(); };
  const shot = (name) => page.screenshot({ path: path.join(OUT, 'shots', `${cfg.name}-${name}.png`), fullPage: false });

  const step = async (name, fn) => {
    const before = problems.length;
    const t0 = Date.now();
    try {
      await fn();
      const extra = problems.slice(before);
      if (extra.length) throw new Error(extra.join(' | '));
      results.push({ step: name, ok: true, ms: Date.now() - t0 });
      console.log(`ok   [${cfg.name}] ${name}`);
    } catch (e) {
      const msg = e.message.split('\n')[0];
      results.push({ step: name, ok: false, ms: Date.now() - t0, detail: msg });
      console.log(`FAIL [${cfg.name}] ${name}: ${msg}`);
      await page.screenshot({ path: path.join(OUT, 'shots', `${cfg.name}-FAIL-${name.replace(/\W+/g, '_')}.png`) }).catch(() => {});
    }
  };

  /** The layout of the current screen has none of the problems the mobile task forbids. */
  const assertLayout = async (where) => {
    const p = await layoutProblems(page, { minTarget: 44 });
    if (p.length) throw new Error(`${where}: ${p.slice(0, 5).join('; ')}${p.length > 5 ? ` (+${p.length - 5})` : ''}`);
  };

  /** Opens a screen the way a person would on this device: bottom bar, drawer or side menu. */
  const go = async (href) => {
    const bottom = page.locator(`.bottomnav a[href="${href}"]`);
    if (phone && await bottom.isVisible()) {
      await tap(bottom);
    } else if (drawer) {
      const toggle = page.getByTestId('nav-toggle');
      await tap(toggle);
      const nav = page.locator('#app-nav');
      await nav.waitFor({ state: 'visible' });
      if ((await toggle.getAttribute('aria-expanded')) !== 'true') throw new Error('menu button does not report the open menu');
      await tap(nav.locator(`a[href="${href}"]`));
      // The menu closes by itself once a screen is chosen, so it never covers the content.
      await page.waitForFunction(() => getComputedStyle(document.getElementById('app-nav')).visibility === 'hidden');
    } else {
      await tap(page.locator(`.sidenav a[href="${href}"], .topnav a[href="${href}"]`).first());
    }
    await page.waitForURL(u => u.pathname === href);
    await page.waitForTimeout(400);
  };

  /** A dialog fits the screen, with its title and buttons visible; on phones it fills the screen. */
  const assertDialog = async () => {
    const m = page.locator('.modal').last();
    await m.waitFor();
    const box = await m.boundingBox();
    const vp = page.viewportSize();
    if (box.x < -1 || box.y < -1 || box.x + box.width > vp.width + 1 || box.y + box.height > vp.height + 1)
      throw new Error(`dialog outside the screen: ${JSON.stringify(box)} in ${vp.width}×${vp.height}`);
    if (phone && box.width < vp.width - 1) throw new Error(`dialog is not full width on a phone: ${box.width} < ${vp.width}`);
    const footer = m.locator('footer');
    if (await footer.count()) {
      const f = await footer.boundingBox();
      if (f.y + f.height > vp.height + 1) throw new Error('dialog buttons below the screen');
    }
  };

  const download = async (trigger, pattern) => {
    const [d] = await Promise.all([page.waitForEvent('download'), trigger()]);
    const name = d.suggestedFilename();
    if (pattern && !pattern.test(name)) throw new Error('unexpected file name ' + name);
    const file = path.join(OUT, 'downloads', cfg.name, name);
    fs.mkdirSync(path.dirname(file), { recursive: true });
    await d.saveAs(file);
    if (fs.statSync(file).size === 0) throw new Error('empty download ' + name);
    return file;
  };

  const email = `m-${cfg.name}-${Date.now()}@example.com`;
  let signedUp = false;

  await step('вход: регистрация и влизане', async () => {
    await signUp(page, email, `Офис ${cfg.name}`);
    signedUp = true;
    await assertLayout('начален екран');
  });
  if (!signedUp) { await ctx.close(); return { cfg, engine, results, problems }; }

  await step('фирма: създаване (КИД от номенклатурата)', async () => {
    if (phone) {
      // On phones the company buttons live in the menu.
      await tap(page.getByTestId('nav-toggle'));
      await tap(page.locator('#app-nav button:has-text("Нова фирма")'));
    } else {
      await tap(page.locator('.topbar button:has-text("Нова фирма")'));
    }
    await assertDialog();
    await shot('company-dialog');
    // The helper fills the form; the dialog is already open, so it reuses it.
    const m = page.locator('.modal');
    await m.getByLabel('Наименование').fill('Алфа ООД');
    await m.getByLabel('ЕИК').fill('121684727');
    if ((await m.getByLabel('ЕИК').getAttribute('inputmode')) !== 'numeric') throw new Error('ЕИК without a numeric keyboard');
    await m.getByLabel('Регистрирана по ЗДДС').check();
    await m.getByLabel('ДДС номер').fill('BG121684727');
    await m.getByLabel('Лице, подаващо справките по ЗДДС: ЕГН').fill('7501020018');
    await m.getByLabel('Лице, подаващо справките по ЗДДС: име').fill('Тест Тестов');
    await m.getByLabel('Търсене в КИД-2025').fill('69.20');
    await tap(m.locator('.picker-results button:has-text("69.20")'));
    await m.locator('.picked >> text=69.20').waitFor();
    await tap(m.locator('footer button:has-text("Създай")'));
    await m.waitFor({ state: 'detached' });
    await blazorError(page);
    if (!(await page.locator('#company option:checked').innerText()).includes('Алфа ООД')) throw new Error('company not opened');
  });

  await step('фирма: редакция на данните', async () => {
    if (phone) {
      await tap(page.getByTestId('nav-toggle'));
      await tap(page.locator('#app-nav button:has-text("Данни за фирмата")'));
    } else {
      await tap(page.locator('.topbar button:has-text("Данни за фирмата")'));
    }
    await assertDialog();
    const m = page.locator('.modal');
    await m.getByLabel('Град').fill('София');
    await tap(m.locator('footer button:has-text("Запиши")'));
    await m.waitFor({ state: 'detached' });
    await blazorError(page);
  });

  await step('навигация: всички екрани през менюто, без хоризонтален скрол', async () => {
    const bad = [];
    for (const r of ROUTES) {
      await go(r);
      await blazorError(page);
      const h1 = (await page.locator('main h1').first().innerText()).trim();
      if (!h1) bad.push(`${r}: no heading`);
      const active = page.locator(`#app-nav a[href="${r}"].active, .topnav a[href="${r}"].active`);
      if (!(await active.count())) bad.push(`${r}: current screen not marked in the menu`);
      for (const p of await layoutProblems(page, { minTarget: 44 })) bad.push(`${r}: ${p}`);
      if (['/', '/payroll', '/vat', '/reports'].includes(r)) await shot(`screen${r.replace(/\W+/g, '_') || '_sales'}`);
    }
    if (bad.length) throw new Error(bad.slice(0, 6).join('; ') + (bad.length > 6 ? ` (+${bad.length - 6})` : ''));
  });

  await step('навигация: назад и напред в браузъра', async () => {
    await go('/journal');
    await go('/vat');
    await page.goBack();
    await page.waitForURL(u => u.pathname === '/journal');
    await page.locator('main h1:has-text("Дневник")').waitFor();
    await page.goForward();
    await page.waitForURL(u => u.pathname === '/vat');
    await page.locator('main h1:has-text("ДДС")').waitFor();
    await blazorError(page);
  });

  await step('форми: въведеното остава след отваряне и затваряне на менюто', async () => {
    await go('/contacts');
    const name = page.locator('[data-edit-form]').getByLabel('Име', { exact: true });
    await name.fill('Чернова без запис');
    if (drawer) {
      await tap(page.getByTestId('nav-toggle'));
      await page.locator('#app-nav').waitFor({ state: 'visible' });
      // A tap on the dimmed page closes the menu without leaving the screen.
      const vp = page.viewportSize();
      await page.touchscreen.tap(vp.width - 10, vp.height / 2);
      await page.waitForFunction(() => getComputedStyle(document.getElementById('app-nav')).visibility === 'hidden');
    }
    if ((await name.inputValue()) !== 'Чернова без запис') throw new Error('typed text was lost');
    await name.fill('');
  });

  await step('сценарий A: контрагент – добавяне, търсене, защита от двойно записване', async () => {
    await go('/contacts');
    const form = page.locator('[data-edit-form]');
    await form.getByLabel('Име', { exact: true }).fill('Клиент АД');
    await form.getByLabel('ЕИК / ЕГН').fill('831641791');
    await form.getByLabel('Имейл').fill('client@example.com');
    if ((await form.getByLabel('Имейл').getAttribute('type')) !== 'email') throw new Error('email field without the email keyboard');
    // Two fast taps on "Запиши" must create one contact, not two.
    const save = form.locator('button:has-text("Запиши")');
    await save.scrollIntoViewIfNeeded();
    const b = await save.boundingBox();
    await page.touchscreen.tap(b.x + b.width / 2, b.y + b.height / 2);
    await page.touchscreen.tap(b.x + b.width / 2, b.y + b.height / 2);
    await page.locator('text=Контрагентът е записан.').waitFor();
    await page.waitForTimeout(800);
    const search = page.getByLabel('Търсене', { exact: true });
    await search.fill('8316');
    await search.press('Enter');
    await page.waitForTimeout(800);
    const rows = page.locator('main tbody tr:has-text("Клиент АД")');
    if ((await rows.count()) !== 1) throw new Error(`expected 1 contact after a double tap, found ${await rows.count()}`);
    await assertLayout('контрагенти');
    await search.fill('');
    await search.press('Enter');
  });

  await step('сценарий A: служител – добавяне с НКПД, запис, повторно отваряне и редакция', async () => {
    await go('/payroll');
    await tap(page.locator('.tabs button:has-text("Служители")'));
    await tap(page.locator('button:has-text("Нов служител")'));
    await assertDialog();
    const m = page.locator('.modal');
    await m.getByLabel('Име', { exact: true }).fill('Мария');
    await m.getByLabel('Презиме', { exact: true }).fill('Петрова');
    await m.getByLabel('Фамилия', { exact: true }).fill('Георгиева');
    await m.getByLabel('ЕГН', { exact: true }).fill('7501020018');
    await m.getByLabel('Търсене в НКПД-2011').fill('2411 6004');
    await tap(m.locator('.picker-results button:has-text("24116004")'));
    await m.getByLabel('Длъжност по договора', { exact: true }).fill('Счетоводител');
    await m.getByLabel('Основна заплата за 8 ч. (бруто)', { exact: true }).fill('2000');
    await m.getByLabel('Дата на постъпване', { exact: true }).fill('2026-01-01');
    await shot('employee-dialog');
    await assertDialog();
    await tap(m.locator('footer button:has-text("Запиши")'));
    await m.waitFor({ state: 'detached' });
    const row = page.locator('main tbody tr:has-text("24116004")');
    await row.waitFor();
    // Reopen and edit: tap the record, then "Редактирай".
    await tap(row);
    await tap(page.locator('button:has-text("Редактирай")'));
    await assertDialog();
    await page.locator('.modal').getByLabel('Длъжност по договора', { exact: true }).fill('Главен счетоводител');
    await tap(page.locator('.modal footer button:has-text("Запиши")'));
    await page.locator('.modal').waitFor({ state: 'detached' });
    await page.locator('main tbody tr:has-text("Главен счетоводител")').waitFor();
    await assertLayout('служители');
    await blazorError(page);
  });

  await step('сценарий B: ведомост – период, изчисление, КИД/НКПД/МОД/ТЗПБ, Excel и файлове за НАП', async () => {
    await tap(page.locator('.tabs button:has-text("Ведомост")'));
    await page.getByLabel('Година', { exact: true }).fill('2026');
    await page.getByLabel('Година', { exact: true }).blur();
    await page.locator('label:has-text("Месец") select').first().selectOption('9');
    await page.waitForTimeout(500);
    await tap(page.locator('button:has-text("Изчисли")'));
    await page.locator('text=Използвани КИД, НКПД, МОД и ТЗПБ').waitFor();
    const payslip = page.locator('main table tbody tr:has-text("Георгиева")').first();
    await payslip.waitFor();
    if (phone && vw < 600) {
      // On a phone every value of the payslip is shown with its column title.
      const labels = await payslip.locator('td').evaluateAll(tds => tds.map(td => td.getAttribute('data-label')));
      for (const want of ['Бруто', 'Нето', 'ДДФЛ']) if (!labels.includes(want)) throw new Error(`payslip card without "${want}"`);
    }
    await tap(page.locator('summary:has-text("Използвани КИД, НКПД, МОД и ТЗПБ")'));
    const basis = await page.locator('[data-testid=payroll-nomenclature] table').innerText();
    for (const want of ['69.20', '24116004']) if (!basis.includes(want)) throw new Error(`no ${want} in the basis table`);
    await shot('payroll-result');
    await assertLayout('ведомост');
    await download(() => tap(page.locator('button:has-text("Експорт в Excel")')), /\.xlsx$/);
    await tap(page.locator('.tabs button:has-text("Декларации")'));
    await download(() => tap(page.locator('button:has-text("Създай файлове за НАП")')), /\.zip$/i);
    await blazorError(page);
  });

  await step('сценарий C: фактура – чернова, редакция, осчетоводяване, преглед и PDF', async () => {
    await go('/');
    await tap(page.locator('button:has-text("Нов документ")'));
    await assertDialog();
    const m = page.locator('.modal');
    await m.getByLabel('Контрагент').selectOption({ label: 'Клиент АД (831641791)' });
    const line = m.locator('table tbody tr').first();
    await line.locator('td:nth-child(2) input').fill('Счетоводна услуга');
    await line.locator('td:nth-child(4) input').fill('2');
    await line.locator('td:nth-child(5) input').fill('150');
    await line.locator('td:nth-child(5) input').blur();
    const acc = line.locator('td:nth-child(9) select');
    await acc.selectOption(await acc.locator('option', { hasText: '703' }).first().getAttribute('value'));
    await shot('invoice-dialog');
    await assertDialog();
    await tap(m.locator('footer button:has-text("Запиши чернова")'));
    await m.waitFor({ state: 'detached' });
    const draft = page.locator('main tbody tr:has-text("Клиент АД")').first();
    await draft.waitFor();
    // Reopen the draft, change the quantity, then post it.
    await tap(draft);
    await tap(page.locator('main .toolbar button:has-text("Отвори")'));
    await assertDialog();
    const qty = page.locator('.modal table tbody tr').first().locator('td:nth-child(4) input');
    await qty.fill('3');
    await qty.blur();
    await page.locator('.modal >> text=Общо 540,00').waitFor();
    await tap(page.locator('.modal footer button:has-text("Запиши и осчетоводи")'));
    await page.waitForTimeout(1200);
    if (await page.locator('.modal .alert.error').count()) throw new Error(await page.locator('.modal .alert.error').innerText());
    if (await page.locator('.modal').count()) await tap(page.locator('.modal footer button:has-text("Затвори")'));
    const posted = page.locator('main tbody tr:has-text("Клиент АД")').first();
    await posted.locator('text=Осчетоводен').waitFor();
    if (!(await posted.innerText()).includes('540,00')) throw new Error('posted total is not 540,00: ' + await posted.innerText());
    await tap(posted);
    await tap(page.locator('main .toolbar button:has-text("Отвори")'));
    await page.locator('.modal >> text=не може да се променя').waitFor();
    await tap(page.locator('.modal footer button:has-text("Затвори")'));
    await download(() => tap(page.locator('button:has-text("Печат (PDF)")')), /\.pdf$/);
    await assertLayout('продажби');
  });

  await step('сценарий D: справка – период, търсене, подреждане, детайли и Excel', async () => {
    await go('/reports');
    await page.getByLabel('Справка').selectOption({ label: 'Дневник на продажбите (документи)' });
    await page.getByLabel('От').fill('2026-01-01');
    await page.getByLabel('До').fill('2026-12-31');
    await tap(page.locator('button:has-text("Покажи")'));
    const table = page.getByTestId('report-table');
    await table.waitFor();
    const filter = page.getByTestId('report-filter');
    await filter.fill('Клиент');
    await page.waitForTimeout(400);
    if (!(await page.getByTestId('report-count').innerText()).includes('Показани 1 от 1')) throw new Error('filter: ' + await page.getByTestId('report-count').innerText());
    await filter.fill('няма-такъв-ред');
    await page.locator('text=Няма редове, отговарящи на търсенето.').waitFor();
    await filter.fill('');
    const sortBtn = table.locator('thead button:has-text("Дата")').first();
    await tap(sortBtn);
    if ((await table.locator('thead th[aria-sort="ascending"]').count()) !== 1) throw new Error('sort by tap did not mark the column');
    await tap(sortBtn);
    if ((await table.locator('thead th[aria-sort="descending"]').count()) !== 1) throw new Error('second tap did not reverse the order');
    await tap(table.locator('tbody tr').first());
    const detail = page.getByTestId('report-detail');
    await detail.waitFor();
    if (!(await detail.innerText()).includes('Клиент АД')) throw new Error('detail view without the record');
    await shot('report-detail');
    await assertLayout('справки');
    await download(() => tap(page.locator('button:has-text("Експорт в Excel")')), /\.xlsx$/);
    await go('/trial-balance');
    await tap(page.locator('button:has-text("Покажи")'));
    await page.locator('main td:has-text("411")').first().waitFor();
    await assertLayout('оборотна ведомост');
  });

  await step('сценарий E: файлове – банково извлечение, грешен файл, архив на фирма', async () => {
    await go('/bank');
    const account = page.getByLabel('Сметка');
    const bank = await account.locator('option', { hasText: '503' }).first().getAttribute('value');
    await account.selectOption(bank);
    await page.waitForTimeout(500);
    const input = page.locator('label.button:has-text("Импорт на извлечение") input[type=file]');
    // A damaged file gives a clear message and changes nothing.
    await input.setInputFiles({ name: 'damaged.xml', mimeType: 'text/xml', buffer: Buffer.from('<Document><BkToCstmrStmt>') });
    await page.locator('.alert.error:has-text("Файлът не може да се прочете")').waitFor();
    await input.setInputFiles({ name: 'statement.xml', mimeType: 'text/xml', buffer: Buffer.from(CAMT) });
    await assertDialog();
    await page.locator('.modal >> text=Прочетени 2 движения').waitFor();
    await shot('bank-import');
    await tap(page.locator('.modal footer button:has-text("Затвори")'));
    await page.locator('main tbody tr:has-text("КЛИЕНТ АД"), main tbody tr:has-text("такса")').first().waitFor();
    await go('/archive');
    const file = await download(() => tap(page.locator('button:has-text("Изтегли .accai")')), /\.accai$/);
    await page.locator('label.button:has-text("Избери файл .accai") input[type=file]').setInputFiles(file);
    await page.locator('text=Замени фирмата').waitFor();
    page.once('dialog', d => d.accept());
    await tap(page.locator('button:has-text("Замени фирмата")'));
    await page.locator('text=е качена и отворена').waitFor();
    await go('/contacts');
    await page.locator('main td:has-text("Клиент АД")').waitFor();
    await blazorError(page);
  });

  await step('ДДС: период, дневници и файлове за НАП', async () => {
    await go('/vat');
    await page.getByLabel('Месец').selectOption(String(new Date().getMonth() + 1));
    await tap(page.locator('button:has-text("Покажи")'));
    await page.locator('.tabs button:has-text("Дневник за продажбите (1)")').waitFor();
    await tap(page.locator('.tabs button:has-text("Дневник за продажбите")'));
    await assertLayout('дневник за продажбите');
    await download(() => tap(page.locator('button:has-text("Файлове за НАП")')), /\.zip$/i);
  });

  await step('връзка: прекъсване и възстановяване на интернет', async () => {
    await ctx.setOffline(true);
    await page.evaluate(() => window.dispatchEvent(new Event('offline')));
    await page.locator('.offline-banner').waitFor({ state: 'visible' });
    await ctx.setOffline(false);
    await page.evaluate(() => window.dispatchEvent(new Event('online')));
    await page.locator('.offline-banner').waitFor({ state: 'hidden' });
    await page.waitForTimeout(1500);
    // The app keeps working (or reconnects) once the network is back.
    await page.reload();
    await page.locator('main h1').first().waitFor();
    await go('/journal');
    await blazorError(page);
  });

  await step('изход и повторен вход', async () => {
    if (drawer) {
      await tap(page.getByTestId('nav-toggle'));
      await tap(page.locator('#app-nav button:has-text("Изход")'));
    } else {
      await tap(page.locator('.topbar button:has-text("Изход")'));
    }
    await page.waitForURL(u => u.pathname.startsWith('/account/login'));
    await assertLayout('вход');
    await page.fill('input[name=email]', email);
    await page.fill('input[name=password]', 'parola123');
    await tap(page.locator('button[type=submit]'));
    await page.waitForURL(u => !u.pathname.startsWith('/account'));
    await page.locator('main h1').first().waitFor();
    // A page that needs a session sends a signed-out visitor to the sign-in page.
    const other = await browser.newContext({ ...cfg.device });
    const p2 = await other.newPage();
    await p2.goto(BASE + '/payroll');
    await p2.waitForURL(u => u.pathname.startsWith('/account/login'));
    await other.close();
  });

  await ctx.close();
  return { cfg, engine, results, problems };
}

const CAMT = `<?xml version="1.0" encoding="UTF-8"?>
<Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02"><BkToCstmrStmt><Stmt><Id>STMT-1</Id>
<FrToDt><FrDtTm>2026-03-01T00:00:00</FrDtTm><ToDtTm>2026-03-31T23:59:59</ToDtTm></FrToDt>
<Acct><Id><IBAN>BG80BNBG96611020345678</IBAN></Id><Ccy>EUR</Ccy></Acct>
<Ntry><Amt Ccy="EUR">120.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>${new Date().toISOString().slice(0, 10)}</Dt></BookgDt>
<NtryDtls><TxDtls><Refs><AcctSvcrRef>TX-001</AcctSvcrRef></Refs><RltdPties><Dbtr><Nm>КЛИЕНТ АД</Nm></Dbtr></RltdPties>
<RmtInf><Ustrd>Плащане по фактура</Ustrd></RmtInf></TxDtls></NtryDtls></Ntry>
<Ntry><Amt Ccy="EUR">35.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts><BookgDt><Dt>${new Date().toISOString().slice(0, 10)}</Dt></BookgDt>
<NtryDtls><TxDtls><Refs><AcctSvcrRef>TX-002</AcctSvcrRef></Refs><RltdPties><Cdtr><Nm>Непознат ЕООД</Nm></Cdtr></RltdPties>
<RmtInf><Ustrd>такса</Ustrd></RmtInf></TxDtls></NtryDtls></Ntry>
</Stmt></BkToCstmrStmt></Document>`;

(async () => {
  const browsers = { chromium: await chromium.launch() };
  if (configs.some(c => c.engine === 'webkit')) {
    try { browsers.webkit = await webkit.launch(); }
    catch (e) { console.log('WebKit is not available: ' + e.message.split('\n')[0]); }
  }
  const all = [];
  const queue = [...configs];
  await Promise.all(Array.from({ length: Math.min(parallel, queue.length) }, async () => {
    while (queue.length) all.push(await runDevice(queue.shift(), browsers));
  }));
  for (const b of Object.values(browsers)) await b.close();

  // Test matrix: device × step.
  all.sort((a, b) => CONFIGS.indexOf(a.cfg) - CONFIGS.indexOf(b.cfg));
  const steps = [...new Set(all.flatMap(r => r.results.map(x => x.step)))];
  const json = all.map(r => ({ device: r.cfg.name, label: r.cfg.label, engine: r.engine, viewport: r.cfg.device.viewport, results: r.results }));
  fs.writeFileSync(path.join(OUT, 'mobile-matrix.json'), JSON.stringify(json, null, 1));
  let md = `| Проверка | ${all.map(r => `${r.cfg.name}<br>${r.engine}`).join(' | ')} |\n|---|${all.map(() => ':-:').join('|')}|\n`;
  for (const s of steps) md += `| ${s} | ${all.map(r => { const x = r.results.find(y => y.step === s); return !x ? '–' : x.ok ? '✅' : '❌'; }).join(' | ')} |\n`;
  const failures = all.flatMap(r => r.results.filter(x => !x.ok).map(x => `- ${r.cfg.name} · ${x.step}: ${x.detail}`));
  if (failures.length) md += `\nНеуспешни:\n${failures.join('\n')}\n`;
  fs.writeFileSync(path.join(OUT, 'mobile-matrix.md'), md);
  console.log('\n' + md);
  console.log(failures.length ? `FAILED: ${failures.length}` : 'ALL OK');
  process.exitCode = failures.length ? 1 : 0;
})();
