# Phase 2 implementation report: application shell, navigation and routing

Zentriq web console modernization. Branch `dev/phase2-shell`, based on `c976214` (build 185 plus its test report). This is
an internal document: it is not part of the installer or the customer documentation package.

Status: **complete.** Released as `v1.1.1-build.186` (commit `4dc40da`).

## A. Executive summary

The console has a new shell: nine navigation groups, a top bar with breadcrumbs, search, theme, notifications and account
menus, an icon bar on tablets and a drawer on phones. All 34 pages, 49 routes and 13 aliases are kept.

- **Licence:** the licence section now belongs to each page instead of its menu group. For eleven kinds of licence, the
  same pages open, lock and hide as in build 185. Locked pages stay in the menu with the edition that includes them.
- **First load:** the script loaded first fell from 1,673 kB to 281 kB (449 kB to 89 kB compressed). Each page's script
  loads when the page is opened.
- **No back-end change:** no API, database, sign-in, session, CSRF, CSP, permission, licence, service or installer file
  was changed. `git diff c976214 -- backend agent licensing installer` is empty.

Two things that did not work before now do:

- On phones the old menu was off-screen with no way to open it.
- Dialogs whose first field takes the focus at once did not return the focus when closed. The Phase 1 report said that
  they did; that was wrong for those dialogs.

Three decisions are open (section L).

## B. Application shell

| Part | What was implemented |
| --- | --- |
| Sidebar | Nine groups that expand one at a time; the group of the open page opens by itself. The collapsed bar shows page icons with tooltips and a small lock. |
| Top bar | Menu button, breadcrumbs, search, licence status, theme, notifications, account |
| Breadcrumbs | Group › page › record, from the route table. Record pages show the record's name once it is loaded. |
| Page header | The existing `PageHead`, with title, subtitle and actions. Breadcrumbs moved from the pages to the shell. |
| Page errors | An error stays inside its page; the menu keeps working. Before, one page error blanked the console. |
| Responsive | Full menu from 1024 px, icon bar from 640 to 1023 px, drawer below 640 px |
| Keyboard | Skip link, Ctrl+K for search, arrow keys in menus and results, Escape closes, the drawer and dialogs hold and return the focus |

## C. Navigation mapping

Identifiers, addresses, permissions and licence sections are the ones of build 185. Six labels changed: AI Asset
Intelligence (was AI Tools), Endpoint Agents (Agents), Software License Management (Software Licenses), SaaS &
Application Inventory (Web Apps & Accounts), BitLocker & Encryption (BitLocker), and Activity & Events (Activity Log).
Search also finds the pages by their former names.

"Server module" is the module that the API checks. "Permission only" means the API checks the user's permission but no
licence module; this was already so. A user without the permission does not see the page, whatever the licence.

**Overview**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Dashboard | `/` | `overview` | `dashboards` | `dashboard.view` | In every edition |
| Executive Summary | `/executive` | `overview` | `dashboards` | `dashboard.view` | In every edition |

**Discovery & Intelligence**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Discovery & Scans | `/discovery` | `discover` | `discovery` | `assets.view` | In every edition |
| Network Inventory | `/network` | `discover` | `inventory` | `assets.view` | In every edition |

**Asset Management**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| IT Asset Inventory | `/assets` | `discover` | `inventory` | `assets.view` | In every edition |
| Asset Reconciliation | `/reconciliation` | `discover` | `inventory` | `assets.view` | In every edition |
| Non-IT Asset Inventory | `/non-it` | `discover` | `inventory` | `nonit.view` | In every edition |
| Hardware Inventory | `/hardware` | `discover` | permission only | `assets.view` | In every edition |
| IT Accessories | `/accessories` | `discover` | `inventory` | `accessories.view` | In every edition |
| Software Inventory | `/software` | `discover` | permission only | `assets.view` | In every edition |
| AI Asset Intelligence | `/ai-tools` | `discover` | `inventory` | `assets.view` | In every edition |
| Asset Lifecycle | `/lifecycle` | `infrastructure` | `lifecycle` | `lifecycle.view` | Locked: Advanced (Free includes it) |
| Software License Management | `/modules/licenses` | `secure` | `licenses` | `licenses.view` | Locked: Advanced |
| SaaS & Application Inventory | `/modules/webapps` | `secure` | `webapps` | `webapps.view` | Locked: Advanced |

