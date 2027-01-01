# Phase 3 implementation report: business intelligence and dashboards

Zentriq web console modernization. Branch `dev/phase3-dashboards`, based on `4dc40da` (build 186). This is an internal
document: it is not part of the installer or the customer documentation package.

Status: **complete and green in CI; the Windows release (build 187) is running. Phase 4 not started.**

## A. Executive summary

The console has four new dashboards in the Overview group: **Executive**, **IT Operations**, **Security & Compliance** and
**Asset Intelligence**. They read the existing module APIs and nothing else.

- **No back-end change.** No API, database, permission, licence, sign-in, service or installer file was changed.
- **The figures are checked.** On a real Zentriq server with 420 test devices, 138 displayed figures were compared with
  an independent count, from the module's own list or from SQL. All match.
- **Limits hold.** A user limited to one location sees only the devices of that location; the database enforces it. No
  dashboard asks an API that the role or the licence does not include.
- **No invented values.** "No data" means that there is nothing to measure, "Not available" means that the server did not
  answer, and 0 means zero.
- **The existing Dashboard and the Executive Summary stay as they are,** and the start page does not change.

Nine metrics of the brief cannot be shown with today's APIs or data (section B). Seven back-end proposals wait for a decision.

The data in the screenshots and checks is invented. The dashboards have not been opened on a customer's database.

## B. Phase 3A audit

The full audit is [phase3a-dashboard-data-audit.md](phase3a-dashboard-data-audit.md): API and database mapping,
availability and calculation of each metric. Of 95 metrics, 86 can be shown with the existing APIs (77 directly, 9 derived
from one or more answers).

**Not shown, and why**

| Metric | Reason | Class |
| --- | --- | --- |
| Devices requiring security attention | The lists overlap, so the counts cannot be added | REQUIRES API |
| Asset growth, longer periods | The API returns 30 days; deleted or merged devices leave no trace | REQUIRES API |
| Discovery coverage | The size of the network to cover is not recorded anywhere | REQUIRES DATA |
| Privilege risk score | No approved definition; the brief excludes it | NOT APPLICABLE |
| Devices with USB control on and off | The API returns policies, not the number of devices each one covers | REQUIRES API |
| Matched and unmatched records | The resolver matches at intake and stores no count of matches | REQUIRES API |
| Software inventory trend | Only changes are kept, not the number of titles per day | REQUIRES DATA |
| Duplicate software records | No rule decides which names are the same product | REQUIRES DATA |
| SaaS owners | The owner is stored per application; no summary | REQUIRES API |

**Back-end proposals (not implemented, approval needed)**

| No. | Proposal | Gives |
| --- | --- | --- |
| 1 | Department, location, category and operating system as optional parameters of `/dashboard/overview` | Filters for all asset figures |
| 2 | New `/dashboard/attention`: different devices with a problem, by reason | Devices requiring security attention |
| 3 | Number of devices for each USB policy | USB control on and off |
| 4 | Daily asset totals in the existing table `kpi_snapshots` | Growth over months and years |
| 5 | Correct "Other" in the device list for departments and locations (existing error) | A link for Other |
| 6 | Owner summary in `/webapps/summary` | SaaS owners |
| 7 | Counter of automatic matches in reconciliation (needs a schema change) | Matched records |

## C. Screenshots

Full pages with invented data, from the browser check. More widths are in the CI results (`dashboards/shots` on the
`ci-quick-logs` branch).

**Executive Dashboard, light, 1440 px**

![Executive Dashboard, light, 1440 px](phase3-screenshots/executive-light.png)

**Executive Dashboard, dark, 1440 px**

![Executive Dashboard, dark, 1440 px](phase3-screenshots/executive-dark.png)

**Executive Dashboard, phone, 390 px**

![Executive Dashboard, phone, 390 px](phase3-screenshots/executive-mobile.png)

**IT Operations Dashboard, light, 1440 px**

![IT Operations Dashboard, light, 1440 px](phase3-screenshots/operations-light.png)

**IT Operations Dashboard, dark, 1440 px**

![IT Operations Dashboard, dark, 1440 px](phase3-screenshots/operations-dark.png)

**IT Operations Dashboard, phone, 390 px**

