// Shared helpers for the browser tests: sign-up, first company, layout checks.
const BASE = process.env.ACCAI_URL || 'http://127.0.0.1:5080';

/** Every screen reachable from the navigation, with the role needed to see it. */
const ROUTES = ['/', '/purchases', '/bank', '/inventory', '/assets', '/contacts', '/journal', '/trial-balance', '/vat',
  '/payroll', '/closing', '/saft', '/reports', '/accounts', '/assistant', '/archive', '/office', '/about'];

/** Collects JavaScript errors and failed requests of a page. */
function watch(page, problems, tag) {
  page.on('console', m => {
    // Chrome reports Blazor's own unload handler; it is harmless.
    if (m.type() === 'error' && !m.text().includes('unload is not allowed')) problems.push(`${tag} console: ${m.text()}`);
  });
  page.on('pageerror', e => problems.push(`${tag} pageerror: ${e.message}`));
  page.on('response', r => { if (r.status() >= 500) problems.push(`${tag} HTTP ${r.status()} ${r.url()}`); });
  page.on('requestfailed', r => {
    const f = r.failure()?.errorText || '';
    // Downloads and aborted navigations are not failures of the app.
    if (!/ERR_ABORTED|cancelled|NS_BINDING_ABORTED|Load request cancelled/i.test(f)) problems.push(`${tag} request failed: ${r.url()} ${f}`);
  });
}

async function blazorError(page) {
  if (await page.locator('#blazor-error-ui').isVisible().catch(() => false)) throw new Error('Blazor error UI shown');
  const err = page.locator('.alert.error:visible');
  if (await err.count()) throw new Error('error alert: ' + (await err.first().innerText()));
}

async function signUp(page, email, office = 'Тест офис') {
  await page.goto(BASE + '/account/signup');
  await page.fill('input[name=office]', office);
  await page.fill('input[name=fullName]', 'Тест Тестов');
  await page.fill('input[name=email]', email);
  await page.fill('input[name=password]', 'parola123');
  await page.fill('input[name=confirm]', 'parola123');
  // AUDIT_LENIENT lets the baseline audit get past controls that are broken on phones before the fix.
  await page.check('input[name=terms]', { timeout: process.env.AUDIT_LENIENT ? 3000 : 30000 }).catch(async e => {
    if (!process.env.AUDIT_LENIENT) throw e;
    await page.$eval('input[name=terms]', el => { el.checked = true; });
  });
  await page.click('button[type=submit]');
  await page.waitForURL(u => !u.pathname.startsWith('/account'));
  await page.locator('button:has-text("Нова фирма"):visible').first().waitFor();
  await page.waitForTimeout(1500);
}

async function createCompany(page, name = 'Алфа ООД', eik = '121684727') {
  await page.locator('button:has-text("Нова фирма"):visible').first().click();
  const m = page.locator('.modal');
  await m.getByLabel('Наименование').fill(name);
  await m.getByLabel('ЕИК').fill(eik);
  await m.getByLabel('Регистрирана по ЗДДС').check();
  await m.getByLabel('ДДС номер').fill('BG' + eik);
  await m.getByLabel('Лице, подаващо справките по ЗДДС: ЕГН').fill('7501020018');
  await m.getByLabel('Лице, подаващо справките по ЗДДС: име').fill('Тест Тестов');
  await m.getByLabel('Търсене в КИД-2025').fill('69.20');
  await m.locator('.picker-results button:has-text("69.20")').click();
  await m.locator('.picked >> text=69.20').waitFor();
  await m.locator('button:has-text("Създай")').click();
  await m.waitFor({ state: 'detached' });
  await blazorError(page);
}

/**
 * Layout problems of the current screen: the page scrolls sideways, controls are cut off by the viewport,
 * controls overlap each other, or touch targets are too small. Wide tables inside their own scroll area are allowed.
 */
async function layoutProblems(page, { minTarget = 0 } = {}) {
  return page.evaluate(({ minTarget }) => {
    const out = [];
    // Touch-size rules apply to touch screens and to every screen narrower than 1024 px.
    if (!(matchMedia('(pointer: coarse)').matches || innerWidth < 1024)) minTarget = 0;
    const vw = document.documentElement.clientWidth;
    if (document.documentElement.scrollWidth > vw + 1) out.push(`page scrolls sideways: ${document.documentElement.scrollWidth} > ${vw}`);
    const inScroller = el => {
      for (let p = el.parentElement; p; p = p.parentElement) {
        const s = getComputedStyle(p);
        if (/(auto|scroll)/.test(s.overflowX) && p.scrollWidth > p.clientWidth) return true;
      }
      return false;
    };
    const visible = el => {
      // checkVisibility() also excludes the content of closed <details>.
      if (el.checkVisibility && !el.checkVisibility({ visibilityProperty: true })) return false;
      const s = getComputedStyle(el);
      if (s.visibility === 'hidden' || s.display === 'none') return false;
      const r = el.getBoundingClientRect();
      return r.width > 0 && r.height > 0;
    };
    const controls = [...document.querySelectorAll('button, a[href], input:not([type=hidden]), select, textarea, label.button, summary')]
      .filter(visible).filter(el => !el.closest('[hidden], .visually-hidden, .skip-link') && (el.offsetParent !== null || getComputedStyle(el).position === 'fixed'));
    const describe = el => `${el.tagName.toLowerCase()}${el.id ? '#' + el.id : ''}${el.className && typeof el.className === 'string' ? '.' + el.className.trim().split(/\s+/).join('.') : ''} "${(el.innerText || el.value || el.getAttribute('aria-label') || '').trim().slice(0, 30)}"`;
    for (const el of controls) {
      const r = el.getBoundingClientRect();
      if ((r.right > vw + 1 || r.left < -1) && !inScroller(el)) out.push(`outside the viewport: ${describe(el)} (${Math.round(r.left)}..${Math.round(r.right)})`);
      // Links inside running text are exempt (WCAG 2.5.8 "inline" exception).
      const inline = el.matches('a') && el.closest('p, li, dd, .muted, .alert, .normative-source') && !el.closest('nav, .sidenav, .bottomnav, .toolbar');
      if (minTarget && !inline && el.matches('button, a[href], select, input:not([type=checkbox]):not([type=radio]), label.button, summary') && (r.height < minTarget - 0.5))
        out.push(`touch target ${Math.round(r.width)}×${Math.round(r.height)}: ${describe(el)}`);
    }
    // Overlap: two visible buttons whose boxes intersect.
    // The fixed top and bottom bars float over the scrolling content by design; they are checked against each other only.
    const bar = el => !!el.closest('.bottomnav, .topbar, .modal-backdrop footer');
    const btns = controls.filter(el => el.matches('button, a.button, label.button, select, input:not([type=checkbox]):not([type=radio])'));
    for (let i = 0; i < btns.length; i++) for (let j = i + 1; j < btns.length; j++) {
      const a = btns[i].getBoundingClientRect(), b = btns[j].getBoundingClientRect();
      if (btns[i].contains(btns[j]) || btns[j].contains(btns[i]) || bar(btns[i]) !== bar(btns[j])) continue;
      const ix = Math.min(a.right, b.right) - Math.max(a.left, b.left), iy = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top);
      if (ix > 2 && iy > 2) out.push(`overlap: ${describe(btns[i])} × ${describe(btns[j])}`);
    }
    return [...new Set(out)];
  }, { minTarget });
}

module.exports = { BASE, ROUTES, watch, blazorError, signUp, createCompany, layoutProblems };