**Infrastructure Management**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Cloud & Infrastructure | `/cloud` | `infrastructure` | `cloud` | `cloud.view` | Locked: Advanced (Free includes it) |

**Endpoint Management**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Device Experience | `/experience` | `discover` | `inventory` | `assets.view` | In every edition |
| Endpoint Agents | `/agents` | `discover` | permission only | `assets.view` | In every edition |
| Patch Management | `/modules/patch` | `secure` | `patch` | `patch.view` | Locked: Advanced |
| Scripts & Remediation | `/modules/scripts` | `secure` | `patch` | `scripts.view` | Locked: Advanced |
| Software Deployment | `/modules/deploy` | `secure` | `deployment` | `deploy.view` | Locked: Advanced |

**Security & Compliance**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Vulnerability Management | `/vulnerabilities` | `secure` | `vulnerability` | `vuln.view` | Locked: Advanced |
| Security Configuration | `/security` | `secure` | `configuration` | `security.view` | Locked: Advanced |
| Endpoint Privilege | `/security-pack/privilege` | `securitypack` | `securitypack` | `privilege.view` | Locked: Standard |
| BitLocker & Encryption | `/security-pack/bitlocker` | `securitypack` | `securitypack` | `bitlocker.view` | Locked: Standard |
| USB Device Control | `/security-pack/usb` | `securitypack` | `securitypack` | `devicecontrol.view` | Locked: Standard |

**Remote Support**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Remote Support | `/remote` | `remote` | `remote` | `remote.start` | Locked: Add-on |

**Insights & Automation**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Activity & Events | `/activity` | `discover` | `inventory` | `activity.view` | In every edition |
| Reports & Analytics | `/reports` | `insight` | `reports` | `reports.view` | In every edition |
| Integrations & Automation | `/integrations` | `insight` | `integrations` | `integrations.manage` | In every edition |

**Administration**

| Page | Address | Licence section | Server module | Permission | When not licensed |
| --- | --- | --- | --- | --- | --- |
| Licensing | `/licensing` | none (administration) | permission only | `licensing.manage` | Always available |
| Audit Logs | `/audit` | none (administration) | permission only | `audit.view` | Always available |
| Users, Roles & Groups | `/users` | none (administration) | permission only | `users.manage` | Always available |
| Backup & Restore | `/backup` | none (administration) | permission only | `backup.run` | Always available |
| System Settings | `/settings` | none (administration) | permission only | `settings.manage` | Always available |

A locked page shows a lock and its edition or add-on in the menu. Opened, it explains what is needed and links to
Licensing. It sends no request to its module's API.

## D. Routing architecture

**Before:** a chain of conditions in `App.tsx` compared the address with each page. The licence check looked only at menu
addresses, so aliases skipped it.

**Now:** `app/routes.tsx` lists every address once, with its aliases, title, navigation item and page. Breadcrumbs, tab
titles, active menu item, permission and licence checks come from that entry. A path matches exactly, and `:id` stands for
a record id.

