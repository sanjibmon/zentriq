# Phase 3A: dashboard data and API audit

Date: 2027-01-01. Base: commit `4dc40da` (Phase 2, build 186). Written before any Phase 3 code. Findings come from the source
code and from the released server (build 185, same back end), started on a test database.

## Result

Of 95 metrics, **86 can be shown with the existing APIs** (77 AVAILABLE, 9 DERIVABLE). 5 need a new API, 3 need data
that is not collected, and 1 is excluded by the brief. All four dashboards can be built without a change to the API, the
database, permissions or licences.

## 1. Existing dashboard architecture

| Page | What it does | Consequence for Phase 3 |
| --- | --- | --- |
| Dashboard (`/`) | 38 widgets, arranged by each user and saved on the server (`/dashboards`) | Stays as it is |
| Executive Summary (`/executive`) | 12 figures with goals, 12-month trends and a monthly e-mail | Stays; its figures and its values of 30 days ago are reused |
| `components/charts.tsx` | Bars, columns, share bar, pie, 30-day area, control bars | Sufficient; no second chart library |
| `app/useApi.ts` | Loads, reloads, shares the page's Refresh button; no cache and no interval | The new pages share one request for each API |

## 2. API inventory

| API | Permission | Licence module | Limited to the user's devices |
| --- | --- | --- | --- |
| `GET /dashboard/overview` | assets.view | dashboards | yes |
| `GET /executive` | dashboard.view, and each figure's own permission and module | dashboards | yes; no trends or goals for limited users |
| `GET /agents/summary` | assets.view | none (permission only) | yes |
| `GET /inventory/software`, `/software/categories`, `/changes`, `/changes/summary` | assets.view | none (permission only) | yes |
| `GET /reconciliation/summary`, `/lists/{list}` | assets.view | inventory | yes |
| `GET /experience/summary`, `/ai/summary` | assets.view | inventory | yes |
| `GET /activity` | activity.view | inventory | yes |
| `GET /discovery/scans` | assets.view | discovery | scan results yes, scans no |
| `GET /vulnerabilities/overview` | vuln.view | vulnerability | yes |
| `GET /security/overview` | security.view | configuration | yes, except the daily history |
| `GET /patches/summary`, `/scripts/summary` | patch.view, scripts.view | patch | yes |
| `GET /security-pack/bitlocker`, `/privilege`, `/usb` | one for each | securitypack | yes; requests, grants and policies as stored |
| `GET /deployment/summary`, `/jobs` | deploy.view | deployment | actions yes, jobs no |
| `GET /sam/summary`, `/sam/products` | licenses.view | licenses | installations yes, licences no |
| `GET /webapps/summary` | webapps.view | webapps | usage by device yes, catalogue and accounts no |
| `GET /lifecycle/summary`, `/warranty/expiry` | lifecycle.view | lifecycle | yes |
| `GET /audit` | audit.view | none | no |
| `POST /reports/run` | reports.view and the data source's permission | reports | yes |

`POST /reports/run` only reads; it is a POST because the query is in the body. It is not written to the audit log.

## 3. Tenants, data scope and row-level security

Zentriq has **no tenants**: one installation serves one organisation. The boundary inside an installation is the **data scope**
(migration V0043). A role or group can be limited to locations, departments or device groups. Connections of such a user run
as the database role `zentriq_app_scoped`, and PostgreSQL filters every table with an `asset_id`.

- The dashboards call the same APIs with the same session, so the same limits apply. The console adds no filter of its own
  for security.
- Tables without an `asset_id` (licences, web application catalogue, scans, security history) are not limited by device.
  The module pages show the same figures to the same users, so Phase 3 opens nothing new.

## 4. Findings that affect the calculations

1. **"Offline" has two meanings.** On the Agents page it means "not online now"; on the Dashboard it means "no check-in for 7
   days or more". The new dashboards write out which one they show.
2. **Percentages without data.** `/sam/summary` reports 100 % when no product needs a licence, and `/vulnerabilities/overview`
   reports 0 % fixed on time when nothing was fixed. The dashboards use `/executive`, which leaves the value empty.
