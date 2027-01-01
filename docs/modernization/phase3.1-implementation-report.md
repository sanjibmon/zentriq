# Phase 3.1 implementation report: dashboard enhancements

Zentriq web console modernization. Branch `dev/phase3.1-enhancements`, created from `e65940d` (Phase 3, build 187). Internal document, not part of the installer.

Status: **implemented and tested, release pending. Phase 4 has not been started.**

## 1. Executive summary

| Enhancement | Result |
| --- | --- |
| 1. Filters | Department, location, category and operating system on all four dashboards, also together. Lists opened from a dashboard show the same devices |
| 2. Devices with security problems | Counts each device once, with nine reasons. Every number opens its devices |
| 3. USB policy coverage | Enabled, switched off, not configured. Enforcement is a separate figure, based only on what devices reported |
| 4. "Other" | The department *Other* and the sum of the small departments are now two bars with two correct lists. No asset was changed |
| 5. SaaS by owner | Applications for each owner and without an owner. They add up to the SaaS inventory |
| Start page | Executive Dashboard, then the next permitted dashboard, then the existing Dashboard |
| Two executive pages | Goals, changes and trends only on the Executive Summary |
| Daily snapshots | Design only, [waiting for your approval](phase3.1-snapshot-database-design.md) |
| Automatic matches | Deferred, [recommendation](phase3.1-reconciliation-matches-recommendation.md) |

- **No change to the database, sign-in, permissions, licences, agents, services or installer.**
- **Two slow queries were found and corrected** during the test with 20,580 devices: the executive figures went from 10.3 s to 0.6 s, the agent summary from 7.4 s to 0.08 s.
- The data in the tests and screenshots is invented. The dashboards have not been opened on a customer's database.

## 2. Implementation details

**Filter.** One class limits `assets` and every table with an `asset_id` in a query, the same rule as the data scope of PostgreSQL. Without a filter the SQL is not touched. It can
only narrow: the data scope still applies. The filter is in the address of the page. Cards that are not about devices say *Not filtered*: licences, SaaS, scans, deployment jobs,
audit log. Filtering needs `assets.view`.

**Devices with security problems.** One query gives every device its reasons. The total counts devices, not reasons. Only areas that the role and the licence allow are counted, and the card
names what was left out.

**USB.** The policy of a device is that of its device group (the strictest wins), or the one for all devices. *Proven* needs a USB event that the device reported after the policy last changed.
Having fetched a policy is not counted as enforcement.

**"Other".** The fault was in the query, not in the data: chart and list cut the small departments at different places, and a department with the name *Other* was added to the rest. Devices with an unknown system
are also shown as *Other*; the list behind that bar was empty and now has them.

**SaaS owners.** Read from the owner of each application. Names that differ only in capitals or outer spaces are one owner. The records are not changed.

**Start page.** `/` only chooses and forwards. The Dashboard keeps `/dashboard`, its menu entry and its layout. Users without the dashboard permission start where they did before. While a licence pauses features, the
Dashboard opens as before.

**Also corrected**, because the new pages show it: the question before *Collect inventory now (all)* named the number of devices in the filtered list, although the action always covers all active devices.

## 3. API changes

Only additions. No address, parameter or field was removed or renamed.

| Address | Change |
| --- | --- |
| `GET /dashboard/filters` | New. Values for the four filters with the number of devices. `assets.view` |
| `GET /dashboard/security-problems` | New. `dashboard.view`; each reason needs the permission and licence of its area |
| 47 device APIs | Optional `deviceDepartment`, `deviceLocation`, `deviceCategory`, `deviceOs`. Wrong value: 400. Without `assets.view`: 403 |
| `GET /assets` | Optional `rest`, `securityProblem`, `usbPolicy` |
| `GET /dashboard/overview` | `rest: true` marks the sum of the small values |
| `GET /security-pack/usb` | `coverage` |
| `GET /webapps/summary`, `GET /webapps` | `owners`, `withoutOwner`, `byOwner`; parameters `owner`, `filter=noowner` |

