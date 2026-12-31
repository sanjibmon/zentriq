// CI and developers: browser checks of the design-system gallery (dist-gallery/design-system.html) in both themes at
// desktop, tablet and mobile widths. Writes screenshots, an accessibility report (axe-core, colour contrast included),
// font and overflow checks and, when a baseline folder is given, a screenshot comparison (pixelmatch).
// Usage: node scripts/ds-check.mjs <dist-gallery dir> <output dir> [<baseline dir>]
// The report is informational (exit code 0) unless the page cannot be loaded at all.
import { chromium } from 'playwright';
import { createServer } from 'node:http';
import { mkdir, readFile, writeFile, readdir } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { createRequire } from 'node:module';
import { extname, join } from 'node:path';

const [dist, out, baseline] = process.argv.slice(2);
if (!dist || !out) { console.error('usage: node scripts/ds-check.mjs <dist-gallery> <out> [<baseline>]'); process.exit(2); }
await mkdir(join(out, 'shots'), { recursive: true });
const require = createRequire(import.meta.url);
const axeSource = (() => { try { return require('fs').readFileSync(require.resolve('axe-core/axe.min.js'), 'utf8'); } catch { return null; } })();
const pixelmatch = (await import('pixelmatch').catch(() => null))?.default ?? null;
const pngMod = await import('pngjs').catch(() => null);
const PNG = pngMod?.PNG ?? pngMod?.default?.PNG ?? null;

const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.woff': 'font/woff', '.woff2': 'font/woff2', '.png': 'image/png' };
const server = createServer(async (req, res) => {
  const path = new URL(req.url, 'http://x').pathname;
  let body;
  try { body = await readFile(join(dist, path === '/' ? 'design-system.html' : path)); } catch { res.writeHead(404); res.end(); return; }
  res.writeHead(200, { 'content-type': types[extname(path)] ?? 'application/octet-stream' });
  res.end(body);
}).listen(4176);

const sizes = [['desktop', 1440, 900], ['tablet', 820, 1180], ['mobile', 390, 844]];
const browser = await chromium.launch(process.env.CHROME_PATH ? { executablePath: process.env.CHROME_PATH, args: ['--no-sandbox'] } : {});
const lines = ['# Design system browser checks', '', `Generated ${new Date().toISOString()}`, ''];
const summary = { shots: 0, a11y: 0, overflow: 0, fonts: 0, diffs: 0 };
for (const theme of ['light', 'dark']) {
  for (const [name, width, height] of sizes) {
    const tag = `${theme}-${name}`;
    const page = await browser.newPage({ viewport: { width, height }, reducedMotion: 'reduce' });
    const errors = [];
    page.on('pageerror', (e) => errors.push(e.message));
    await page.goto(`http://localhost:4176/design-system.html?theme=${theme}`, { waitUntil: 'networkidle' });
    await page.evaluate(() => document.fonts.ready);
    const facts = await page.evaluate(() => ({
      theme: document.documentElement.dataset.theme,
      fonts: [...document.fonts].filter((f) => f.status === 'loaded' && f.family.replace(/"/g, '') === 'Inter').map((f) => f.weight).sort(),
      overflow: Math.max(0, document.documentElement.scrollWidth - window.innerWidth),
    }));
    const file = join(out, 'shots', `${tag}.png`);
    await page.screenshot({ path: file, fullPage: true, animations: 'disabled' });
    summary.shots++;
    lines.push(`## ${tag} (${width}×${height})`, '');
    lines.push(`- Theme attribute: ${facts.theme}; Inter weights loaded: ${facts.fonts.join(', ') || 'none'}${facts.fonts.length < 4 ? ' **(expected 400, 500, 600, 700)**' : ''}`);
    if (facts.fonts.length < 4) summary.fonts++;
    lines.push(`- Horizontal page overflow: ${facts.overflow}px${facts.overflow > 0 ? ' **(should be 0)**' : ''}`);
    if (facts.overflow > 0) summary.overflow++;
    if (errors.length) lines.push(`- Script errors: ${errors.join('; ')}`);
    if (axeSource) {
      await page.addScriptTag({ content: axeSource });
      const res = await page.evaluate(async () => {
        // eslint-disable-next-line no-undef
        const r = await axe.run(document, { runOnly: { type: 'tag', values: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'] } });
        return r.violations.map((v) => ({ id: v.id, impact: v.impact, help: v.help, nodes: v.nodes.slice(0, 5).map((n) => n.target.join(' ') + (n.any[0]?.message ? ` — ${n.any[0].message}` : '')) }));
      });
      summary.a11y += res.length;
      lines.push(`- Accessibility (axe-core, WCAG 2.2 AA tags, colour contrast included): ${res.length ? `**${res.length} rule(s) with violations**` : 'no violations'}`);
      for (const v of res) { lines.push(`  - ${v.id} (${v.impact}): ${v.help}`); for (const n of v.nodes) lines.push(`    - \`${n}\``); }
    } else lines.push('- Accessibility: axe-core not installed, skipped');
    if (baseline && pixelmatch && PNG) {
      const old = join(baseline, `${tag}.png`);
      if (existsSync(old)) {
        const a = PNG.sync.read(await readFile(old)), b = PNG.sync.read(await readFile(file));
        if (a.width !== b.width || a.height !== b.height) { lines.push(`- Screenshot comparison: size changed ${a.width}×${a.height} → ${b.width}×${b.height}`); summary.diffs++; }
        else {
          const diff = new PNG({ width: a.width, height: a.height });
          const n = pixelmatch(a.data, b.data, diff.data, a.width, a.height, { threshold: 0.1 });
          const pct = (100 * n) / (a.width * a.height);
          if (n > 0) await writeFile(join(out, 'shots', `${tag}.diff.png`), PNG.sync.write(diff));
          if (pct > 0.1) summary.diffs++;
          lines.push(`- Screenshot comparison: ${n.toLocaleString()} pixels differ (${pct.toFixed(3)} %)${pct > 0.1 ? ' **(review the .diff.png)**' : ''}`);
        }
      } else lines.push('- Screenshot comparison: no baseline yet');
    } else lines.push(`- Screenshot comparison: ${baseline ? 'pixelmatch / pngjs not installed, skipped' : 'no baseline folder given'}`);
    lines.push('');
    await page.close();
  }
}
await browser.close();
server.close();
lines.splice(4, 0, `Summary: ${summary.shots} screenshots; ${summary.a11y} accessibility rule violation(s); ${summary.overflow} page(s) overflowing; ${summary.fonts} page(s) without all Inter weights; ${summary.diffs} screenshot(s) changed more than 0.1 %.`, '');
await writeFile(join(out, 'design-system-checks.md'), lines.join('\n'));
console.log(lines.slice(0, 6).join('\n'));
console.log((await readdir(join(out, 'shots'))).join(' '));
