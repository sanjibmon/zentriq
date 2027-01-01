# Zentriq design system

The Zentriq console's design foundation (Phase 1 of the modernization) and its application shell (Phase 2). It covers the
tokens, the shared components, themes, the shell, navigation and routing, responsive rules, accessibility and the
frontend tests. Every page uses it already: the older variables and
class names are mapped onto the tokens, so no feature page had to change.

## Files

| File | Contents |
| --- | --- |
| `frontend/src/styles/tokens.css` | All design tokens (CSS custom properties), light and dark values, Inter `@font-face`, mapping of the older variables |
| `frontend/src/styles/components.css` | Component styles built only from tokens: the existing classes (`.btn`, `.in`, `.tabs`, `.pill`, `.t`, `.panel`, `.kpi`, `.callout`, `.modal-card`) and the new `zq-*` primitives |
| `frontend/src/components/ds.tsx` | New components: Button, IconButton, StatusBadge, Badge, Card, KpiCard, Alert, Tabs, TabPanel, Input, SearchInput, PasswordInput, Textarea, Select, RadioGroup, Switch, Spinner, Skeleton, EmptyState, NoResults, ErrorState, Tooltip |
| `frontend/src/components/Toast.tsx` | ToastProvider and `useToast()` |
| `frontend/src/components/ui.tsx`, `Form.tsx`, `Modal.tsx`, `Confirm.tsx` | Existing components, extended without changing how they are called |
| `frontend/src/assets/fonts/Inter-*.woff` | Inter 4.000, weights 400, 500, 600, 700 (Latin subsets) |
| `frontend/public/licenses/Inter-OFL.txt` | The font licence, served with the console |
| `frontend/src/styles/shell.css` | The application shell: navigation, top bar, menus, search, drawer, breadcrumbs |
| `frontend/src/design/contrast.ts` | WCAG contrast helpers and the token pairs that must stay readable |
| `frontend/src/dev/design-system.tsx` | The component gallery (developers and CI only) |
| `frontend/scripts/ds-check.mjs` | Browser checks of the gallery: axe-core, contrast, fonts, overflow, screenshot comparison |

Stylesheet order (`main.tsx`): `zentriq.css`, `app.css`, `modern.css`, then `tokens.css`, `components.css` and `shell.css`. The last
three win by order; they use the same selectors as the older sheets for the themes.

## Colour

Approved palette: primary navy `#17334B`, primary blue `#2879C7`, accent teal `#159B94`, page background `#F1F5F9`.
Components use semantic tokens, never these primitives directly.

| Token | Light | Dark | Use |
| --- | --- | --- | --- |
| `--zq-bg` | `#F1F5F9` | `#0B1622` | Page background |
| `--zq-surface-1` | `#FFFFFF` | `#111F2D` | Cards, panels, tables, modals |
| `--zq-surface-2` | `#F6F8FB` | `#162739` | Table headers, hover, insets |
| `--zq-surface-3` | `#E9EEF3` | `#1D3145` | Pressed, tracks, neutral fills |
| `--zq-border` / `--zq-border-strong` | `#DCE3EA` / `#C5D0DA` | `#24384B` / `#334C63` | Dividers, card borders |
| `--zq-control-border` | `#7A8B9C` | `#6A829B` | Inputs, selects, switches (3:1 against surfaces) |
| `--zq-text` | `#0F2233` | `#E6EDF3` | Body text |
| `--zq-text-muted` | `#4D6072` | `#A9B8C6` | Secondary text, labels |
| `--zq-text-faint` | `#5F7182` | `#91A3B4` | Helper text, metadata |
| `--zq-text-link` | `#1F6AB3` | `#6DB1EE` | Links |
| `--zq-primary` / `-hover` / `-active` | `#2879C7` / `#2370B8` / `#1F6AB3` | `#2879C7` / `#2370B8` / `#1F6AB3` | Primary buttons |
| `--zq-interactive` | `#2370B8` | `#5AA7EC` | Active tabs, outline buttons, checked controls, focus |
| `--zq-accent` | `#159B94` | `#2CC0B6` | Teal indicators, charts (not for small text) |
| `--zq-rail-bg` | `#17334B` | `#08131E` | Navigation rail |
| `--zq-success` / `-soft` / `-solid` | `#17703F` / `#E3F4EA` / `#1E8A4F` | `#4CC38A` / `#12301F` / `#2E9E66` | Success |
| `--zq-warning` … | `#8A5409` / `#FBF0DC` / `#C27C12` | `#E5A94A` / `#36280F` / `#C98A1E` | Warning |
| `--zq-critical` … | `#B3261E` / `#FBE6E4` / `#C9372C` | `#F2786E` / `#3A1714` / `#C0392B` | Critical, destructive |
| `--zq-info` … | `#1F5FA8` / `#E4EEFA` / `#2879C7` | `#7DB4F0` / `#132A44` / `#3487D6` | Information |
| `--zq-pending` … | `#5B4BB7` / `#ECEAFB` / `#6E5DD3` | `#A99CF2` / `#231F45` / `#7D6CE0` | Pending, queued |
| `--zq-neutral` … | `#4D6072` / `#E9EEF3` / `#7A8B9A` | `#A9B8C6` / `#1D3145` / `#6F8497` | Neutral, unknown |
| `--zq-chart-1` … `-6` | blue, teal, amber, violet, red, slate | lighter equivalents | Chart series |