**Compared with the released server:** 59 addresses were asked on both versions with the same database. Three answers differ, all on purpose: the separate *Other* bar, the list of
devices with an unknown system, and a fixed order of devices with the same score.

## 4. KPI definitions

| KPI | Definition | Reconciled with |
| --- | --- | --- |
| Devices with security problems | Different active devices with at least one reason, of all active devices in the scope | Device list with `securityProblem=any`, SQL |
| Devices for each reason | Different active devices with this reason. Reasons overlap | Device list of each reason |
| Only this | Devices with exactly this one reason | SQL |
| Critical, high, exploited vulnerability | At least one open or in-progress finding | Vulnerability Management |
| Failed high-severity check | At least one failed high-severity check of the default baseline | Security Configuration |
| Missing security update | A critical or security update missing or failed | Patch Management |
| Encryption off, firewall off, antivirus not active | The Windows inventory says so. Unknown does not count | Device list |
| Administrator to remove | A local administrator that the privilege policy does not allow | Endpoint Privilege |
| USB enabled / switched off / not configured | Devices with a Security Pack agent by their effective policy. Together all such devices | Device list with `usbPolicy` |
| USB proven, failed, not proven, waiting, report only | The enabled devices by what they reported. Together all enabled devices | Device list with `usbPolicy` |
| SaaS applications by owner | Every application once. Owners and "without" together are all applications | SaaS inventory |

## 5. Database changes

**None.** No migration, table, column, index or stored data. The schema version is the one of build 187.

## 6. Security and permission validation

| Check | Result |
| --- | --- |
| Filter by a location against a user whose role is limited to that location, 44 API calls | Same answers |
| A limited user filters by another location | 0 devices |
| Filter without `assets.view` | Refused (403), the console does not offer it |
| Wrong or manipulated filter values | Refused (400). Values are parameters of the query, never part of the SQL text |
| Five roles on the real server | No refused request, no request outside the role |
| Licences: Trial, Advanced, Standard, Free, expired | No dashboard asks an API that the licence leaves out |
| New tables with device data that the filter does not know | A server test fails until the table is added |

Zentriq has one organisation for each installation. The boundary inside it is the data scope, tested above.

## 7. Test results

| Test | Where | Result |
| --- | --- | --- |
| Server unit and PostgreSQL tests | CI, run 53137259416 | 718 of 718 passed, 6 of them new |
| Console unit tests | CI | 265 of 265 passed, 17 of them new |
| License server tests | CI | 14 of 14 passed |
| Existing addresses opened in the browser | CI | 67 of 67 |
| API checks on a real server ([details](phase3.1-api-checks.md)) | 420 test devices | All passed, 144 filter combinations |
| Browser checks on a real server ([details](phase3.1-dashboard-checks.md)) | Chrome, 4 widths, light and dark | All passed: figures against SQL, filters, drill-down, start page, accessibility (WCAG 2.2 AA rules of axe-core) |

**Needs a real customer environment:** sizes and answer times with real data; USB enforcement on real computers (the test events are invented); owners and departments as
customers really write them; sign-in through a directory to the new start page.

## 8. Performance comparison

420 devices, browser, time until all figures are shown (median of 5): Executive 0.9 s before, 0.7 s now. IT Operations 0.6 s and 0.6 s. Security 0.7 s and 0.6 s. Asset Intelligence 1.0 s and 0.7 s.

**20,580 devices, each API alone, milliseconds** (median; server, database and test on one machine with 2 processors):