![IT Operations Dashboard, phone, 390 px](phase3-screenshots/operations-mobile.png)

**Security & Compliance Dashboard, light, 1440 px**

![Security & Compliance Dashboard, light, 1440 px](phase3-screenshots/security-light.png)

**Security & Compliance Dashboard, dark, 1440 px**

![Security & Compliance Dashboard, dark, 1440 px](phase3-screenshots/security-dark.png)

**Security & Compliance Dashboard, phone, 390 px**

![Security & Compliance Dashboard, phone, 390 px](phase3-screenshots/security-mobile.png)

**Asset Intelligence Dashboard, light, 1440 px**

![Asset Intelligence Dashboard, light, 1440 px](phase3-screenshots/assets-light.png)

**Asset Intelligence Dashboard, dark, 1440 px**

![Asset Intelligence Dashboard, dark, 1440 px](phase3-screenshots/assets-dark.png)

**Asset Intelligence Dashboard, phone, 390 px**

![Asset Intelligence Dashboard, phone, 390 px](phase3-screenshots/assets-mobile.png)

**One API fails: only its cards say so**

![One API fails](phase3-screenshots/one-api-fails.png)

## D. KPI documentation

**Refresh, for all KPIs:** when the page opens, with the Refresh button, and every 5 minutes while the browser tab is
visible. A hidden tab asks nothing. Agents check in every few minutes and inventories arrive over hours, so a shorter
interval would add load without new figures. `/dashboard/overview` alone runs about 50 database queries.

**Permission:** the one of the page behind the figure. The dashboards themselves need `dashboard.view` and at least one of
their areas. **Licence module:** the module that the API checks; "permission only" means that the API checks no module.

**Three rules that apply to many KPIs**

- *Online* means inside the agent's contact window. *Offline 7+ days* means no check-in for 7 days. The cards say which.
- A *finding* is one vulnerability on one device; cards that count devices say so.
- Changes over 30 days come from stored daily values. Without a stored value, no change is shown.

### Executive Dashboard