| Route | Aliases | Title | Kind |
| --- | --- | --- | --- |
| `/` | `/dashboard` | Dashboard | start page |
| `/executive` | – | Executive Summary | start page |
| `/discovery` | – | Discovery & Scans | page |
| `/network` | – | Network Inventory | page |
| `/network/devices/:id` | – | Network device | record page |
| `/assets` | – | IT Asset Inventory | page |
| `/assets/:id` | – | Device | record page |
| `/reconciliation` | – | Asset Reconciliation | page |
| `/non-it` | – | Non-IT Asset Inventory | page |
| `/hardware` | – | Hardware Inventory | page |
| `/hardware/:id` | – | Device | record page |
| `/accessories` | – | IT Accessories | page |
| `/software` | – | Software Inventory | page |
| `/software/devices/:id` | – | Device | record page |
| `/ai-tools` | – | AI Asset Intelligence | page |
| `/ai-tools/devices/:id` | – | Device | record page |
| `/lifecycle` | `/modules/lifecycle` | Asset Lifecycle | page |
| `/lifecycle/labels` | – | Asset labels | record page |
| `/lifecycle/handover` | – | Handover form | record page |
| `/lifecycle/assets/:id` | – | Asset | record page |
| `/modules/licenses` | `/licenses` | Software License Management | page |
| `/modules/licenses/licenses/:id` | – | Licence | record page |
| `/modules/licenses/products/:id` | – | Software product | record page |
| `/modules/webapps` | `/webapps` | SaaS & Application Inventory | page |
| `/modules/webapps/:id` | – | Web app | record page |
| `/cloud` | `/modules/cloud` | Cloud & Infrastructure | page |
| `/cloud/resources/:id` | – | Cloud resource | record page |
| `/experience` | – | Device Experience | page |
| `/agents` | – | Endpoint Agents | page |
| `/modules/patch` | `/patch` | Patch Management | page |
| `/modules/scripts` | `/scripts` | Scripts & Remediation | page |
| `/modules/deploy` | `/deployment` | Software Deployment | page |
| `/vulnerabilities` | `/modules/vuln` | Vulnerability Management | page |
| `/security` | `/modules/config` | Security Configuration | page |
| `/security-pack/privilege` | – | Endpoint Privilege | page |
| `/security-pack/bitlocker` | – | BitLocker & Encryption | page |
| `/security-pack/usb` | – | USB Device Control | page |
| `/remote` | `/modules/remote` | Remote Support | page |
| `/activity` | – | Activity & Events | page |
| `/reports` | `/modules/reports` | Reports & Analytics | page |
| `/reports/new` | – | New report | record page |
| `/reports/:id` | – | Report | record page |
| `/integrations` | `/modules/integrations` | Integrations & Automation | page |
| `/licensing` | – | Licensing | page |
| `/audit` | – | Audit Logs | page |
| `/users` | – | Users, Roles & Groups | page |
| `/backup` | – | Backup & Restore | page |
| `/settings` | – | System Settings | page |
| `/account` | – | My account | page |

**One behaviour change:** an alias such as `/patch` now gets the same permission and licence screen as its page. Before,
the alias opened the page, and the page then showed the errors of the server's refusals. The server refused these requests
before and refuses them now.

**Tests:** all 62 addresses are compared with a frozen copy of the build 185 rules (page and parameters). Further tests
cover unknown addresses, back and forward, reload on a nested address, and signed-out users.

## E. Licence validation

`app/access.test.ts` compares each licence with the frozen build 185 rules, page by page. Every comparison passed. The
table assumes a user with all permissions.

| Licence | Open | Locked | Hidden | Locked pages |
| --- | --- | --- | --- | --- |
| Trial | 34 | 0 | 0 | none |
| Trial on a Standard installation | 24 | 0 | 10 | none |
| Free | 23 | 11 | 0 | Software License Management, SaaS & Application Inventory, Patch Management, Scripts & Remediation, Software Deployment, Vulnerability Management, Security Configuration, Endpoint Privilege, BitLocker & Encryption, USB Device Control, Remote Support |
| Standard | 24 | 10 | 0 | Asset Lifecycle, Software License Management, SaaS & Application Inventory, Cloud & Infrastructure, Patch Management, Scripts & Remediation, Software Deployment, Vulnerability Management, Security Configuration, Remote Support |
| Standard on a Standard installation | 24 | 0 | 10 | none |
| Standard + Remote Support | 25 | 9 | 0 | Asset Lifecycle, Software License Management, SaaS & Application Inventory, Cloud & Infrastructure, Patch Management, Scripts & Remediation, Software Deployment, Vulnerability Management, Security Configuration |
| Standard issued before build 142 | 26 | 8 | 0 | Software License Management, SaaS & Application Inventory, Patch Management, Scripts & Remediation, Software Deployment, Vulnerability Management, Security Configuration, Remote Support |
| Advanced | 33 | 1 | 0 | Remote Support |
| Advanced + Remote Support | 34 | 0 | 0 | none |
| All modules (*) | 34 | 0 | 0 | none |
| Expired | 34 | 0 | 0 | none |