| API | 187 | 188 | 188, one department | 188, all Windows |
|---|---|---|---|---|
| /dashboard/overview | 4017 | 3968 | 844 | 5026 |
| /executive | 10318 | 556 | 326 | 585 |
| /agents/summary | 7389 | 83 | 19 | 68 |
| /agents | 13881 | 6359 | 448 | 5427 |
| /reconciliation/summary?days=30 | 915 | 873 | 1386 | 1900 |
| /inventory/changes/summary?days=30 | 65 | 65 | 22 | 82 |
| /inventory/software?pageSize=10 | 427 | 418 | 50 | 355 |
| /inventory/software/categories | 254 | 246 | 33 | 223 |
| /experience/summary | 33 | 34 | 12 | 42 |
| /ai/summary | 22 | 23 | 6 | 19 |
| /vulnerabilities/overview | 1174 | 1180 | 1041 | 1592 |
| /security/overview | 227 | 226 | 39 | 298 |
| /patches/summary | 1149 | 1167 | 95 | 1964 |
| /scripts/summary | 28 | 29 | 31 | 49 |
| /deployment/summary | 22 | 23 | 26 | 38 |
| /security-pack/privilege | 36 | 36 | 39 | 70 |
| /security-pack/bitlocker | 52 | 54 | 36 | 80 |
| /security-pack/usb | 39 | 163 | 73 | 206 |
| /lifecycle/summary | 419 | 412 | 140 | 442 |
| /lifecycle/warranty/expiry | 30 | 31 | 22 | 38 |
| /activity?days=7&pageSize=12 | 13 | 14 | 15 | 19 |
| /webapps/summary | 122 | 123 | not by device | not by device |
| /assets?pageSize=50 | 33 | 29 | 20 | 42 |
| /vulnerabilities/findings?pageSize=50 | 79 | 80 | 14 | 90 |
| /dashboard/filters | – | 42 | – | – |
| /dashboard/security-problems | – | 171 | 46 | 234 |

- **Better:** `/executive` 19 times, `/agents/summary` about 90 times faster. Same answers.
- **Slower:** `/security-pack/usb` by 0.13 s, because it now calculates the coverage. Filters for a large part of the devices cost up to 0.9 s more, filters for a small part are mostly faster.
- **Still slow at this size, as before:** `/dashboard/overview` (4 s) and the agent list (6 s). With 20,580 devices the Executive Dashboard shows its first figures after 0.8 s and all after 6.2 s, with one department after 2.3 s.

## 9. Before and after

| Dashboard | Before (build 187) | After |
| --- | --- | --- |
| Executive | [light](phase3-screenshots/executive-light.png), [mobile](phase3-screenshots/executive-mobile.png) | [light](phase3.1-screenshots/executive-light.png), [mobile](phase3.1-screenshots/executive-mobile.png), [filtered](phase3.1-screenshots/executive-filtered.png) |
| IT Operations | [light](phase3-screenshots/operations-light.png) | [light](phase3.1-screenshots/operations-light.png) |
| Security & Compliance | [light](phase3-screenshots/security-light.png), [dark](phase3-screenshots/security-dark.png) | [light](phase3.1-screenshots/security-light.png), [dark](phase3.1-screenshots/security-dark.png) |
| Asset Intelligence | [light](phase3-screenshots/assets-light.png) | [light](phase3.1-screenshots/assets-light.png) |
| List opened from a filtered dashboard | not possible | [list](phase3.1-screenshots/list-filtered.png) |

## 10. Modified files

75 files and 8 screenshots, against `e65940d`.