3. **"Other" in departments and locations.** The chart groups the values after the 12 largest as Other, but the device list
   behind it leaves out only the 7 largest, so the two can differ. The new dashboards do not link Other. The existing
   Dashboard has this error; correcting it is a back-end change.
4. **"Network & other" on the existing Dashboard** counts network devices, printers and IoT, but its link lists network
   devices only. The new dashboards show the categories separately.
5. **Findings and devices differ.** One device can have hundreds of findings. Every figure names what it counts.
6. **Licence utilisation has no total.** Products count devices, users or cores; adding them would be wrong.
7. **Security history for limited users** covers the whole organisation. The new dashboards do not show it.

## 5. Metric inventory

"Module checked" is the licence module that the API checks. "Permission only" means that the API checks no module. Every API
is read when the page opens, on Refresh, and every 5 minutes while the browser tab is visible. "History" names real stored history.

### Executive Dashboard

| Metric | Definition | Source API | Tables | Calculation | Permission | Module checked | History | Class | Drill-down |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **Total IT assets** | Devices with status active | `/dashboard/overview` | assets | kpi.assets | assets.view | dashboards | 30 days, from first-seen and retirement dates | AVAILABLE | /assets |
| **Managed assets** | Active devices with an active agent registration | `/dashboard/overview` | assets, agent_registrations | kpi.withAgent | assets.view | dashboards | agent coverage: daily | AVAILABLE | /assets?agent=with |
| **Unmanaged assets** | Active devices without an agent (agentless or discovered only) | `/dashboard/overview` | assets, agent_registrations | kpi.assets − kpi.withAgent | assets.view | dashboards | no | DERIVABLE | /assets?agent=without |
| **Retired assets** | Devices with status retired | `/dashboard/overview` | assets | kpi.retired | assets.view | dashboards | no | AVAILABLE | /assets?status=retired |
| **Hardware inventory coverage** | Active devices whose last inventory succeeded | `/dashboard/overview` | assets | kpi.inventoried ÷ kpi.assets | assets.view | dashboards | no | AVAILABLE | /assets?inventory=success |
| **Software titles** | Different application names on active devices | `/dashboard/overview` | software_inventory | kpi.softwareTitles; kpi.softwareInstalls | assets.view | dashboards | no | AVAILABLE | /software |
| **Enrolled agents** | Active agent registrations | `/dashboard/overview` | agent_registrations | kpi.agents | assets.view | dashboards | no | AVAILABLE | /agents |
| **Online endpoints** | Agents inside their online window (online_until is later than now; set by the server at each contact) | `/dashboard/overview` | agent_registrations | agentHealth.online | assets.view | dashboards | no | AVAILABLE | /assets?facet=health&value=online |
| **Not seen recently** | Agent not online, last check-in within 7 days | `/dashboard/overview` | agent_registrations | agentHealth.stale | assets.view | dashboards | no | AVAILABLE | /assets?facet=health&value=stale |
| **Offline endpoints** | Agent not online and no check-in for 7 days or more | `/dashboard/overview` | agent_registrations | agentHealth.offline | assets.view | dashboards | no | AVAILABLE | /assets?facet=health&value=offline |
| **Never checked in** | Agent registered without any check-in | `/dashboard/overview` | agent_registrations | agentHealth.never | assets.view | dashboards | no | AVAILABLE | /assets?facet=health&value=never |
| **Devices offline 7, 15, 30, 60, 90 days** | No agent check-in, scan or inventory for that long (cumulative) | `/dashboard/overview` | assets, agent_registrations | offline[] | assets.view | dashboards | no | AVAILABLE | /assets?offlineDays=N |
| **Unhealthy agents** | Agents in contact whose inventory does not arrive, whose certificate is about to end, or whose clock is wrong | `/agents/summary` | agent_registrations, agent health report | unhealthy | assets.view | permission only | no | AVAILABLE | /agents |
| **Critical and high vulnerabilities** | Open or in-progress findings of that severity on active devices (a finding is one CVE on one device) | `/vulnerabilities/overview` | vuln_findings, vuln_cves | kpi.critical, kpi.high | vuln.view | vulnerability | critical: daily | AVAILABLE | /vulnerabilities?tab=findings&severity=… |
| **Devices with vulnerabilities** | Different active devices with at least one open finding | `/vulnerabilities/overview` | vuln_findings | kpi.affectedAssets | vuln.view | vulnerability | no | AVAILABLE | /vulnerabilities |
| **Security score** | Average score against the default baseline | `/executive` | sec_scores | kpis.security_score | security.view | configuration | daily | AVAILABLE | /security |
| **Encryption coverage** | Windows devices with inventory that report disk encryption on; unknown is shown separately | `/dashboard/overview` | asset_inventory_documents | posture “Disk encryption”: yes ÷ (yes + no + unknown), as on the Dashboard | assets.view | dashboards | no | AVAILABLE | /assets?facet=encryption&value=yes |
| **Devices requiring security attention** | Devices with any problem across vulnerabilities, configuration, encryption and patches | – | several | The lists overlap, so the counts cannot be added | several | several | no | REQUIRES API | – |
| **Patch compliance** | Scanned devices that miss no critical or security update | `/executive` | asset_patches, asset_patch_scans | kpis.patch_compliance (empty when nothing was scanned) | patch.view | patch | daily | AVAILABLE | /modules/patch?tab=devices |
| **Devices needing urgent updates** | Devices that miss a critical or security update | `/patches/summary` | asset_patches | urgentDevices | patch.view | patch | no | AVAILABLE | /modules/patch?tab=devices |
| **Missing updates** | Different updates missing or failed on at least one device | `/patches/summary` | patches, asset_patches | missingPatches | patch.view | patch | no | AVAILABLE | /modules/patch?tab=updates |
| **Failed update installations** | Device and update pairs in state failed | `/patches/summary` | asset_patches | failed | patch.view | patch | no | AVAILABLE | /modules/patch?tab=deployments |
| **Licensed products covered** | Products that need a licence and have enough, of those that can be measured | `/executive` | sam_products, sam_licenses, software_inventory | kpis.license_compliance | licenses.view | licenses | daily | AVAILABLE | /modules/licenses?tab=products |
| **Licences ending soon** | Active licences that end within the configured days | `/sam/summary` | sam_licenses | detail.expiring30 | licenses.view | licenses | no | AVAILABLE | /modules/licenses?tab=licenses&filter=expiring |
| **Products short of licences or unlicensed** | Use above entitlement, or in use without any licence | `/sam/summary` | sam_products, sam_licenses | shortfall + unlicensed | licenses.view | licenses | no | AVAILABLE | /modules/licenses?tab=products&status=issues |
| **Assets by category, operating system, department, location** | Active devices per value | `/dashboard/overview` | assets, departments, locations | byCategory, byOs, byDepartment, byLocation | assets.view | dashboards | no | AVAILABLE | /assets?facet=… |
| **Lifecycle stages** | IT assets per lifecycle stage | `/lifecycle/summary` | v_asset_lifecycle | stages | lifecycle.view | lifecycle | no | AVAILABLE | /lifecycle?tab=assets&stage=… |
| **Asset growth, 30 days** | Active devices per day, rebuilt from the recorded first-seen and retirement dates | `/dashboard/overview` | assets | trend | assets.view | dashboards | 30 days | AVAILABLE | – |
| **Asset growth, longer periods** | Growth over months or years | – | assets | The API returns 30 days; deleted or merged devices leave no trace | assets.view | dashboards | no | REQUIRES API | – |
| **Recent activity** | New devices, inventory changes, console actions and scans, newest first | `/reconciliation/lists/new, /inventory/changes, /activity, /discovery/scans` | assets, asset_changes, asset_actions, discovery_scans | Merged by time | assets.view, activity.view | inventory, discovery | events | DERIVABLE | the record |
| **Administrative activity** | Audit entries | `/audit` | audit_events | Newest entries | audit.view | none | events | AVAILABLE | /audit |