- **Expired:** pages are not locked one by one; the strip at the top explains it and the server refuses the features, as
  before.
- **Hidden:** these are pages of sections that are not installed on the server. They were hidden before as well (open
  decision 1).
- **Own module list:** a licence that includes a section only in part (tested with patch only) shows a lock on the modules
  it leaves out. Before, the menu gave no sign of it. Opening such a page works as before, and the server refuses the data.
- **Mapping:** the tests read `Permissions.cs` and the endpoint files and confirm that sections, modules and the module
  checked for each page match the server source.

Enforcement stays on the server (`RequireModule`, `RequireAuthorization`). These tests cover what the console shows; the
back-end tests cover enforcement.

## F. Theme

| Item | Implementation |
| --- | --- |
| Choices | Light, Dark, System, in the top bar and the account menu |
| Storage | `localStorage`, key `zq.theme`, value `light` or `dark`. System removes the entry. Nothing else is stored for the theme. |
| Precedence | A saved choice wins over the operating system; without one the system decides and changes apply at once |
| No flash | `public/theme-init.js` sets the theme before the first paint. It is a separate file because the CSP forbids inline scripts. |
| Other tabs | Follow the change |
| Printing | Always light |
| Storage blocked | The choice lasts until the page is closed |

The first paint was checked in Chrome for four combinations of choice and system setting: 4 of 4 correct. The choice does
not follow the user to another browser, as decided in the brief.

## G. Search and notifications

| Function | State |
| --- | --- |
| Search for pages, by name, group and former name | Implemented |
| Search for devices, software, cloud resources, web applications | Implemented with the existing list APIs |
| Search for reports | Implemented; the reports API has no search text, so the console filters the list it returns |
| Search for users | Not implemented: there is no page for one user to open. Needs a user page and a search API. |
| One search request with ranking across areas | Backend missing. The console asks up to five APIs for each search. |
| Notifications: list, unread count, mark as read | Implemented with the existing `/system/notifications` API |
| Notification preferences or new notification types | No backend; not shown |
| Help or documentation link | The console has no such page; not shown |

Search asks only areas that the role allows and the licence includes, because the server records a request for an
unlicensed module as a blocked attempt. If an area cannot be searched, the result says so. No example result or
notification exists in the product; the screenshots use example data from the test.

## H. Performance

Both builds were made on the same machine with the same tools.

| | Build 185 | Phase 2 | Change |
| --- | --- | --- | --- |
| Script loaded first | 1,673.1 kB | 280.8 kB | −83 % |
| Compressed (gzip) | 449.2 kB | 89.2 kB | −80 % |
| Stylesheet | 163.0 kB | 176.7 kB | +8 % |
| Compressed (gzip) | 32.6 kB | 34.8 kB | +7 % |
| Further script files | 0 | 67, 1,440 kB together | loaded with their page |
| Size warning of the build (800 kB) | yes | no | |

Largest page scripts: Software License Management 108.6 kB, Patch Management 76.2, Vulnerability Management 72.1, device
page 63.5, lifecycle panel 62.6, Network Inventory 61.0, Discovery 59.0, Software Deployment 57.0.

These are file sizes, not loading times; loading times were not measured. A page opened for the first time now waits for
its script. After an upgrade, a tab that is still open reloads once when a script of the old version is gone.

CI fails when the first script exceeds 400 kB.

## I. File change register

All paths are under `frontend/` unless stated.

