# Dashboards: checks on a real server

Generated 2027-01-01T08:44:10.533Z. Test data: tests/dashboards/seed.sql (invented organisation, 420 devices).

All checks passed.

## Figures, administrator

| Dashboard | Figure | Shown | Counted | Counted from | Result |
|---|---|---|---|---|---|
| executive | IT assets | 409 | 409 | IT Asset Inventory, total | PASS |
| executive | Managed assets | 72.6% | 72.6% | IT Asset Inventory, filter Agent: with | PASS |
| executive | Hardware inventory | 79.2% | 79.2% | IT Asset Inventory, filter Inventory | PASS |
| executive | Software titles | 40 | 40 | Software Inventory, total | PASS |
| executive | Endpoints online | 227 | 227 | IT Asset Inventory, agent health | PASS |
| executive | Offline 7+ days | 19 | 19 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Online | 227 | 227 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Seen in 7 days | 43 | 43 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Offline 7+ days | 19 | 19 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Never connected | 8 | 8 | IT Asset Inventory, agent health | PASS |
| executive | Unhealthy agents | 9 | 9 | Endpoint Agents, list | PASS |
| executive | Assets by category › Endpoint | 292 | 292 | IT Asset Inventory, filter Category | PASS |
| executive | Assets by category › Server | 49 | 49 | IT Asset Inventory, filter Category | PASS |
| executive | Assets by category › IoT | 24 | 24 | IT Asset Inventory, filter Category | PASS |
| executive | Operating systems › Windows 11 Pro | 190 | 190 | IT Asset Inventory, operating system | PASS |
| executive | Assets by department › Department 01 | 26 | 26 | IT Asset Inventory, department (the largest) | PASS |
| executive | Assets by location › Example North | 97 | 97 | IT Asset Inventory, location | PASS |
| executive | Disk encryption | 74.3% | 74.3% | IT Asset Inventory, encryption: yes ÷ (yes + no + unknown) | PASS |
| executive | Critical vulnerabilities | 115 | 115 | Vulnerability Management, open findings | PASS |
| executive | High vulnerabilities | 113 | 113 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › Critical | 115 | 115 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › High | 113 | 113 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › Medium | 109 | 109 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › Low | 106 | 106 | Vulnerability Management, open findings | PASS |
| executive | Devices with vulnerabilities | 233 | 233 | Different devices in the open findings | PASS |
| executive | Lifecycle stages › In use | 409 | 409 | Asset Lifecycle, stage | PASS |
| executive | Products with enough licences | 40% | 40% | Software License Management, products | PASS |
| executive | Patch compliance | 79.8% | 79.8% | SQL: scanned devices without a missing critical or security update | PASS |
| executive | Devices needing urgent updates | 52 | 52 | SQL: devices that miss a critical or security update | PASS |
| executive | Security score | 82 | 82 | SQL: average score | PASS |
| executive | Licences ending soon | 1 | 1 | SQL: active licences that end in 30 days | PASS |
| operations | Without hardware information | 85 | 85 | IT Asset Inventory, filter Inventory: missing | PASS |
| operations | Low disk space | 28 | 28 | IT Asset Inventory, free disk below 10% | PASS |
| operations | Registered agents | 305 | 305 | Endpoint Agents, list | PASS |
| operations | Online | 231 | 231 | Endpoint Agents, list | PASS |
| operations | Not online | 66 | 66 | Endpoint Agents, list | PASS |
| operations | Unhealthy | 9 | 9 | Endpoint Agents, list | PASS |
| operations | Agent versions › 1.1.1.150 | 63 | 63 | Endpoint Agents, list | PASS |
| operations | Operating systems › Windows 11 Pro | 190 | 190 | IT Asset Inventory, operating system | PASS |
| operations | Device types › Laptop | 194 | 194 | IT Asset Inventory, type | PASS |
| operations | Memory › 16 GB | 74 | 74 | IT Asset Inventory, memory | PASS |
| operations | Found and changed › New devices | 30 | 30 | Asset Reconciliation, new devices, 30 days | PASS |
| operations | Software changes › Installed | 53 | 53 | SQL: software changes of active devices, 30 days | PASS |
| operations | Software changes › Removed | 27 | 27 | SQL: software changes of active devices, 30 days | PASS |
| operations | Software changes › Updated | 22 | 22 | SQL: software changes of active devices, 30 days | PASS |
| operations | Discovery runs › Runs | 29 | 29 | SQL: scans of 30 days | PASS |
| operations | Discovery runs › Failed | 3 | 3 | SQL: failed scans of 30 days | PASS |
| operations | Software deployments › Failed on devices in 7 days | 8 | 8 | SQL: failed deployment actions, 7 days | PASS |
| security | Critical findings | 115 | 115 | Vulnerability Management, open findings | PASS |
| security | High findings | 113 | 113 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › Critical | 115 | 115 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › High | 113 | 113 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › Medium | 109 | 109 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › Low | 106 | 106 | Vulnerability Management, open findings | PASS |
| security | Open findings | 443 | 443 | Vulnerability Management, open findings | PASS |
| security | Known exploited | 37 | 37 | Vulnerability Management, filter Known exploited | PASS |
| security | Overdue findings | 278 | 278 | Vulnerability Management, filter Overdue | PASS |
| security | Affected devices | 233 | 233 | Different devices in the open findings | PASS |
| security | Remediation › In progress | 61 | 61 | Vulnerability Management, status | PASS |
| security | System drives protected | 74.6% | 74.6% | BitLocker & Encryption, system drives | PASS |
| security | BitLocker › Encrypting | 12 | 12 | BitLocker & Encryption, system drives | PASS |
| security | Patch compliance | 79.8% | 79.8% | SQL: scanned devices without a missing critical or security update | PASS |
| security | Compliant devices | 107 | 107 | SQL: assessed, no high check failed | PASS |
| security | Non-compliant devices | 135 | 135 | SQL: assessed, at least one high check failed | PASS |
| security | Endpoint privilege › Administrators to remove | 25 | 25 | SQL: local administrators marked for removal | PASS |
| security | USB device control › Blocked in 7 days | 23 | 23 | SQL: blocked USB events, 7 days | PASS |
| assets | IT assets | 409 | 409 | IT Asset Inventory, total | PASS |
| assets | Software titles | 40 | 40 | Software Inventory, total | PASS |
| assets | Assets by department › Department 01 | 26 | 26 | IT Asset Inventory, department (the largest) | PASS |
| assets | Assets by location › Example North | 97 | 97 | IT Asset Inventory, location | PASS |
| assets | Device types › Laptop | 194 | 194 | IT Asset Inventory, type | PASS |
| assets | Records to review | 5 | 5 | Asset Reconciliation, open reviews | PASS |
| assets | Waiting for a decision › Stale records | 13 | 13 | Asset Reconciliation, stale | PASS |
| assets | Lifecycle stages › In use | 409 | 409 | Asset Lifecycle, stage | PASS |
| assets | Products with enough licences | 40% | 40% | Software License Management, products | PASS |
| assets | Licence position › Without a licence | 2 | 2 | Software License Management, products | PASS |
| assets | SaaS applications | 14 | 14 | SQL: SaaS inventory | PASS |