| KPI | Definition | Source | Calculation | Permission | Licence module | Drill-down |
| --- | --- | --- | --- | --- | --- | --- |
| **Total IT assets** | Devices with status active | `/dashboard/overview` | kpi.assets | assets.view | dashboards | /assets |
| **Managed assets** | Active devices with an active agent registration | `/dashboard/overview` | kpi.withAgent | assets.view | dashboards | /assets?agent=with |
| **Unmanaged assets** | Active devices without an agent (agentless or discovered only) | `/dashboard/overview` | kpi.assets − kpi.withAgent | assets.view | dashboards | /assets?agent=without |
| **Retired assets** | Devices with status retired | `/dashboard/overview` | kpi.retired | assets.view | dashboards | /assets?status=retired |
| **Hardware inventory coverage** | Active devices whose last inventory succeeded | `/dashboard/overview` | kpi.inventoried ÷ kpi.assets | assets.view | dashboards | /assets?inventory=success |
| **Software titles** | Different application names on active devices | `/dashboard/overview` | kpi.softwareTitles; kpi.softwareInstalls | assets.view | dashboards | /software |
| **Enrolled agents** | Active agent registrations | `/dashboard/overview` | kpi.agents | assets.view | dashboards | /agents |
| **Online endpoints** | Agents inside their online window (online_until is later than now; set by the server at each contact) | `/dashboard/overview` | agentHealth.online | assets.view | dashboards | /assets?facet=health&value=online |
| **Not seen recently** | Agent not online, last check-in within 7 days | `/dashboard/overview` | agentHealth.stale | assets.view | dashboards | /assets?facet=health&value=stale |
| **Offline endpoints** | Agent not online and no check-in for 7 days or more | `/dashboard/overview` | agentHealth.offline | assets.view | dashboards | /assets?facet=health&value=offline |
| **Never checked in** | Agent registered without any check-in | `/dashboard/overview` | agentHealth.never | assets.view | dashboards | /assets?facet=health&value=never |
| **Devices offline 7, 15, 30, 60, 90 days** | No agent check-in, scan or inventory for that long (cumulative) | `/dashboard/overview` | offline[] | assets.view | dashboards | /assets?offlineDays=N |
| **Unhealthy agents** | Agents in contact whose inventory does not arrive, whose certificate is about to end, or whose clock is wrong | `/agents/summary` | unhealthy | assets.view | permission only | /agents |
| **Critical and high vulnerabilities** | Open or in-progress findings of that severity on active devices (a finding is one CVE on one device) | `/vulnerabilities/overview` | kpi.critical, kpi.high | vuln.view | vulnerability | /vulnerabilities?tab=findings&severity=… |
| **Devices with vulnerabilities** | Different active devices with at least one open finding | `/vulnerabilities/overview` | kpi.affectedAssets | vuln.view | vulnerability | /vulnerabilities |
| **Security score** | Average score against the default baseline | `/executive` | kpis.security_score | security.view | configuration | /security |
| **Encryption coverage** | Windows devices with inventory that report disk encryption on; unknown is shown separately | `/dashboard/overview` | posture “Disk encryption”: yes ÷ (yes + no + unknown), as on the Dashboard | assets.view | dashboards | /assets?facet=encryption&value=yes |
| **Patch compliance** | Scanned devices that miss no critical or security update | `/executive` | kpis.patch_compliance (empty when nothing was scanned) | patch.view | patch | /modules/patch?tab=devices |
| **Devices needing urgent updates** | Devices that miss a critical or security update | `/patches/summary` | urgentDevices | patch.view | patch | /modules/patch?tab=devices |
| **Missing updates** | Different updates missing or failed on at least one device | `/patches/summary` | missingPatches | patch.view | patch | /modules/patch?tab=updates |
| **Failed update installations** | Device and update pairs in state failed | `/patches/summary` | failed | patch.view | patch | /modules/patch?tab=deployments |
| **Licensed products covered** | Products that need a licence and have enough, of those that can be measured | `/executive` | kpis.license_compliance | licenses.view | licenses | /modules/licenses?tab=products |
| **Licences ending soon** | Active licences that end within the configured days | `/sam/summary` | detail.expiring30 | licenses.view | licenses | /modules/licenses?tab=licenses&filter=expiring |
| **Products short of licences or unlicensed** | Use above entitlement, or in use without any licence | `/sam/summary` | shortfall + unlicensed | licenses.view | licenses | /modules/licenses?tab=products&status=issues |
| **Assets by category, operating system, department, location** | Active devices per value | `/dashboard/overview` | byCategory, byOs, byDepartment, byLocation | assets.view | dashboards | /assets?facet=… |
| **Lifecycle stages** | IT assets per lifecycle stage | `/lifecycle/summary` | stages | lifecycle.view | lifecycle | /lifecycle?tab=assets&stage=… |
| **Asset growth, 30 days** | Active devices per day, rebuilt from the recorded first-seen and retirement dates | `/dashboard/overview` | trend | assets.view | dashboards | – |
| **Recent activity** | New devices, inventory changes, console actions and scans, newest first | `/reconciliation/lists/new, /inventory/changes, /activity, /discovery/scans` | Merged by time | assets.view, activity.view | inventory, discovery | the record |
| **Administrative activity** | Audit entries | `/audit` | Newest entries | audit.view | none | /audit |

### IT Operations Dashboard