The status text colour on its `-soft` background is 4.5:1 or more in both themes. Brand blue on white is 4.52:1, so it is
used for primary buttons (white label) but not for links on the light page background (4.12:1); links use
`--zq-text-link`.

## Typography

Inter, self-hosted (`font-display: swap`), with `"Segoe UI Variable Text", "Segoe UI", system-ui` as the fallback. Sizes
stay small for information density.

| Role token | Value | Use |
| --- | --- | --- |
| `--zq-type-page-title` | 600 22/1.25 | `h1` in the page header |
| `--zq-type-section` | 600 16/1.25 | Section and dialog headings |
| `--zq-type-card-title` | 600 14/1.25 | Card and panel titles |
| `--zq-type-body` | 400 14/1.45 | Body text, inputs |
| `--zq-type-table` | 400 13/1.45 | Table cells |
| `--zq-type-label` | 500 13/1.25 | Form labels |
| `--zq-type-helper` | 400 12/1.45 | Hints, validation messages |
| `--zq-type-meta` | 500 11/1.25 | Badges, metadata |
| `--zq-type-button` | 500 13/1 | Buttons |
| `--zq-type-nav` | 500 13/1.2 | Navigation |

Sizes: `--zq-text-2xs` 11 · `xs` 12 · `sm` 13 · `md` 14 · `lg` 16 · `xl` 18 · `2xl` 22 · `3xl` 26 (KPI values). Numbers in
tables and KPIs use tabular figures.

## Spacing, radius, elevation

- Spacing (4 px grid): `--zq-space-1` 4 · `2` 8 · `3` 12 · `4` 16 · `5` 20 · `6` 24 · `8` 32 · `10` 40 · `12` 48.
- Radius: `--zq-radius-control` 8 (buttons, inputs), `--zq-radius-card` 12 (cards, panels, tables),
  `--zq-radius-overlay` 14 (modals, drawers), `--zq-radius-menu` 8 (menus, tooltips), `--zq-radius-full` (pills).
- Elevation: `--zq-shadow-1` cards (none in dark), `--zq-shadow-2` menus, popovers, toasts, `--zq-shadow-3` modals and
  drawers. No gradients or decorative effects.
- Controls: `--zq-control-sm` 28, `--zq-control-md` 34, `--zq-control-lg` 40; on touch screens controls grow to
  `--zq-touch-target` 44.
- Layers: dropdown 50, sticky 60, modal 100, toast 120, tooltip 130.

## Components

All components render the class names that pages already write by hand, so both look the same.