### IT Operations Dashboard

| Metric | Definition | Source API | Tables | Calculation | Permission | Module checked | History | Class | Drill-down |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **Agents registered, online, not online, unhealthy** | Agent Management definitions (unhealthy: inventory does not arrive or the certificate lapses) | `/agents/summary` | agent_registrations | registered, online, offline, unhealthy | assets.view | permission only | no | AVAILABLE | /agents |
| **Agent versions** | Active agents per version; the newest version on the server is marked | `/agents/summary` | agent_registrations | versions[] | assets.view | permission only | no | AVAILABLE | /agents |
| **Outdated agents** | Active agents with an older version than the server offers | `/agents/summary` | agent_registrations | outdated | assets.view | permission only | no | AVAILABLE | /agents |
| **How assets are inventoried** | Agent, agentless, or discovered only | `/dashboard/overview` | assets, agent_registrations | coverage | assets.view | dashboards | no | AVAILABLE | /assets?facet=coverage&value=… |
| **Inventory synchronisation** | Synced, due, stale, failed, queued or never, by the agent’s own inventory interval | `/agents/summary` | agent_registrations | sync | assets.view | permission only | no | AVAILABLE | /agents |
| **Device types, manufacturers, processors, cores, memory, disk size, free space** | Active devices with hardware inventory, per value | `/dashboard/overview` | hardware_inventory, asset_inventory_documents | byType, byManufacturer, cpu, cores, ram, disk, free | assets.view | dashboards | no | AVAILABLE | /assets?facet=… |
| **Devices without hardware information** | Active devices whose inventory has not succeeded | `/dashboard/overview` | assets | kpi.assets − kpi.inventoried | assets.view | dashboards | no | DERIVABLE | /assets?inventory=missing |
| **Devices with less than 10 % free space** | Any volume below 10 % | `/dashboard/overview` | asset_inventory_documents | kpi.lowDisk | assets.view | dashboards | no | AVAILABLE | /assets?facet=free&value=… |
| **Hardware refresh due** | Past the refresh age, or the operating system is out of support | `/lifecycle/summary` | v_asset_lifecycle | refreshDue | lifecycle.view | lifecycle | daily | AVAILABLE | /lifecycle?tab=refresh |
| **Most installed software** | Titles by number of devices | `/inventory/software` | software_inventory | installs | assets.view | permission only | no | AVAILABLE | /software?q=… |
| **Software changes** | Applications installed, removed and updated in the period | `/inventory/changes/summary` | asset_changes | kpi; trend per day | assets.view | permission only | 365 days | AVAILABLE | /software?tab=changes |
| **Recently installed software** | Latest installations found between two inventories | `/inventory/changes` | asset_changes | kind=software, change=installed | assets.view | permission only | 365 days | AVAILABLE | /software?q=… |
| **Software deployments** | Open deployments; failed in the last 7 days; result per job | `/deployment/summary, /deployment/jobs` | asset_actions, deployment_jobs | deploymentsOpen, deploymentsFailed7d; jobs | deploy.view | deployment | jobs | AVAILABLE | /modules/deploy?tab=deployments |
| **Discovery runs** | Scans of the last 30 days | `/dashboard/overview, /discovery/scans` | discovery_scans | kpi.scans30; status of the latest 100 scans in the period | assets.view | discovery | scans | DERIVABLE | /discovery |
| **Successful and failed runs, last successful scan** | Scan status completed, completed with errors, or failed | `/discovery/scans` | discovery_scans | Counted from the latest 100 scans; marked when there are more | assets.view | discovery | scans | DERIVABLE | /discovery |
| **Scan results per address** | Inventoried, credential rejected, ports blocked …, 30 days | `/dashboard/overview` | scan_results | scanResults | assets.view | dashboards | 30 days | AVAILABLE | /discovery |
| **New devices** | First seen in the period | `/reconciliation/summary` | assets | counts.new (days) | assets.view | inventory | events | AVAILABLE | /reconciliation?list=new |
| **Discovery coverage** | Share of the network that is scanned | – | – | The size of the network to cover is not recorded anywhere | assets.view | discovery | no | REQUIRES DATA | – |
| **Script runs** | Succeeded and failed in 7 days | `/scripts/summary` | asset_actions | succeeded7d, failed7d | scripts.view | patch | no | AVAILABLE | /modules/scripts?tab=runs |
| **Device experience** | Average score; good, fair and poor devices | `/experience/summary` | device_experience | score, good, fair, poor | assets.view | inventory | 30 days | AVAILABLE | /experience?rating=… |