| File | Type | Lines | Purpose |
| --- | --- | --- | --- |
| `.github/workflows/ci-quick.yml` | Changed | +2 / -0 |  |
| `.github/workflows/windows-release.yml` | Changed | +2 / -2 |  |
| `backend/Zentriq.Api/Endpoints/AgentEndpoints.cs` | Changed | +4 / -3 |  |
| `backend/Zentriq.Api/Endpoints/AiEndpoints.cs` | Changed | +10 / -5 |  |
| `backend/Zentriq.Api/Endpoints/AssetActionEndpoints.cs` | Changed | +3 / -1 |  |
| `backend/Zentriq.Api/Endpoints/AssetEndpoints.cs` | Changed | +38 / -8 |  |
| `backend/Zentriq.Api/Endpoints/AssetFacets.cs` | Changed | +4 / -0 |  |
| `backend/Zentriq.Api/Endpoints/DashboardInsightEndpoints.cs` | New | +66 / -0 | The two new addresses |
| `backend/Zentriq.Api/Endpoints/DeploymentEndpoints.cs` | Changed | +2 / -1 |  |
| `backend/Zentriq.Api/Endpoints/ExecutiveEndpoints.cs` | Changed | +6 / -4 |  |
| `backend/Zentriq.Api/Endpoints/ExperienceEndpoints.cs` | Changed | +4 / -3 |  |
| `backend/Zentriq.Api/Endpoints/InventoryEndpoints.cs` | Changed | +12 / -6 |  |
| `backend/Zentriq.Api/Endpoints/LifecycleEndpoints.cs` | Changed | +6 / -3 |  |
| `backend/Zentriq.Api/Endpoints/OverviewEndpoints.cs` | Changed | +29 / -12 |  |
| `backend/Zentriq.Api/Endpoints/PatchEndpoints.cs` | Changed | +5 / -3 |  |
| `backend/Zentriq.Api/Endpoints/ReconciliationEndpoints.cs` | Changed | +8 / -8 |  |
| `backend/Zentriq.Api/Endpoints/ScriptEndpoints.cs` | Changed | +2 / -1 |  |
| `backend/Zentriq.Api/Endpoints/SecurityEndpoints.cs` | Changed | +11 / -5 |  |
| `backend/Zentriq.Api/Endpoints/SecurityPackEndpoints.cs` | Changed | +21 / -20 |  |
| `backend/Zentriq.Api/Endpoints/VulnerabilityEndpoints.cs` | Changed | +8 / -7 |  |
| `backend/Zentriq.Api/Endpoints/WarrantyEndpoints.cs` | Changed | +2 / -1 |  |
| `backend/Zentriq.Api/Endpoints/WebAppEndpoints.cs` | Changed | +11 / -3 |  |
| `backend/Zentriq.Api/Infrastructure/DeviceQuery.cs` | New | +27 / -0 | Reads and checks the four parameters |
| `backend/Zentriq.Api/Program.cs` | Changed | +1 / -0 |  |
| `backend/Zentriq.Infrastructure/Agents/AgentHealthStore.cs` | Changed | +7 / -4 | Faster search for failed agent updates |
| `backend/Zentriq.Infrastructure/Executive/ExecutiveSummary.cs` | Changed | +31 / -27 |  |
| `backend/Zentriq.Infrastructure/Identity/ReconciliationStore.cs` | Changed | +10 / -4 |  |
| `backend/Zentriq.Infrastructure/Inventory/DeviceFilter.cs` | New | +129 / -0 | The filter: limits every device table of a query |
| `backend/Zentriq.Infrastructure/Licenses/LicenseCompliance.cs` | Changed | +11 / -6 | Faster matching of installations |
| `backend/Zentriq.Infrastructure/Security/SecurityProblems.cs` | New | +97 / -0 | Reasons, their permissions, and the count of different devices |
| `backend/Zentriq.Infrastructure/SecurityPack/UsbCoverage.cs` | New | +83 / -0 | Policy and proof of enforcement for each device |
| `backend/Zentriq.Tests/Release188Tests.cs` | New | +181 / -0 | Server tests |
| `docs/administrator-guide.md` | Changed | +47 / -4 |  |
| `docs/design-system.md` | Changed | +5 / -1 |  |
| `docs/modernization/phase3.1-api-checks.md` | New | +156 / -0 |  |
| `docs/modernization/phase3.1-assessment.md` | New | +92 / -0 |  |
| `docs/modernization/phase3.1-dashboard-checks.md` | New | +260 / -0 |  |
| `docs/modernization/phase3.1-implementation-report.md` | New | +265 / -0 |  |
| `docs/modernization/phase3.1-reconciliation-matches-recommendation.md` | New | +42 / -0 |  |
| `docs/modernization/phase3.1-snapshot-database-design.md` | New | +164 / -0 |  |
| `docs/security-pack.md` | Changed | +3 / -0 |  |
| `frontend/scripts/dashboard-check.mjs` | Changed | +98 / -6 |  |
| `frontend/src/api/client.ts` | Changed | +3 / -1 |  |
| `frontend/src/api/types.ts` | Changed | +2 / -1 |  |
| `frontend/src/app/App.tsx` | Changed | +3 / -15 |  |
| `frontend/src/app/StartPage.test.tsx` | New | +53 / -0 |  |
| `frontend/src/app/StartPage.tsx` | New | +35 / -0 | Choice of the start page |
| `frontend/src/app/access.test.ts` | Changed | +1 / -1 |  |
| `frontend/src/app/deviceFilter.test.ts` | New | +35 / -0 |  |
| `frontend/src/app/deviceFilter.ts` | New | +62 / -0 | Filter in addresses, links and list requests |
| `frontend/src/app/nav.ts` | Changed | +2 / -2 |  |
| `frontend/src/app/router.tsx` | Changed | +5 / -3 |  |
| `frontend/src/app/routes.test.tsx` | Changed | +4 / -3 |  |
| `frontend/src/app/routes.tsx` | Changed | +4 / -1 |  |
| `frontend/src/components/Shell.tsx` | Changed | +2 / -0 |  |
| `frontend/src/features/assets/AssetsPage.tsx` | Changed | +18 / -6 |  |
| `frontend/src/features/assets/facets.ts` | New | +20 / -0 | Links from charts, the two meanings of Other |
| `frontend/src/features/dashboard/DashboardPage.tsx` | Changed | +6 / -5 |  |
| `frontend/src/features/dashboards/AssetDashboardPage.tsx` | Changed | +14 / -3 |  |
| `frontend/src/features/dashboards/DeviceFilterBar.tsx` | New | +111 / -0 | Filter bar and the notice on lists |
| `frontend/src/features/dashboards/ExecutiveDashboardPage.tsx` | Changed | +13 / -18 |  |
| `frontend/src/features/dashboards/OperationsDashboardPage.tsx` | Changed | +3 / -3 |  |
| `frontend/src/features/dashboards/SecurityDashboardPage.tsx` | Changed | +17 / -14 |  |
| `frontend/src/features/dashboards/dashboards.css` | Changed | +10 / -2 |  |
| `frontend/src/features/dashboards/dashboards.test.tsx` | Changed | +91 / -1 |  |
| `frontend/src/features/dashboards/deviceFilter.css` | New | +3 / -0 |  |
| `frontend/src/features/dashboards/parts.tsx` | Changed | +48 / -23 |  |
| `frontend/src/features/dashboards/shared.tsx` | Changed | +63 / -26 |  |
| `frontend/src/features/dashboards/sources.ts` | Changed | +37 / -28 |  |
| `frontend/src/features/dashboards/store.tsx` | Changed | +9 / -5 |  |
| `frontend/src/features/webapps/WebAppsPage.tsx` | Changed | +6 / -3 |  |
| `tests/dashboards/api_check.py` | New | +195 / -0 | Checks of the APIs on a real server |
| `tests/dashboards/scale.sql` | New | +40 / -0 | 20,000 test devices |
| `tests/dashboards/seed.sql` | Changed | +21 / -1 |  |
| `tests/installer/Invoke-InstallerAcceptance.ps1` | Changed | +7 / -2 |  |

## 11. Known limitations

- The number of devices with security problems depends on the role and the licence. The card says what is missing.
- USB enforcement is *not proven* until somebody connects a drive. That is correct, but it can stay so for a long time.
- The activity log and vulnerability exports ignore the filter. The list says so.
- Trends of the security configuration are for the whole organisation and are hidden while a filter is set.
- Findings over time follow the department a device has today, not the one it had then. History needs the daily snapshots.
- The dashboard overview and the agent list need seconds with 20,000 devices.
- The existing Dashboard has no filter bar.

## 12. Pending decisions

1. **Daily snapshots:** approve the [database design](phase3.1-snapshot-database-design.md)? Four questions are at its beginning.
2. **Automatic matches:** is the figure without a schema change enough (option A of the [recommendation](phase3.1-reconciliation-matches-recommendation.md))?
3. **Large installations:** shall the dashboard overview be made faster before Phase 4? It may need an index or stored facts, so a schema change.

## 13. Readiness for Phase 4

Ready from the technical side: the APIs are compatible, the checks run in CI, and nothing is half finished. Phase 4 starts only after your approval.

## Release

Release build 188: pending.