| Component | Variants and states | Notes |
| --- | --- | --- |
| `Button` | `primary`, `secondary`, `default`, `outline`, `ghost`, `danger`, `danger-solid`; `sm` / `md` / `lg`; `disabled`; `loading` (spinner, `aria-busy`, no clicks) | `type="button"` by default; `icon` prop |
| `IconButton` | any button variant | `label` is the accessible name and the tooltip |
| `StatusBadge` | success, warning, critical, info, pending, disabled, unknown | Always shows a text label |
| `Pill` (existing) | `ok`, `warn`, `crit`, `info`, `''`, and new `pending`, `disabled`, `unknown` | `Tone` type extended, `statusTone()` unchanged |
| `Badge` | neutral, ok, warn, crit, info, pending, primary; `count`; `outline` | Labels and counts |
| `Card` | standard, info, warning, critical, success, status, chart | Header (title, sub, actions), body, footer; labelled region |
| `KpiCard`, `Kpis` (existing) | | Same `.kpi` look |
| `Alert`, `Callout` (existing) | info, ok, warn, crit; optional title | Critical is `role="alert"` |
| `Tabs`, `TabPanel` | segmented (default), underline; counts; disabled tabs | WAI-ARIA tabs: arrow keys, Home, End; reports the chosen tab only |
| `DataTable` (existing) | new optional: `loading`, `error` + `onRetry`, `selected`, `sort` + `onSort`; column `align`, `sortable` | Tables that do not pass them behave exactly as before; column filters kept |
| `Pager` (existing) | | Unchanged |
| `Input`, `Textarea`, `Select` | `invalid`, `disabled`, `readOnly`, `sm` | `aria-invalid` when invalid |
| `SearchInput`, `PasswordInput` | | Escape clears search; show / hide password |
| `RadioGroup`, `Switch`, `Check` (existing) | disabled | Fieldset with legend; switch is a checkbox with `role="switch"` |
| `Field` (existing) | new `error` prop | The error replaces the hint and is announced; required fields announce "(required)" |
| `Modal` (existing) | | Same props; now labelled by its title, focus moves in, Tab stays inside, focus returns to the opener (since Phase 2 also when a field has `autoFocus`) |
| `useConfirm` (existing) | | Same calling convention and results; same focus handling as Modal |
| `Toast` (`useToast().show`) | info, ok, warn, crit; title; duration | Polite `status`, critical `alert` kept until dismissed; at most 4; pauses on hover and focus |
| `Spinner`, `Skeleton`, `Loading` (existing) | | `Loading` now shows a spinner and is `role="status"` |
| `EmptyState`, `NoResults` | | Icon, title, text, actions |
| `ErrorState`, `ErrorBox` (existing) | network, permission, not found, server, request | Plain words; server (5xx) details and stack traces are never shown; 4xx shows the API's problem title |
| `Tooltip` | top, bottom | Hover and focus, Escape closes, `aria-describedby` on the trigger; supplementary text only |

Layout primitives: `.zq-stack` (vertical), `.zq-cluster` (wrapping row), `.zq-grid` (auto-fit columns, `--zq-min`),
`.zq-split`. The gap is set with `--zq-gap`.

## Themes

- Light by default. Dark when the operating system prefers dark and `<html>` has no `data-theme`, or when
  `<html data-theme="dark">`. `data-theme="light"` forces light.
- `tokens.css` holds the dark values twice (OS preference and `data-theme`); a unit test keeps the two identical.
- The user chooses Light, Dark or System in the top bar or the account menu (`src/app/theme.ts`). The choice is kept in
  this browser only, in `localStorage` under `zq.theme` (`light` or `dark`; no entry means System). It is not stored on
  the server and does not follow the user to another browser.
- `public/theme-init.js` sets `data-theme` before the first paint. It is a file because the Content Security Policy
  allows no inline script. Its rules must stay the same as `theme.ts`; a unit test and the browser check compare them.
- No component reads the theme. Printing always uses light.
- Embedded Grafana (Phase 4) should follow the same value (`theme=light|dark` in its URL).

## Application shell, navigation and routing

| File (`frontend/src/`) | Contents |
| --- | --- |
| `app/nav.ts` | The nine groups and 38 pages (34 and the four dashboards): label, address, permission, licence section, server module, search keywords |
| `app/access.ts` | What licence and permissions mean for a page: open, locked or hidden |
| `app/routes.tsx` | The route table: every address and alias, its page, title and navigation item; breadcrumbs and tab titles |
| `app/lazyPage.ts` | Loads a page's script when it is opened; reloads once when an upgrade replaced the files |
| `components/Shell.tsx` | Navigation, top bar, breadcrumbs, drawer |
| `components/GlobalSearch.tsx` | Search dialog (Ctrl+K) |
| `components/Popover.tsx`, `PageBoundary.tsx` | Menus of the top bar; keeps an error inside its page |