### Security & Compliance Dashboard

| Metric | Definition | Source API | Tables | Calculation | Permission | Module checked | History | Class | Drill-down |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **Open findings by severity** | Open or in progress, on active devices | `/vulnerabilities/overview` | vuln_findings, vuln_cves | bySeverity; kpi.open | vuln.view | vulnerability | 30 days | AVAILABLE | /vulnerabilities?tab=findings&severity=… |
| **Known exploited** | Open findings listed by CISA KEV or marked exploited by Microsoft | `/vulnerabilities/overview` | vuln_findings, vuln_cves | kpi.exploited | vuln.view | vulnerability | no | AVAILABLE | /vulnerabilities?tab=findings&kev=true |
| **Overdue findings** | Open findings past their due date | `/vulnerabilities/overview` | vuln_findings | kpi.overdue | vuln.view | vulnerability | no | AVAILABLE | /vulnerabilities?tab=findings&overdue=true |
| **Resolved findings** | Fixed in the last 30 days, also on devices retired since | `/vulnerabilities/overview` | vuln_findings | kpi.fixed30 | vuln.view | vulnerability | 30 days | AVAILABLE | /vulnerabilities?tab=findings&status=fixed |
| **Findings over time** | Opened, fixed and open findings per day | `/vulnerabilities/overview` | vuln_findings | trend | vuln.view | vulnerability | 30 days | AVAILABLE | – |
| **Age of open findings** | Time since first seen | `/vulnerabilities/overview` | vuln_findings | aging | vuln.view | vulnerability | no | AVAILABLE | /vulnerabilities?tab=findings&sort=age |
| **Fixed on time** | Share of the findings fixed in 90 days before their due date | `/executive` | vuln_findings | kpis.vuln_sla (empty when nothing was fixed) | vuln.view | vulnerability | daily | AVAILABLE | /vulnerabilities |
| **Compliant devices** | Assessed devices that fail no high-severity check of the default baseline | `/security/overview` | sec_scores | kpi.compliant | security.view | configuration | daily | AVAILABLE | /security?tab=devices |
| **Non-compliant devices** | Assessed devices that fail at least one high-severity check | `/security/overview` | sec_scores | kpi.devices − kpi.notAssessed − kpi.compliant | security.view | configuration | no | DERIVABLE | /security?tab=devices |
| **Not assessed** | Devices in the baseline without a score | `/security/overview` | sec_scores | kpi.notAssessed | security.view | configuration | no | AVAILABLE | /security?tab=devices |
| **Score bands, most failed checks** | Devices per score band; checks by failing devices | `/security/overview` | sec_scores, sec_results | distribution, topFailing | security.view | configuration | no | AVAILABLE | /security?tab=checks&rule=… |
| **System drives protected by BitLocker** | Protected, encrypting, not protected, of the devices that report | `/security-pack/bitlocker` | bitlocker_volumes | protected, encrypting, unprotected | bitlocker.view | securitypack | no | AVAILABLE | /security-pack/bitlocker |
| **BitLocker not reported** | Devices with a capable agent that have not reported a system drive | `/security-pack/bitlocker` | bitlocker_volumes, agent_registrations | devices − reporting | bitlocker.view | securitypack | no | DERIVABLE | /security-pack/bitlocker |
| **Protected drives without a stored recovery key** | Protection on, no current key in Zentriq | `/security-pack/bitlocker` | bitlocker_volumes, bitlocker_keys | withoutKey | bitlocker.view | securitypack | no | AVAILABLE | /security-pack/bitlocker |
| **Windows security controls** | Encryption, firewall, Secure Boot, TPM, antivirus: on, off, unknown | `/dashboard/overview` | asset_inventory_documents | posture | assets.view | dashboards | no | AVAILABLE | /assets?facet=… |
| **Endpoint privilege** | Administrators to remove, pending requests, active grants, elevations in 7 days | `/security-pack/privilege` | device_local_admins, epm_* | toRemove, pending, grants, elevations | privilege.view | securitypack | no | AVAILABLE | /security-pack/privilege?tab=… |
| **Privilege risk score** | One score for privilege risk | – | – | No approved definition; the brief excludes it | privilege.view | securitypack | no | NOT APPLICABLE | – |
| **USB policy** | Mode for all devices and number of group policies | `/security-pack/usb` | secpack_policies | policies | devicecontrol.view | securitypack | no | AVAILABLE | /security-pack/usb?tab=policy |
| **USB devices, blocked attempts, allowed devices** | Seen in 30 days; blocked in 7 days; exceptions | `/security-pack/usb` | usb_devices, usb_events, usb_allowed | usbDevices, blocked, allowed | devicecontrol.view | securitypack | no | AVAILABLE | /security-pack/usb |
| **Devices with USB control on and off** | Devices per effective USB policy | – | secpack_policies, device_groups | The API returns policies, not the number of devices each one covers | devicecontrol.view | securitypack | no | REQUIRES API | – |
| **Patch compliance and urgent updates** | As on the Executive Dashboard | `/executive, /patches/summary` | asset_patches | as above | patch.view | patch | daily | AVAILABLE | /modules/patch |

