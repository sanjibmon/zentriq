# Dashboard APIs, phase 3.1: checks on a real server

All checks passed.

## Filter by location (administrator) against a role limited to that location (row-level security)

| API | Result |
|---|---|
| `/dashboard/overview` | PASS |
| `/executive` | PASS |
| `/agents/summary` | PASS |
| `/agents` | PASS |
| `/reconciliation/summary?days=30` | PASS |
| `/reconciliation/lists/new?days=30&limit=1000` | PASS |
| `/reconciliation/lists/stale?limit=1000` | PASS |
| `/reconciliation/lists/unknown?limit=1000` | PASS |
| `/inventory/changes/summary?days=90` | PASS |
| `/inventory/changes?days=90&pageSize=200` | PASS |
| `/inventory/software?pageSize=200` | PASS |
| `/inventory/software/categories` | PASS |
| `/inventory/hardware?pageSize=200` | PASS |
| `/experience/summary` | PASS |
| `/experience/devices` | PASS |
| `/ai/summary` | PASS |
| `/ai/history` | PASS |
| `/ai/packages` | PASS |
| `/security/rules` | PASS |
| `/ai/detections?pageSize=200` | PASS |
| `/vulnerabilities/overview` | PASS |
| `/vulnerabilities/findings?pageSize=200` | PASS |
| `/vulnerabilities/findings?status=accepted&pageSize=200` | PASS |
| `/security/overview` | PASS |
| `/security/devices?pageSize=200` | PASS |
| `/patches/summary` | PASS |
| `/patches/devices` | PASS |
| `/scripts/summary` | PASS |
| `/deployment/summary` | PASS |
| `/security-pack/privilege` | PASS |
| `/security-pack/privilege/admins` | PASS |
| `/security-pack/privilege/requests` | PASS |
| `/security-pack/bitlocker` | PASS |
| `/security-pack/bitlocker/volumes` | PASS |
| `/security-pack/usb` | PASS |
| `/security-pack/usb/devices` | PASS |
| `/security-pack/usb/events?days=90` | PASS |
| `/lifecycle/summary` | PASS |
| `/lifecycle/assets?pageSize=200` | PASS |
| `/lifecycle/refresh` | PASS |
| `/lifecycle/warranty/expiry` | PASS |
| `/assets?pageSize=200` | PASS |
| `/activity?pageSize=200` | PASS |
| `/dashboard/security-problems` | PASS |

## Filters together

144 of 144 combinations of department, location, category and operating system give the number of devices that SQL counts: in the figure, in the device list and as the sum of each chart. PASS

A user limited to Example North who filters by Example HQ sees 0 devices. PASS

## Largest values and Other

| Filter | Chart | Value | Chart | List | Result |
|---|---|---|---|---|---|
| none | department | Other (sum of the smaller ones) | 99 | 99 | PASS |
| none | department | Other | 35 | 35 | PASS |
| none | department | Unassigned | 33 | 33 | PASS |
| none | location | Unassigned | 30 | 30 | PASS |
| none | location | Other | 14 | 14 | PASS |
| none | os | Other | 39 | 39 | PASS |
| windows | department | Other (sum of the smaller ones) | 60 | 60 | PASS |
| windows | department | Other | 27 | 27 | PASS |
| windows | department | Unassigned | 23 | 23 | PASS |
| windows | location | Unassigned | 20 | 20 | PASS |
| windows | location | Other | 10 | 10 | PASS |
| e86bd1ba-d00e-4997-a | department | Other | 31 | 31 | PASS |
| e86bd1ba-d00e-4997-a | department | Unassigned | 4 | 4 | PASS |
| e86bd1ba-d00e-4997-a | os | Other | 9 | 9 | PASS |

The department that is called Other has 35 devices in the database; its list has 35. PASS
Without a department: 33 in the database, 33 in the list. PASS

## Devices with a security problem