| KPI | Definition | Source | Calculation | Permission | Licence module | Drill-down |
| --- | --- | --- | --- | --- | --- | --- |
| **Agents registered, online, not online, unhealthy** | Agent Management definitions (unhealthy: inventory does not arrive or the certificate lapses) | `/agents/summary` | registered, online, offline, unhealthy | assets.view | permission only | /agents |
| **Agent versions** | Active agents per version; the newest version on the server is marked | `/agents/summary` | versions[] | assets.view | permission only | /agents |
| **Outdated agents** | Active agents with an older version than the server offers | `/agents/summary` | outdated | assets.view | permission only | /agents |
| **How assets are inventoried** | Agent, agentless, or discovered only | `/dashboard/overview` | coverage | assets.view | dashboards | /assets?facet=coverage&value=… |
| **Inventory synchronisation** | Synced, due, stale, failed, queued or never, by the agent’s own inventory interval | `/agents/summary` | sync | assets.view | permission only | /agents |
| **Device types, manufacturers, processors, cores, memory, disk size, free space** | Active devices with hardware inventory, per value | `/dashboard/overview` | byType, byManufacturer, cpu, cores, ram, disk, free | assets.view | dashboards | /assets?facet=… |
| **Devices without hardware information** | Active devices whose inventory has not succeeded | `/dashboard/overview` | kpi.assets − kpi.inventoried | assets.view | dashboards | /assets?inventory=missing |
| **Devices with less than 10 % free space** | Any volume below 10 % | `/dashboard/overview` | kpi.lowDisk | assets.view | dashboards | /assets?facet=free&value=… |
| **Hardware refresh due** | Past the refresh age, or the operating system is out of support | `/lifecycle/summary` | refreshDue | lifecycle.view | lifecycle | /lifecycle?tab=refresh |
| **Most installed software** | Titles by number of devices | `/inventory/software` | installs | assets.view | permission only | /software?q=… |
| **Software changes** | Applications installed, removed and updated in the period | `/inventory/changes/summary` | kpi; trend per day | assets.view | permission only | /software?tab=changes |
| **Recently installed software** | Latest installations found between two inventories | `/inventory/changes` | kind=software, change=installed | assets.view | permission only | /software?q=… |
| **Software deployments** | Open deployments; failed in the last 7 days; result per job | `/deployment/summary, /deployment/jobs` | deploymentsOpen, deploymentsFailed7d; jobs | deploy.view | deployment | /modules/deploy?tab=deployments |
| **Discovery runs** | Scans of the last 30 days | `/dashboard/overview, /discovery/scans` | kpi.scans30; status of the latest 100 scans in the period | assets.view | discovery | /discovery |
| **Successful and failed runs, last successful scan** | Scan status completed, completed with errors, or failed | `/discovery/scans` | Counted from the latest 100 scans; marked when there are more | assets.view | discovery | /discovery |
| **Scan results per address** | Inventoried, credential rejected, ports blocked …, 30 days | `/dashboard/overview` | scanResults | assets.view | dashboards | /discovery |
| **New devices** | First seen in the period | `/reconciliation/summary` | counts.new (days) | assets.view | inventory | /reconciliation?list=new |
| **Script runs** | Succeeded and failed in 7 days | `/scripts/summary` | succeeded7d, failed7d | scripts.view | patch | /modules/scripts?tab=runs |
| **Device experience** | Average score; good, fair and poor devices | `/experience/summary` | score, good, fair, poor | assets.view | inventory | /experience?rating=… |

### Security & Compliance Dashboard