### Asset Intelligence Dashboard

| Metric | Definition | Source API | Tables | Calculation | Permission | Module checked | History | Class | Drill-down |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| **IT assets by class and stage, book value** | Lifecycle view: every IT asset that is not disposed | `/lifecycle/summary` | v_asset_lifecycle | byClass, stages, bookValue, withCost | lifecycle.view | lifecycle | no | AVAILABLE | /lifecycle?tab=assets&stage=… |
| **Ownership** | Laptops, desktops and mobiles in use without an assigned person | `/lifecycle/summary` | v_asset_lifecycle | unassigned | lifecycle.view | lifecycle | no | AVAILABLE | /lifecycle?tab=assets |
| **Warranty** | Ended, within 30 days, 31–90 days, later, unknown, for assets in use or in stock | `/lifecycle/warranty/expiry` | v_asset_lifecycle | expired, d30, d90, d365, later, unknown | lifecycle.view | lifecycle | no | AVAILABLE | /lifecycle?tab=assets&warranty=… |
| **Departments and locations** | Active devices per department and location | `/dashboard/overview` | assets | byDepartment, byLocation | assets.view | dashboards | no | AVAILABLE | /assets?facet=… |
| **Records to review** | Possible duplicates and identity conflicts that wait for a decision | `/reconciliation/summary` | asset_identity_reviews | counts.duplicates | assets.view | inventory | no | AVAILABLE | /reconciliation |
| **Unidentified devices** | Unknown type, or no name, inventory or identifier | `/reconciliation/summary` | assets, asset_identifiers | counts.unknown | assets.view | inventory | no | AVAILABLE | /reconciliation?list=unknown |
| **Stale records** | Not seen, or no inventory, for 14 days | `/reconciliation/summary` | assets | counts.stale | assets.view | inventory | no | AVAILABLE | /reconciliation?list=stale |
| **Record quality** | Identification, completeness and freshness: high, medium, low | `/reconciliation/summary` | assets, asset_identifiers | scores | assets.view | inventory | no | AVAILABLE | /reconciliation |
| **Matched and unmatched records** | Records matched by reconciliation | – | assets | The resolver matches at intake and stores no count of matches | assets.view | inventory | no | REQUIRES API | – |
| **Applications, categories** | Titles and devices per software category | `/inventory/software/categories` | software_inventory | products, devices | assets.view | permission only | no | AVAILABLE | /software |
| **Software list with filters** | Titles, devices and versions, filtered by department, location and platform | `/inventory/software` | software_inventory | installs, versions, total | assets.view | permission only | no | AVAILABLE | /software?q=… |
| **Publishers** | Titles and installations per publisher | `/reports/run (software titles)` | software_inventory | Group by publisher, in the existing report engine | reports.view, assets.view | reports | no | DERIVABLE | /reports/new?dataset=software_titles |
| **Software inventory trend** | Titles over time | – | software_inventory | Only changes are kept, not the number of titles per day | assets.view | inventory | changes only | REQUIRES DATA | – |
| **Duplicate software records** | The same application under several names | – | software_inventory | No rule decides which names are the same product | assets.view | inventory | no | REQUIRES DATA | – |
| **Licence position** | Products: covered, over-licensed, short, unlicensed, not measured | `/sam/summary` | sam_products, sam_licenses | compliant, overLicensed, shortfall, unlicensed, notMeasured | licenses.view | licenses | daily | AVAILABLE | /modules/licenses?tab=products&status=… |
| **Licences owned, used, unused** | Per product with a limited and measured entitlement | `/sam/products` | sam_products, sam_licenses, sam_allocations | entitled, consumed, unused | licenses.view | licenses | no | AVAILABLE | /modules/licenses/products/… |
| **Licence utilisation** | Used ÷ owned, per product. No total, because products count devices, users or cores | `/sam/products` | as above | consumed ÷ entitled | licenses.view | licenses | no | DERIVABLE | /modules/licenses/products/… |
| **Microsoft 365 licences** | Assigned and available | `/sam/summary` | sam_cloud_skus | cloudAssigned, cloudAvailable | licenses.view | licenses | no | AVAILABLE | /modules/licenses?tab=cloud |
| **SaaS applications** | In the catalogue, in use in 30 days, unsanctioned in use, to review | `/webapps/summary` | webapps, webapp_usage | apps, inUse30d, unsanctionedInUse, byStatus | webapps.view | webapps | 30 days | AVAILABLE | /modules/webapps?tab=apps |
| **SaaS accounts** | Accounts; of people who left; inactive | `/webapps/summary` | webapp_accounts | accounts, orphaned, inactive | webapps.view | webapps | no | AVAILABLE | /modules/webapps?tab=accounts&filter=… |
| **SaaS usage** | Users and devices per application in 30 days, when web discovery is on | `/webapps/summary` | webapp_usage | top; discovery | webapps.view | webapps | 30 days | AVAILABLE | /modules/webapps/… |
| **SaaS owners** | Applications per owner | – | webapps | The owner is stored per application; no summary | webapps.view | webapps | no | REQUIRES API | – |
| **AI applications** | Detected AI applications and devices that have them | `/ai/summary` | ai_detections | applications, endpoints, running | assets.view | inventory | no | AVAILABLE | /ai-tools |