## Figures, user limited to one location

| Dashboard | Figure | Shown | Counted | Counted from | Result |
|---|---|---|---|---|---|
| executive | IT assets | 97 | 97 | IT Asset Inventory, total | PASS |
| executive | Managed assets | 70.1% | 70.1% | IT Asset Inventory, filter Agent: with | PASS |
| executive | Hardware inventory | 70.1% | 70.1% | IT Asset Inventory, filter Inventory | PASS |
| executive | Software titles | 23 | 23 | Software Inventory, total | PASS |
| executive | Endpoints online | 37 | 37 | IT Asset Inventory, agent health | PASS |
| executive | Offline 7+ days | 8 | 8 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Online | 37 | 37 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Seen in 7 days | 21 | 21 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Offline 7+ days | 8 | 8 | IT Asset Inventory, agent health | PASS |
| executive | Endpoint status › Never connected | 2 | 2 | IT Asset Inventory, agent health | PASS |
| executive | Unhealthy agents | 2 | 2 | Endpoint Agents, list | PASS |
| executive | Assets by category › Endpoint | 69 | 69 | IT Asset Inventory, filter Category | PASS |
| executive | Assets by category › Server | 12 | 12 | IT Asset Inventory, filter Category | PASS |
| executive | Assets by category › IoT | 6 | 6 | IT Asset Inventory, filter Category | PASS |
| executive | Operating systems › Windows 11 Pro | 65 | 65 | IT Asset Inventory, operating system | PASS |
| executive | Assets by department › Department 07 | 7 | 7 | IT Asset Inventory, department (the largest) | PASS |
| executive | Assets by location › Example North | 97 | 97 | IT Asset Inventory, location | PASS |
| executive | Disk encryption | 77.8% | 77.8% | IT Asset Inventory, encryption: yes ÷ (yes + no + unknown) | PASS |
| executive | Critical vulnerabilities | 38 | 38 | Vulnerability Management, open findings | PASS |
| executive | High vulnerabilities | 25 | 25 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › Critical | 38 | 38 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › High | 25 | 25 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › Medium | 31 | 31 | Vulnerability Management, open findings | PASS |
| executive | Open vulnerabilities by severity › Low | 23 | 23 | Vulnerability Management, open findings | PASS |
| executive | Devices with vulnerabilities | 61 | 61 | Different devices in the open findings | PASS |
| executive | Lifecycle stages › In use | 97 | 97 | Asset Lifecycle, stage | PASS |
| executive | Products with enough licences | 75% | 75% | Software License Management, products | PASS |
| operations | Without hardware information | 29 | 29 | IT Asset Inventory, filter Inventory: missing | PASS |
| operations | Low disk space | 0 | 0 | IT Asset Inventory, free disk below 10% | PASS |
| operations | Registered agents | 68 | 68 | Endpoint Agents, list | PASS |
| operations | Online | 37 | 37 | Endpoint Agents, list | PASS |
| operations | Not online | 29 | 29 | Endpoint Agents, list | PASS |
| operations | Unhealthy | 2 | 2 | Endpoint Agents, list | PASS |
| operations | Agent versions › 1.1.1.150 | 14 | 14 | Endpoint Agents, list | PASS |
| operations | Operating systems › Windows 11 Pro | 65 | 65 | IT Asset Inventory, operating system | PASS |
| operations | Device types › Laptop | 46 | 46 | IT Asset Inventory, type | PASS |
| operations | Memory › 16 GB | 68 | 68 | IT Asset Inventory, memory | PASS |
| operations | Found and changed › New devices | 3 | 3 | Asset Reconciliation, new devices, 30 days | PASS |
| security | Critical findings | 38 | 38 | Vulnerability Management, open findings | PASS |
| security | High findings | 25 | 25 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › Critical | 38 | 38 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › High | 25 | 25 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › Medium | 31 | 31 | Vulnerability Management, open findings | PASS |
| security | Open vulnerabilities by severity › Low | 23 | 23 | Vulnerability Management, open findings | PASS |
| security | Open findings | 117 | 117 | Vulnerability Management, open findings | PASS |
| security | Known exploited | 11 | 11 | Vulnerability Management, filter Known exploited | PASS |
| security | Overdue findings | 72 | 72 | Vulnerability Management, filter Overdue | PASS |
| security | Affected devices | 61 | 61 | Different devices in the open findings | PASS |
| security | Remediation › In progress | 18 | 18 | Vulnerability Management, status | PASS |
| security | System drives protected | 100% | 100% | BitLocker & Encryption, system drives | PASS |
| security | BitLocker › Encrypting | – | 0 | BitLocker & Encryption, system drives | PASS |
| assets | IT assets | 97 | 97 | IT Asset Inventory, total | PASS |
| assets | Software titles | 23 | 23 | Software Inventory, total | PASS |
| assets | Assets by department › Department 07 | 7 | 7 | IT Asset Inventory, department (the largest) | PASS |
| assets | Assets by location › Example North | 97 | 97 | IT Asset Inventory, location | PASS |
| assets | Device types › Laptop | 46 | 46 | IT Asset Inventory, type | PASS |
| assets | Records to review | 0 | 0 | Asset Reconciliation, open reviews | PASS |
| assets | Waiting for a decision › Stale records | 2 | 2 | Asset Reconciliation, stale | PASS |
| assets | Lifecycle stages › In use | 97 | 97 | Asset Lifecycle, stage | PASS |
| assets | Products with enough licences | 75% | 75% | Software License Management, products | PASS |
| assets | Licence position › Without a licence | 1 | 1 | Software License Management, products | PASS |