| KPI | Definition | Source | Calculation | Permission | Licence module | Drill-down |
| --- | --- | --- | --- | --- | --- | --- |
| **Open findings by severity** | Open or in progress, on active devices | `/vulnerabilities/overview` | bySeverity; kpi.open | vuln.view | vulnerability | /vulnerabilities?tab=findings&severity=… |
| **Known exploited** | Open findings listed by CISA KEV or marked exploited by Microsoft | `/vulnerabilities/overview` | kpi.exploited | vuln.view | vulnerability | /vulnerabilities?tab=findings&kev=true |
| **Overdue findings** | Open findings past their due date | `/vulnerabilities/overview` | kpi.overdue | vuln.view | vulnerability | /vulnerabilities?tab=findings&overdue=true |
| **Resolved findings** | Fixed in the last 30 days, also on devices retired since | `/vulnerabilities/overview` | kpi.fixed30 | vuln.view | vulnerability | /vulnerabilities?tab=findings&status=fixed |
| **Findings over time** | Opened, fixed and open findings per day | `/vulnerabilities/overview` | trend | vuln.view | vulnerability | – |
| **Age of open findings** | Time since first seen | `/vulnerabilities/overview` | aging | vuln.view | vulnerability | /vulnerabilities?tab=findings&sort=age |
| **Fixed on time** | Share of the findings fixed in 90 days before their due date | `/executive` | kpis.vuln_sla (empty when nothing was fixed) | vuln.view | vulnerability | /vulnerabilities |
| **Compliant devices** | Assessed devices that fail no high-severity check of the default baseline | `/security/overview` | kpi.compliant | security.view | configuration | /security?tab=devices |
| **Non-compliant devices** | Assessed devices that fail at least one high-severity check | `/security/overview` | kpi.devices − kpi.notAssessed − kpi.compliant | security.view | configuration | /security?tab=devices |
| **Not assessed** | Devices in the baseline without a score | `/security/overview` | kpi.notAssessed | security.view | configuration | /security?tab=devices |
| **Score bands, most failed checks** | Devices per score band; checks by failing devices | `/security/overview` | distribution, topFailing | security.view | configuration | /security?tab=checks&rule=… |
| **System drives protected by BitLocker** | Protected, encrypting, not protected, of the devices that report | `/security-pack/bitlocker` | protected, encrypting, unprotected | bitlocker.view | securitypack | /security-pack/bitlocker |
| **BitLocker not reported** | Devices with a capable agent that have not reported a system drive | `/security-pack/bitlocker` | devices − reporting | bitlocker.view | securitypack | /security-pack/bitlocker |
| **Protected drives without a stored recovery key** | Protection on, no current key in Zentriq | `/security-pack/bitlocker` | withoutKey | bitlocker.view | securitypack | /security-pack/bitlocker |
| **Windows security controls** | Encryption, firewall, Secure Boot, TPM, antivirus: on, off, unknown | `/dashboard/overview` | posture | assets.view | dashboards | /assets?facet=… |
| **Endpoint privilege** | Administrators to remove, pending requests, active grants, elevations in 7 days | `/security-pack/privilege` | toRemove, pending, grants, elevations | privilege.view | securitypack | /security-pack/privilege?tab=… |
| **USB policy** | Mode for all devices and number of group policies | `/security-pack/usb` | policies | devicecontrol.view | securitypack | /security-pack/usb?tab=policy |
| **USB devices, blocked attempts, allowed devices** | Seen in 30 days; blocked in 7 days; exceptions | `/security-pack/usb` | usbDevices, blocked, allowed | devicecontrol.view | securitypack | /security-pack/usb |
| **Patch compliance and urgent updates** | As on the Executive Dashboard | `/executive, /patches/summary` | as above | patch.view | patch | /modules/patch |

### Asset Intelligence Dashboard

| KPI | Definition | Source | Calculation | Permission | Licence module | Drill-down |
| --- | --- | --- | --- | --- | --- | --- |
| **IT assets by class and stage, book value** | Lifecycle view: every IT asset that is not disposed | `/lifecycle/summary` | byClass, stages, bookValue, withCost | lifecycle.view | lifecycle | /lifecycle?tab=assets&stage=… |
| **Ownership** | Laptops, desktops and mobiles in use without an assigned person | `/lifecycle/summary` | unassigned | lifecycle.view | lifecycle | /lifecycle?tab=assets |
| **Warranty** | Ended, within 30 days, 31–90 days, later, unknown, for assets in use or in stock | `/lifecycle/warranty/expiry` | expired, d30, d90, d365, later, unknown | lifecycle.view | lifecycle | /lifecycle?tab=assets&warranty=… |
| **Departments and locations** | Active devices per department and location | `/dashboard/overview` | byDepartment, byLocation | assets.view | dashboards | /assets?facet=… |
| **Records to review** | Possible duplicates and identity conflicts that wait for a decision | `/reconciliation/summary` | counts.duplicates | assets.view | inventory | /reconciliation |
| **Unidentified devices** | Unknown type, or no name, inventory or identifier | `/reconciliation/summary` | counts.unknown | assets.view | inventory | /reconciliation?list=unknown |
| **Stale records** | Not seen, or no inventory, for 14 days | `/reconciliation/summary` | counts.stale | assets.view | inventory | /reconciliation?list=stale |
| **Record quality** | Identification, completeness and freshness: high, medium, low | `/reconciliation/summary` | scores | assets.view | inventory | /reconciliation |
| **Applications, categories** | Titles and devices per software category | `/inventory/software/categories` | products, devices | assets.view | permission only | /software |
| **Software list with filters** | Titles, devices and versions, filtered by department, location and platform | `/inventory/software` | installs, versions, total | assets.view | permission only | /software?q=… |
| **Publishers** | Titles and installations per publisher | `/reports/run (software titles)` | Group by publisher, in the existing report engine | reports.view, assets.view | reports | /reports/new?dataset=software_titles |
| **Licence position** | Products: covered, over-licensed, short, unlicensed, not measured | `/sam/summary` | compliant, overLicensed, shortfall, unlicensed, notMeasured | licenses.view | licenses | /modules/licenses?tab=products&status=… |
| **Licences owned, used, unused** | Per product with a limited and measured entitlement | `/sam/products` | entitled, consumed, unused | licenses.view | licenses | /modules/licenses/products/… |
| **Licence utilisation** | Used ÷ owned, per product. No total, because products count devices, users or cores | `/sam/products` | consumed ÷ entitled | licenses.view | licenses | /modules/licenses/products/… |
| **Microsoft 365 licences** | Assigned and available | `/sam/summary` | cloudAssigned, cloudAvailable | licenses.view | licenses | /modules/licenses?tab=cloud |
| **SaaS applications** | In the catalogue, in use in 30 days, unsanctioned in use, to review | `/webapps/summary` | apps, inUse30d, unsanctionedInUse, byStatus | webapps.view | webapps | /modules/webapps?tab=apps |
| **SaaS accounts** | Accounts; of people who left; inactive | `/webapps/summary` | accounts, orphaned, inactive | webapps.view | webapps | /modules/webapps?tab=accounts&filter=… |
| **SaaS usage** | Users and devices per application in 30 days, when web discovery is on | `/webapps/summary` | top; discovery | webapps.view | webapps | /modules/webapps/… |
| **AI applications** | Detected AI applications and devices that have them | `/ai/summary` | applications, endpoints, running | assets.view | inventory | /ai-tools |