## 6. Filters

| Filter | Support in the existing APIs | Decision |
| --- | --- | --- |
| Period (7, 30, 90 days) | software and hardware changes, reconciliation | Used on IT Operations for these figures |
| Department, location, platform | software list | Used on Asset Intelligence for the software list |
| Department, location, type, operating system for all figures | not in `/dashboard/overview` and the module summaries | Requires API. Filtering in the browser would give wrong totals |

## 7. Backend proposal (not implemented; needs approval)

| No. | Proposal | Gives | Size |
| --- | --- | --- | --- |
| 1 | `department`, `location`, `category`, `os` as optional parameters of `GET /dashboard/overview` | Filters for all asset figures | Medium |
| 2 | `GET /dashboard/attention`: number of different devices with a problem, by reason | Devices requiring security attention | Medium |
| 3 | Number of devices for each policy in `/security-pack/usb` | USB control on and off | Small |
| 4 | Daily figures of total, managed and retired assets in `kpi_snapshots` | Growth over months and years | Small; history starts on the day it is added |
| 5 | Correct Other in the device list for departments and locations | Link for Other | Small |
| 6 | Owner summary in `/webapps/summary` | SaaS owners | Small |
| 7 | Counter of automatic matches in reconciliation | Matched records | Medium |

Numbers 1, 2, 3, 5 and 6 need no new table. Number 4 uses the existing table `kpi_snapshots`. Number 7 needs a schema change.

## 8. Implementation sequence

1. Shared parts: metric definitions, one request for each API, KPI card, chart card, states.
2. Executive Dashboard, checked against the module APIs of a real server.
3. IT Operations, Security & Compliance, Asset Intelligence.
4. Permissions, licences, limited users, widths, themes, accessibility, performance.
5. Report.