| Filter | Reason | Figure | List | SQL | Result |
|---|---|---|---|---|---|
| none | Critical vulnerability | 115 | 115 | 115 | PASS |
| none | High vulnerability | 113 | 113 | 113 | PASS |
| none | Known exploited vulnerability | 37 | 37 | 37 | PASS |
| none | Failed high-severity check | 135 | 135 | 135 | PASS |
| none | Missing security update | 52 | 52 | 52 | PASS |
| none | Disk encryption off | 59 | 59 | 59 | PASS |
| none | Firewall off | 2 | 2 | 2 | PASS |
| none | Antivirus not active | 6 | 6 | 6 | PASS |
| none | Administrator to remove | 25 | 25 | 25 | PASS |
| none | Different devices in total | 248 | 248 | 248 | PASS |
| Windows 11 Pro, Example North | Critical vulnerability | 31 | 31 | 31 | PASS |
| Windows 11 Pro, Example North | High vulnerability | 20 | 20 | 20 | PASS |
| Windows 11 Pro, Example North | Known exploited vulnerability | 11 | 11 | 11 | PASS |
| Windows 11 Pro, Example North | Failed high-severity check | 55 | 55 | 55 | PASS |
| Windows 11 Pro, Example North | Missing security update | 0 | 0 | 0 | PASS |
| Windows 11 Pro, Example North | Disk encryption off | 10 | 10 | 10 | PASS |
| Windows 11 Pro, Example North | Firewall off | 0 | 0 | 0 | PASS |
| Windows 11 Pro, Example North | Antivirus not active | 2 | 2 | 2 | PASS |
| Windows 11 Pro, Example North | Administrator to remove | 0 | 0 | 0 | PASS |
| Windows 11 Pro, Example North | Different devices in total | 55 | 55 | 55 | PASS |

The reasons add up to 544, but only 248 different devices are affected, of 409. PASS

## USB policy coverage

| State | Figure | List | Result |
|---|---|---|---|
| enabled | 263 | 263 | PASS |
| disabled | 20 | 20 | PASS |
| notConfigured | 0 | 0 | PASS |
| audit | 238 | 238 | PASS |
| readonly | 15 | 15 | PASS |
| block | 10 | 10 | PASS |
| enforced | 13 | 13 | PASS |
| failed | 8 | 8 | PASS |
| unproven | 0 | 0 | PASS |
| monitoring | 189 | 189 | PASS |
| waiting | 53 | 53 | PASS |
| unsupported | 34 | 34 | PASS |

The states add up: 283 devices = enabled + disabled + not configured; 263 enabled = modes = reports. PASS
Devices in two groups get the strictest policy: block 10 (expected 10), read-only 15 (15), off 20 (20). PASS

## SaaS applications by owner

| Owner | Figure | List | Result |
|---|---|---|---|
| ana example | 6 | 6 | PASS |
| Ben Example | 2 | 2 | PASS |
| Cleo Example | 1 | 1 | PASS |
| Without an owner | 5 | 5 | PASS |

Owners and applications without one add up to 14; the module lists 14. PASS

## Rights and wrong values

| Case | Answer | Result |
|---|---|---|
| Filter without assets.view | 403 | PASS |
| The same address without a filter | 200 | PASS |
| Filter values without assets.view | 403 | PASS |
| Security problems, role with vulnerabilities only | ['vuln_critical', 'vuln_exploited', 'vuln_high'] | PASS |
| Security problems, role with the inventory only | ['antivirus', 'encryption', 'firewall'] | PASS |
| Security problems, role without any area | None | PASS |
| Device list of a reason outside the role | 403 | PASS |
| Device list by USB policy outside the role | 403 | PASS |
| Wrong department | 400 | PASS |
| Wrong category | 400 | PASS |
| Wrong reason | 400 | PASS |
| Wrong USB state | 400 | PASS |
| SQL in the operating system | 0 | PASS |