## E. API change register

**None.** No endpoint was added, changed or removed.

## F. Database change register

**None.** No migration, table, column, index or policy was added or changed.

## G. Security validation

| Area | Result | Checked by |
| --- | --- | --- |
| Authentication | Unchanged. The dashboards use the signed-in session and the existing API client. | Unit tests, real server |
| Authorization | Five roles on a real server: every dashboard, no refused request (403) and no request outside the role | `dashboard-check.mjs` |
| Licence | Standard, Free and Advanced: no request to a module that the licence leaves out. Expired: no request at all. The areas left out are named, as in the menu. | Unit tests |
| Audit log | No blocked licence attempt was caused by the dashboards | `dashboard-check.mjs`, SQL |
| Tenant isolation | Zentriq has no tenants: one installation serves one organisation. The boundary is the data scope of a role. | Audit, section 3 |
| Row-level security | The administrator sees 409 devices. The limited user sees 97, the same number that SQL counts for that location. | `dashboard-check.mjs`, SQL |
| Restricted cards | Cards without permission are not drawn and their API is not asked. A dashboard without any permitted area shows "No access", also by address. | Unit tests, real server |
| Errors | Details of a server error are not shown | Unit tests, real server |
| Browser storage | The dashboards store nothing in the browser | Code review |
| Content security policy | No violation on any dashboard | `dashboard-check.mjs` |

Licences, the SaaS catalogue and scans are not limited by device in the existing APIs. A limited user sees the same
figures there as on the module pages.

## H. Performance

Measured with Chrome on the development machine, which also ran the server and the database (420 devices; median of 5).
Customer servers will differ, and a larger database was not measured.

| Page | API requests | Sent twice | First figures (ms) | All figures (ms) | Last answer drawn in (ms) | Slowest API |
|---|---|---|---|---|---|---|
| Dashboard (existing, for comparison) | 11 | 1 | 607 | 607 | 39 | /sam/highlights, 428 ms |
| executive | 13 | 0 | 519 | 886 | 11 | /executive, 446 ms |
| operations | 14 | 0 | 492 | 564 | 15 | /dashboard/overview, 156 ms |
| security | 8 | 0 | 462 | 738 | 9 | /executive, 363 ms |
| assets | 15 | 0 | 507 | 996 | 7 | /executive, 564 ms |

- "First" and "all figures" count from opening the address to the figure on the screen, scripts included.
- "Last answer drawn in" is the time from the last API answer to the finished chart or figure.
- No dashboard asks the same address twice. Cards appear as their answer arrives.
- The slowest answer on three dashboards is `/executive`, which calculates its figures on request.