Rules:

- **Groups are presentation only.** No permission or licence rule may depend on a group. `section` and `module` belong to
  the page and use the licence's fixed identifiers; never rename them.
- **The console shows, the server decides.** Locks and hidden pages are a help for the user. Every request is checked by
  `RequireAuthorization` and `RequireModule` in the API.
- **To add a page:** add it to `NAV` in `nav.ts` and to `LANDING_ORDER`, add its address to `ROUTES` in `routes.tsx` with
  `lazyPage(...)`, and give it a `PageHead` with the page's title. Breadcrumbs, tab title, menu state, search by name and
  the licence check follow from these entries. The tests fail when a page has no route or an address exists twice.
- **Old addresses stay.** Move a page by making the old address an alias.
- **Breadcrumbs** come from the route table. A page does not draw its own; on record pages the title given to `PageHead`
  becomes the last breadcrumb.
- **Search** asks existing list APIs, and only those that the role allows and the licence includes, because the server
  records a request for an unlicensed module as a blocked attempt.

## Dashboards

The building blocks are in `frontend/src/features/dashboards/parts.tsx`; all styles start with `.zqd`.

- **Data:** add an API to `sources.ts` with the pages whose permission and licence apply, and read it with `useSource(id)`.
  Cards that use the same API share one request. Do not call the API client from a card.
- **Cards:** `Kpi` and `KpisOf` for key figures, `Widget` for charts and lists, `LinkedChart` and `Facts` inside them. They
  bring the loading, empty, error and not-updated states.
- **Values:** pass `null` when there is nothing to measure. Never pass 0 for a missing value.
- **Status** is always a word next to the colour: Good, Needs attention, Critical.
- **Links:** link a figure only to a list that shows what it counts. If the list is wider, say so in the hint.
- **Device filter:** `app/deviceFilter.ts` (address, links, requests of lists) and `DeviceFilterBar.tsx`. A source follows it with `device: true` in
  `sources.ts`; the others are marked *Not filtered* by themselves. A figure that does not follow it although its API does gets `unfiltered`. Links go through
  `DrillLink`, `facet()` or `facetOf()`. A new list that takes the filter is added to `PAGES` and `APIS`, and on the server it gets a `DeviceQuery`.
- **No goals, changes or history** on the four dashboards: they belong to the Executive Summary.
- **Check:** `tests/dashboards/api_check.py` compares the filter with the data scope of PostgreSQL, `tests/dashboards/scale.sql` makes 20,000 test devices, and `tests/dashboards/server.py` starts a real server with test data, and `scripts/dashboard-check.mjs` compares the
  figures with independent counts. Add a line there for every new figure.

## Responsive rules

Breakpoints: mobile below 640 px, tablet 640–1023 px, laptop 1024–1439 px, desktop 1440 px and wider.

- Pages never scroll sideways; tables scroll inside `.tbl-wrap`.
- Tabs scroll horizontally when they do not fit; page-header actions wrap.
- Below 640 px: modals become bottom sheets at full width, form grids use one column, footer buttons fill the row,
  toasts span the screen.
- On touch screens (`pointer: coarse`) buttons, inputs and tabs are at least 44 px high.
- Navigation: full menu from 1024 px, icon bar from 640 to 1023 px (the user can open it), drawer below 640 px. The
  drawer holds the focus and closes with Escape, a tap outside it, or after choosing a page.
- No enterprise data is hidden to fit a small screen. Page-specific mobile layouts are Phase 5 (read-only dashboards
  first).

## Accessibility (WCAG 2.2 AA)

- Text contrast 4.5:1 (normal text) and 3:1 (control borders, focus ring, non-text indicators), checked for both themes
  by `src/design/tokens.test.ts` (28 pairs) and in the browser by axe-core in CI.
- Visible focus: a 2 px ring (`--zq-focus-ring`) on buttons, tabs, links and switches; inputs show a focus border and halo.
- Status is never colour alone: every badge and pill has text; the unknown status uses an outline dot.
- Dialogs: `aria-modal`, labelled by their title, focus moved in and returned, Tab trapped, Escape closes.
- Form controls have labels; invalid fields set `aria-invalid` and their message is announced.
- Reduced motion: animations and transitions are switched off when the user asks for less motion (the spinner keeps
  a slow turn so loading stays visible).
