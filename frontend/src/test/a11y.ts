// Accessibility check for component tests: axe-core rules that work in jsdom (colour contrast needs a real browser and
// is checked from the tokens instead, see src/design/tokens.test.ts, and in CI by scripts/ds-check.mjs).
import axe from 'axe-core';

export async function a11yViolations(node: Element): Promise<string[]> {
  const res = await axe.run(node, { rules: { 'color-contrast': { enabled: false }, region: { enabled: false } } });
  return res.violations.map((v) => `${v.id}: ${v.help} (${v.nodes.length})`);
}