| File | Purpose and change | Used by | Impact |
| --- | --- | --- | --- |
| `src/app/App.tsx` | Chain of conditions replaced by the route table; page boundaries | `routes.tsx`, `access.ts` | Every page |
| `src/app/nav.ts` | Nine groups; section, module and keywords for each page; start-page order | Shell, routes, search | Menu |
| `src/app/routes.tsx` (new) | Route table, breadcrumbs, tab titles | `App.tsx`, Shell | Every address |
| `src/app/access.ts` (new) | Open, locked or hidden | App, Shell, search | Menu and locked pages |
| `src/app/lazyPage.ts` (new) | Loads page scripts; reloads once after an upgrade | `routes.tsx` | First opening of a page |
| `src/app/theme.ts`, `public/theme-init.js` (new) | Theme choice; theme before the first paint | `main.tsx`, `index.html` | Appearance |
| `src/app/pageTitle.tsx`, `useMedia.ts` (new) | Record name for breadcrumbs; screen width | Shell, `PageHead` | Shell |
| `src/app/router.tsx` | `Link` passes on `aria-current` | All links | Accessibility |
| `src/components/Shell.tsx` | Rewritten: sidebar, top bar, drawer | App | Every page |
| `src/components/GlobalSearch.tsx`, `Popover.tsx`, `PageBoundary.tsx` (new) | Search, menus, page errors | Shell, App | Top bar |
| `src/components/Modal.tsx` | Focus returns to the opener also with `autoFocus` | All dialogs | Accessibility |
| `src/components/ui.tsx` | `PageHead` reports its title; breadcrumbs moved to the shell | All pages | Page headers |
| `src/components/icons.ts` | Moon icon | Theme menu | None elsewhere |
| `src/styles/shell.css` (new), `components.css`, `tokens.css` | Shell styles; old menu rules removed; one token | `main.tsx` | Shell |
| `src/main.tsx`, `index.html` | Load the shell styles and the theme | | Start |
| `src/features/…` (ActivityPage, AgentsPage, AiToolsPage, LicensesPage, BitLockerPage, PrivilegePage, WebAppsPage) | Page title only | | Title |
| `src/features/placeholder/ModulePage.tsx` | Locked page names the page and the right edition; heading level | App | Locked pages |
| `src/dev/gallery.tsx`, `scripts/screens.mjs` | Adapted to the new shell | CI | Developers only |
| `scripts/shell-check.mjs` (new) | Browser check of the console | CI | Developers only |
| `src/app/*.test.ts(x)`, `src/components/overlays.test.tsx`, `src/test/fixtures/` | Tests and the frozen build 185 rules | CI | Developers only |
| `.github/workflows/ci-quick.yml` | New step for the browser check | CI | Developers only |
| `docs/` (design system, administrator guide, licensing, and six guides with changed page names) | Updated | | Documentation |

No package was added to `package.json`.

## J. Testing report

| Test | Result |
| --- | --- |
| Console unit tests (Vitest) | 227 of 227 passed |
| Server unit and PostgreSQL tests, Linux CI | 712 of 712 passed |
| Server unit and PostgreSQL tests, Windows release | 700 passed, 12 skipped (live SNMP, SSH and AI tests, which pass in the Linux CI) |
| License server tests | 14 of 14 passed |
| Addresses opened in the browser | 62 of 62 |
| Design system check | 0 accessibility violations, 0 pages with horizontal overflow |
| Windows installer acceptance | 111 passed, 0 failed, 10 not run (they need hardware, a domain, a reboot or an older Windows) |
| Windows upgrade suites | 14 of 14 passed |
| Linux agent | 11 of 11 distributions |
| macOS agent | 10 of 10 |
| Microsoft Defender scan of the release | Clean |

CI run 53085440557, release run 53102856213. The CI run passed at the fourth attempt. The first three failed only because the
package servers of Rocky Linux (once) and openSUSE (three times) did not answer. No test was changed to pass.

Not tested:

- Safari and Firefox; the browser checks run in Chrome.
- Screen readers by hand; accessibility was checked with axe-core and keyboard tests.
- Real phones and tablets; the widths were simulated.
- The 62 addresses were opened in the browser with example data, not with a customer database.

## K. Screenshots

Example data from the browser check, with a Standard licence. The dark versions of all menus are in the CI results
(`shell/shots` on the `ci-quick-logs` branch).

**Desktop 1440 px, light: expanded sidebar, breadcrumbs, locked items**

![Desktop 1440 px, light: expanded sidebar, breadcrumbs, locked items](phase2-screenshots/assets-1440-light.png)

**Desktop 1440 px, dark**