| Script | Before (build 186) | After |
| --- | --- | --- |
| Loaded first, script | 280.8 kB (89.2 kB compressed) | 285.7 kB (90.5 kB compressed) |
| Loaded first, styles | 176.7 kB | 176.7 kB |
| The four dashboards, each loaded when opened | – | 9.5 to 16.0 kB (3.5 to 5.1 kB compressed) |

The first script grew by 4.9 kB for the navigation, the routes and the page list.

## I. File change register

| Path | Purpose | Change | Depends on | Impact |
| --- | --- | --- | --- | --- |
| `frontend/src/features/dashboards/sources.ts` | The list of APIs | New. Each API with the pages whose permission and licence apply | `api/client`, `app/access`, `app/nav` | Dashboards only |
| `…/dashboards/store.tsx` | Loading | New. One request for each API, refresh, last good figures kept after an error | `app/useApi`, `app/auth` | Dashboards only |
| `…/dashboards/parts.tsx` | Building blocks | New. Page frame, KPI card, chart card, states, areas left out | `components/ds`, `components/charts` | Dashboards only |
| `…/dashboards/shared.tsx`, `ActivityFeed.tsx` | Cards used by several dashboards | New | parts, store | Dashboards only |
| `…/dashboards/ExecutiveDashboardPage.tsx`, `OperationsDashboardPage.tsx`, `SecurityDashboardPage.tsx`, `AssetDashboardPage.tsx` | The four dashboards | New | the files above | Dashboards only |
| `…/dashboards/DashboardsStart.tsx` | `/dashboards` | New. Opens the first dashboard the role allows | parts | New address |
| `…/dashboards/dashboards.css` | Styles | New. Design tokens only, all rules below `.zqd` | `tokens.css` | Dashboards only |
| `frontend/src/app/nav.ts` | Menu | Four entries in Overview; optional list "one of these permissions" | – | Menu: 38 pages instead of 34 |
| `frontend/src/app/access.ts`, `App.tsx` | Access | Understand that list | `nav.ts` | Same result for the 34 earlier pages (tested) |
| `frontend/src/app/routes.tsx` | Addresses | Five new addresses | the new pages | The 62 earlier addresses are unchanged (tested) |
| `frontend/src/components/charts.tsx` | Control bars | Names for screen readers on each part of a bar | – | Also on the existing Dashboard; no visual change |
| `frontend/src/styles/modern.css` | Assistant button | Uses the primary button colour; the contrast in the dark theme was too low | `tokens.css` | Assistant button on every page |
| `frontend/src/app/*.test.ts(x)` | Tests | The 34 earlier pages stay fixed; the four dashboards are added | – | Tests |
| `frontend/src/features/dashboards/dashboards.test.tsx` | Tests | New, 20 tests | – | Tests |
| `frontend/scripts/dashboard-check.mjs` | Check on a real server | New | Playwright, axe-core | CI |
| `tests/dashboards/server.py`, `seed.sql` | Real API with an invented organisation | New | PostgreSQL | CI; not in the installer |
| `.github/workflows/ci-quick.yml` | CI | Runs the check on every change | the files above | CI |
| `docs/administrator-guide.md`, `docs/design-system.md` | Documentation | Sections about the dashboards | – | Documentation |

## J. Testing

| Test | Result |
| --- | --- |
| Figures on the dashboards against an independent count | 138 of 138 match |
| Roles on a real server | 5 of 5 |
| Different links opened | 71 of 71 without an error |
| List behind a card has the number on the card | 7 of 7 cards tested |
| Widths 1440, 1024, 820, 390, light and dark | 32 of 32 without horizontal overflow |
| Accessibility on these 32 pages (axe-core, WCAG 2.2 AA) | 0 violations |
| One API fails, then works again | Passed |
| Unit tests of the console | 248 of 248 (20 new for the dashboards) |
| The same dashboard check in CI, against the API built from source on PostgreSQL 17 | Passed |
| Server unit and PostgreSQL tests (Linux CI) | 712 of 712 |
| License server tests | 14 of 14 |
| Addresses opened in the browser | 67 of 67 (62 earlier and 5 new) |
| Design system check | 0 accessibility violations, 0 changed screenshots |
| Linux agent, application control, macOS agent in CI | 11 of 11, 5 of 5, passed |
| Windows release: installer acceptance, upgrades, Defender | Running; added when finished |