## Roles

| User | Dashboards in the menu | APIs refused (403) | Other APIs asked than allowed | Result |
|---|---|---|---|---|
| admin | executive, operations, security, assets | 0 | none | PASS |
| limited | executive, operations, security, assets | 0 | none | PASS |
| inventory | executive, operations, security, assets | 0 | none | PASS |
| vulns | executive, security | 0 | none | PASS |
| nothing | none | 0 | none | PASS |

Blocked licence attempts in the audit log caused by the dashboards: 0. PASS

Row-level security: the administrator sees 409 devices, the limited user 97; the location has 97. PASS

## Filters, drill-down and failures

- Software list, platform Linux: "40 applications match these filters.", Software Inventory counts 40. PASS
- Period 7 days: 21 new devices, Asset Reconciliation counts 21. PASS
- Drill-down: 71 of 71 different links open their page without an error. PASS
- IT assets: the card shows 409, the list it opens has 409. PASS
- Endpoints online: the card shows 227, the list it opens has 227. PASS
- Offline 7+ days: the card shows 19, the list it opens has 19. PASS
- Critical vulnerabilities: the card shows 115, the list it opens has 115. PASS
- High vulnerabilities: the card shows 113, the list it opens has 113. PASS
- Managed assets: 297 devices on the card, the list it opens has 297. PASS
- Hardware inventory: 324 devices on the card, the list it opens has 324. PASS
- Vulnerability API fails: its figures say "Not available", others work (patch compliance 79.8%), server details hidden. PASS
- Try again loads them: 115. PASS