- No CSP change: fonts are same-origin (`font-src 'self'`), no inline scripts, no external requests.

## Component gallery

`frontend/design-system.html` (source `src/dev/design-system.tsx`) shows every component and token in both themes with
example values that never reach the API. It is built only by `vite.gallery.config.ts` into `dist-gallery/`, which is
not part of `frontend/dist`, the API's `wwwroot` or the MSI, so installed servers do not serve it.

- Locally: `cd frontend && npm install && npm run gallery` (opens `/design-system.html`; `?theme=dark` starts in dark).
- CI: every `ci-quick` run builds it, checks it and publishes the screenshots and report to the `ci-quick-logs` branch
  (`design-system/`).

## Frontend tests

| What | Command | Where |
| --- | --- | --- |
| Unit and component tests (Vitest 3.2, React Testing Library 16, jsdom 26, axe-core 4.10) | `npm test` (once), `npm run test:watch` | `src/**/*.test.ts(x)`; setup `src/test/setup.ts`; JUnit file `test-results/frontend-junit.xml` |
| Type check (includes the tests) | `npm run typecheck` | also part of `npm run build` |
| Browser check of the console | `npm run build && node scripts/shell-check.mjs dist out` | every address, four widths, both themes, menus, first paint, size; example data, the product's CSP; needs `playwright` |
| Browser checks of the gallery | `npm run gallery:build && node scripts/ds-check.mjs dist-gallery out [baseline]` | needs `playwright` (and `pixelmatch`, `pngjs` for comparison) |

Tests: `src/design/tokens.test.ts` (palette, contrast in both themes, dark-block parity, self-hosted fonts, older
variables mapped), `src/components/ds.test.tsx` (buttons, status, form controls, tabs, loading, empty and error states,
cards, tooltips, theme), `src/components/ui.test.tsx` (DataTable old and new behaviour, statusTone, Pill, Loading,
ErrorBox, Field, PageHead), `src/components/overlays.test.tsx` (Modal, Confirm, Toast). `src/app/access.test.ts` and
`routes.test.tsx` (navigation, licence states, permissions and every address compared with the rules of build 185, frozen
in `src/test/fixtures/legacy.ts`; the module of each page compared with the server source), `src/app/App.test.tsx` (the
running console: routing, locks, drawer, menus, notifications, theme, search). Accessibility checks use
axe-core in jsdom (`src/test/a11y.ts`); colour contrast is checked from the tokens and in the browser.

CI (`ci-quick`, every push to `dev/**`): step "Web console unit tests (Vitest)" fails the job on a failing test. Step "Console
shell browser checks" fails the job when an address, width, theme or menu fails, or when the first script exceeds
400 kB (`shell/` on `ci-quick-logs`). Step
"Design system browser checks" (report only) screenshots the gallery in light and dark at 1440, 820 and 390 px, runs
axe-core with WCAG 2.2 AA rules including colour contrast, checks that all four Inter weights load and that nothing
overflows, and compares the screenshots with the `ci-visual-baseline` branch (pixelmatch, threshold 0.1 % of pixels;
a `.diff.png` is written for each change). The first run stores the baseline; to accept intended changes, run
`ci-quick` by hand with "update_visual_baseline". Logs: `console-tests.log`, `frontend-junit.xml`,
`design-system/design-system-checks.md` on `ci-quick-logs`.

## Migrating pages (Phase 5)

Phase 1 changed shared components only. About 930 inline `style={{…}}` blocks remain in 102 feature files. For each
page in Phase 5:

1. Replace hand-written buttons, pills, tabs and inputs with the components (same classes, so the look does not jump).
2. Replace inline spacing with layout primitives (`zq-stack`, `zq-cluster`, `zq-grid`) or spacing tokens.
3. Replace ad-hoc empty, loading and error markup with `EmptyState`, `Skeleton` / `Loading`, `ErrorState`.
4. Use `DataTable`'s `loading`, `error`, `align`, `selected` and `sort` instead of page-specific code.
5. Keep every API call, route, permission and workflow; add a component test for the page's main interactions.
6. New colours or sizes are added as tokens in `tokens.css`, never as literal values in pages.