CI run 53117941094. The run before it (53113830386) passed every console and server check and failed only because openSUSE's
package server did not answer. No test was changed to pass.

The single results are in [phase3-dashboard-checks.md](phase3-dashboard-checks.md).

**Errors found and corrected during the work**

- Offline devices: 20 on one card and 19 on another, because one API also counts agents of retired devices. The card now
  shows unhealthy agents instead.
- Outdated agents showed 0 when the server had no agent package to compare with. It now says "No data".
- Percentages opened the devices that were missing instead of the devices counted.
- Three accessibility errors: control bars without names, tables that the keyboard could not scroll, a skipped heading level.

**Not tested**

- A customer's database, and more than 420 devices.
- Safari, Firefox, real phones and screen readers by hand.
- Microsoft 365 licences, Intune and other connections: the test organisation has none.

## K. Known issues

1. **Some lists are wider than the figure.** Risk accepted and fixed findings also count devices retired since, and the
   lists for warranty unknown, SaaS accounts and unapproved applications contain more than the figure. This comes from
   the existing APIs; the cards say so. Fixing it is a back-end change.
2. **Agents, patch devices and compliant devices** open the full list, because these pages have no filter in their address.
3. **"Other"** in departments and locations has no link (proposal 5).
4. **Asset filters for a whole dashboard** need proposal 1. Filters exist where the API has them: the period on IT
   Operations, and department, location and platform for the software list.
5. **Two executive pages.** The Executive Summary keeps goals, 12-month trends and the monthly e-mail; the Executive
   Dashboard shows the current state. Merging them is a product decision.
6. **Scan results** count the latest 100 scans. With more in the period, the card says "at least".
7. The open points of Phase 2 (pages not installed, licence check on three APIs, search API) are unchanged.

**Decisions for the product owner**

1. Which of the seven back-end proposals should be built?
2. Should the console start with one of the new dashboards? Today it starts with the existing Dashboard.
3. Should the Executive Summary and the Executive Dashboard stay separate?

## L. Phase 4 readiness

Nothing for Phase 4 was started: no Grafana, no Prometheus, no monitoring permission, no Windows service.

- **Available for a later integration:** the KPI definitions in section D, one list of data sources with their permission
  and licence (`sources.ts`), and daily values of the executive figures in `kpi_snapshots`.
- **Missing for time series:** Zentriq stores inventories and events, not continuous measurements. There is no history of
  processor, memory or availability.
- **To decide first:** how an outside tool gets data without passing the roles, the data scope and the licence. Direct
  access to the database would bypass them.

## Acceptance criteria

| No. | Criterion | Result |
| --- | --- | --- |
| 1 | Four dashboards, or unsupported parts documented | Yes; the nine metrics that are not possible are in section B |
| 2 | Business metrics use real data | Yes: only existing APIs |
| 3 | KPI definitions documented | Yes, section D and the (i) on each card |
| 4 | Widgets respect permissions | Yes, tested with five users |
| 5 | Licence restrictions preserved | Yes, tested with four kinds of licence |
| 6 | Tenant isolation preserved | Yes. Zentriq has no tenants; its boundary, the data scope, was tested against the database |
| 7 | No fabricated production information | Yes. Invented data exists only in the test folder, which is not in the installer |
| 8 | Existing modules and routes work | Yes, 62 of 62 earlier addresses |
| 9 | Loading, empty, error and unavailable states | Yes, tested |
| 10 | Drill-down works where supported | Yes, 71 of 71 links; limits are in section K |
| 11 | Light and dark themes | Yes |
| 12 | Mobile views usable and read-only | Yes, at 390 px; real phones were not tested |
| 13 | Existing frontend tests pass | Yes. Four tests that fix the menu and address list were extended by the new pages; the 34 earlier pages stay fixed in them |
| 14 | New dashboard tests pass | Yes |
| 15 | Existing backend tests green | Yes, 712 of 712 |
| 16 | Performance measured | Yes, section H; not with a large database |
| 17 | No unapproved database or API change | Yes: no file in `backend`, `database`, `agent`, `licensing` or `installer` changed |
| 18 | Complete report generated | Yes |
