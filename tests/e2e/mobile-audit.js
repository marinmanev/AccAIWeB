// Measures every screen at the phone and tablet sizes of the mobile task and prints the layout problems found.
// Used for the before/after audit in docs/MOBILE_TABLET_AUDIT.md:
//   ACCAI_URL=http://127.0.0.1:5080 node tests/e2e/mobile-audit.js [out-dir]
const { chromium } = require('playwright');
const { ROUTES, watch, signUp, createCompany, layoutProblems } = require('./lib/helpers');
const out = process.argv[2] || '/tmp/mobile-audit';
require('fs').mkdirSync(out, { recursive: true });
const sizes = [[320, 640], [360, 800], [390, 844], [430, 932], [768, 1024], [820, 1180], [1024, 1366], [844, 390], [1180, 820]];
(async () => {
  const browser = await chromium.launch();
  const problems = [];
  const ctx = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 1 });
  const page = await ctx.newPage();
  watch(page, problems, 'audit');
  await signUp(page, `audit${Date.now()}@example.com`);
  await createCompany(page);
  const report = {};
  for (const [w, h] of sizes) {
    await page.setViewportSize({ width: w, height: h });
    for (const r of ROUTES) {
      await page.evaluate(p => { history.pushState(null, '', p); window.dispatchEvent(new PopStateEvent('popstate')); }, r);
      await page.waitForTimeout(600);
      const p = await layoutProblems(page, { minTarget: w < 1100 ? 44 : 0 });
      report[`${w}x${h} ${r}`] = p;
      if (w === 390 || w === 820) await page.screenshot({ path: `${out}/${w}x${h}${r.replace(/\W+/g, '_') || '_'}.png`, fullPage: true });
    }
  }
  require('fs').writeFileSync(`${out}/report.json`, JSON.stringify(report, null, 1));
  const summary = {};
  for (const [k, v] of Object.entries(report)) {
    const size = k.split(' ')[0];
    summary[size] ??= { screens: 0, sideways: 0, outside: 0, overlap: 0, smallTargets: 0 };
    summary[size].screens++;
    if (v.some(x => x.startsWith('page scrolls'))) summary[size].sideways++;
    summary[size].outside += v.filter(x => x.startsWith('outside')).length;
    summary[size].overlap += v.filter(x => x.startsWith('overlap')).length;
    summary[size].smallTargets += v.filter(x => x.startsWith('touch target')).length;
  }
  console.table(summary);
  console.log(problems.length ? 'JS/HTTP problems:\n' + problems.join('\n') : 'no JS/HTTP problems');
  await browser.close();
})();