## Widths and themes

| Dashboard | Width | Theme | Overflow | Accessibility (axe-core, WCAG 2.2 AA) | Result |
|---|---|---|---|---|---|
| executive | 1440 | light | 0px | none | PASS |
| operations | 1440 | light | 0px | none | PASS |
| security | 1440 | light | 0px | none | PASS |
| assets | 1440 | light | 0px | none | PASS |
| executive | 1024 | light | 0px | none | PASS |
| operations | 1024 | light | 0px | none | PASS |
| security | 1024 | light | 0px | none | PASS |
| assets | 1024 | light | 0px | none | PASS |
| executive | 820 | light | 0px | none | PASS |
| operations | 820 | light | 0px | none | PASS |
| security | 820 | light | 0px | none | PASS |
| assets | 820 | light | 0px | none | PASS |
| executive | 390 | light | 0px | none | PASS |
| operations | 390 | light | 0px | none | PASS |
| security | 390 | light | 0px | none | PASS |
| assets | 390 | light | 0px | none | PASS |
| executive | 1440 | dark | 0px | none | PASS |
| operations | 1440 | dark | 0px | none | PASS |
| security | 1440 | dark | 0px | none | PASS |
| assets | 1440 | dark | 0px | none | PASS |
| executive | 1024 | dark | 0px | none | PASS |
| operations | 1024 | dark | 0px | none | PASS |
| security | 1024 | dark | 0px | none | PASS |
| assets | 1024 | dark | 0px | none | PASS |
| executive | 820 | dark | 0px | none | PASS |
| operations | 820 | dark | 0px | none | PASS |
| security | 820 | dark | 0px | none | PASS |
| assets | 820 | dark | 0px | none | PASS |
| executive | 390 | dark | 0px | none | PASS |
| operations | 390 | dark | 0px | none | PASS |
| security | 390 | dark | 0px | none | PASS |
| assets | 390 | dark | 0px | none | PASS |

## Requests and times

Median of 5 openings in Chrome on the machine that also runs the server and the database.

| Page | API requests | Sent twice | First figures (ms) | All figures (ms) | Last answer drawn in (ms) | Slowest API |
|---|---|---|---|---|---|---|
| Dashboard (existing, for comparison) | 11 | 1 | 607 | 607 | 39 | /sam/highlights, 428 ms |
| executive | 13 | 0 | 519 | 886 | 11 | /executive, 446 ms |
| operations | 14 | 0 | 492 | 564 | 15 | /dashboard/overview, 156 ms |
| security | 8 | 0 | 462 | 738 | 9 | /executive, 363 ms |
| assets | 15 | 0 | 507 | 996 | 7 | /executive, 564 ms |