![Desktop 1440 px, dark](phase2-screenshots/assets-1440-dark.png)

**Collapsed sidebar**

![Collapsed sidebar](phase2-screenshots/sidebar-collapsed-light.png)

**Search**

![Search](phase2-screenshots/search-light.png)

**Search, dark**

![Search, dark](phase2-screenshots/search-dark.png)

**Notification menu**

![Notification menu](phase2-screenshots/notifications-light.png)

**Profile menu**

![Profile menu](phase2-screenshots/profile-light.png)

**Theme menu**

![Theme menu](phase2-screenshots/theme-menu-light.png)

**A locked page opened**

![A locked page opened](phase2-screenshots/locked-page-light.png)

**Laptop 1024 px**

![Laptop 1024 px](phase2-screenshots/assets-1024-light.png)

**Tablet 820 px**

![Tablet 820 px](phase2-screenshots/assets-820-light.png)

**Mobile 390 px, light**

![Mobile 390 px, light](phase2-screenshots/assets-390-light.png)

**Mobile 390 px, dark**

![Mobile 390 px, dark](phase2-screenshots/assets-390-dark.png)

**Mobile drawer**

![Mobile drawer](phase2-screenshots/mobile-drawer-light.png)

**Mobile search**

![Mobile search](phase2-screenshots/mobile-search-light.png)

## L. Open issues and Phase 3 readiness

**Decisions for the product owner**

1. **Sections that are not installed.** When Setup installed only the Standard sections, the pages of the other sections
   stay hidden, as before. The brief asks for locked modules to stay visible. I read that as "not licensed". If pages that
   are not installed should also appear locked, it is a small change in `access.ts`.
2. **Licence module on three APIs.** The APIs of Endpoint Agents, Hardware Inventory and Software Inventory check the
   permission but not a licence module. Every edition includes these pages today, so nothing is open that should be
   closed. It matters only if an edition without Discovery & Inventory is planned. Not changed: back-end scope.
3. **Search API.** One search request on the server, including users, would replace up to five requests. It needs
   back-end work.

**Known limits**

- Filter lists above the tables are narrow at 1440 px and below and cut their text. The page layout is unchanged; it
  belongs to Phase 5.
- Old shell rules remain unused in `zentriq.css` and `modern.css`; removal is planned for Phase 5.

**Readiness for Phase 3:** dashboards can use the route table, page loading, theme and design tokens as they are. No
dashboard, Grafana or monitoring work has started.

## Acceptance criteria

| No. | Criterion | Result |
| --- | --- | --- |
| 1 | The new application shell works | Yes |
| 2 | All nine navigation sections are implemented | Yes |
| 3 | All 34 pages remain accessible | Yes, tested |
| 4 | Every route and alias is preserved | Yes: 49 routes and 13 aliases, compared with build 185 |
| 5 | Licence mapping for each navigation item | Yes, tested for eleven kinds of licence |
| 6 | Locked modules stay visible with an upgrade note | Yes for modules the licence leaves out. Sections that Setup did not install stay hidden, as before (section L, decision 1) |
| 7 | Server-side licence enforcement unchanged | Yes: no server file changed |
| 8 | Permission enforcement unchanged | Yes, tested for every permission |
| 9 | Theme selection works and persists | Yes |
| 10 | Breadcrumbs reflect the routes | Yes |
| 11 | Profile and logout reuse the existing mechanisms | Yes |
| 12 | No fabricated search results | Yes |
| 13 | No fabricated notifications | Yes |
| 14 | Responsive shell | Yes, at 1440, 1024, 820 and 390 px. Real devices were not tested |
| 15 | Keyboard and accessibility checks | Yes: axe-core and keyboard tests. Screen readers were not tested by hand |
| 16 | Code splitting by route | Yes: 281 kB instead of 1,673 kB loaded first |
| 17 | Existing frontend tests pass | Yes |
| 18 | Existing backend tests pass | Yes |
| 19 | Existing Windows acceptance tests pass | Yes: 111 passed, 0 failed, 10 not run |
| 20 | No business functionality removed or weakened | Yes, as far as tests and review show |
