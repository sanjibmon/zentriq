# Phase 3.1, milestone 1: closure report

2027-01-02. Branch `feature/phase-3.1-daily-asset-snapshot`. Not merged, not deployed.

**Result: closed.** All exit checks passed. Five defects were found during the closure and corrected (section 3). No critical lifecycle, migration or security problem is open.

## 1. State found at the start

Branch head `002bded`, working tree clean. The corrections proposed in the assessment were **not** implemented: retired and disposed devices came back 24 hours after the retirement even when they had never been switched off,
the lifecycle history could be changed and deleted, and the proof of disposal went with the device. They are implemented now, in `V0063`.

## 2. Exit checks

### Lifecycle

| Requirement | Result | Evidence |
| --- | --- | --- |
| Retired devices that go on reporting stay retired | Done | Database test over 10 simulated days; RA-01, RA-03, RA-21 |
| Away for at least 24 hours, then back: may be reactivated | Done | 23 hours: no. 24 hours: yes. RA-02, RA-05, RA-07, RA-14 |
| Disposed devices never come back by themselves | Done | By the same agent, a new agent and a scan; RA-19 |
| A person needs a reason, and it is audited | Done | `lifecycle.reactivate` with user, reason and the stage before, saved in the same transaction as the change |
| Licence checked before the return | Done | Agent, person, and two at the same time; RA-18 |
| New, reactivated, retired and removed are separate | Done | Events and `asset_inventory_movements`, tested with every way in and out |

**How "away" is decided.** Every contact counts: check-in, live connection, inventory and scan. The setting is 24 to 8,760 hours; less than 24 has no effect. Times in which Zentriq itself was not running are noted (`service_outages`) and do not
count. A scan alone does not bring a retired device back, because rare scans cannot tell whether it was away. It raises the alert.

### Historical evidence

| Requirement | Result | Evidence |
| --- | --- | --- |
| History protected from changes and deletion | Done | Refused for the application, for limited users and for the database owner |
| Certificates and disposal evidence preserved | Done | A disposed device cannot be deleted (409). Earlier details stay in the history when they are corrected or a device is disposed a second time |
| History protected in merges | Done | Every entry stays unchanged, moves with the device and keeps its origin, also over two merges |
| No unapproved retention or deletion | Done | Nothing deletes the history. See the note |

**Note:** the history now also stays when a device is deleted, with the names of custodians in it. Before, it was deleted with the device. This follows from protecting it, but makes the decision about its retention
([TD-10](technical-debt.md)) more important.

### Security

| Check | Result |
| --- | --- |
| Row level security on all tables with devices, including the new ones | Passed |
| Limited users: history only of their devices, none of deleted devices | Passed |
| Limited users: audit log | **Was open, now closed.** With *View audit logs* they saw the whole log. Now they see only their own entries; archives and retention settings are closed to them |
| Limited users: merging devices of others has no effect | Passed |
| Protected functions cannot be used through a table of one's own | Passed |
| Hash chain of the audit log | Unbroken, also with entries of limited users |
| Authentication, licence and permission identifiers | Not changed |

Zentriq is installed once for each organisation. "Tenant isolation" therefore means the isolation of users limited to part of the devices.

## 3. Defects found and corrected

| Defect | Found by | Correction |
| --- | --- | --- |
| Two agents that reported a new device at the same moment created **two records** (five with five reports at once). Older than this phase | RA-15 | One observation of the same hardware at a time |
| An agent without any network route ended its search for the server with an internal error: the inventory was not kept and the outage not recorded. Older than this phase, Linux, macOS and Windows | RA-12 | The socket is bound before use |
| Limited users could read the whole audit log. Older than this phase | Assessment | Row level security on `audit_events` |
| A disposed device that was away a second time was not reported again | Database test | Every return is a new report |
| A person could bring retired devices back without a licence check, on the device page, in bulk and by upload. Older than this phase | Review | The licence is checked on the device page. Returns in bulk and by upload are refused |

## 4. Changed behaviour for administrators

- *Asset Lifecycle › Settings*: the waiting time is at least 24 hours and means absence, not time since the retirement.
- A retired device can go directly to *In use*. A disposed device has the button *Back in service*. Both need a reason.
- Retired devices can no longer be brought back in bulk or by upload.
- Disposed devices cannot be deleted.

## 5. Tests

Final run: [CI 53203522566](https://github.com/sanjibmon/zentriq/actions/runs/53203522566), commit `e3bd6ef`. All jobs green. The same commit contains milestone 2.

| Suite | Passed | Failed | Skipped or not available |
| --- | --- | --- | --- |
| Server, unit and database | 768 | 0 | 0 |
| Licence server | 14 | 0 | 0 |
| Console | 265 | 0 | 0 |
| Console in a browser, dashboard API, lifecycle on the real API | All | 0 | 0 |
| macOS agent: packages and smoke test | 10 | 0 | No lifecycle scenarios on macOS |
| Lifecycle, evidence, snapshots and scope on PostgreSQL 14.25, 16, 17.12 and 18.7 | 66 on each | 0 | 0 |
| **Real agents, Linux** (CI) | 20 | 0 | RA-20: needs the installation of an earlier release |
| **Real agents, Linux** (closed test machine) | 21, with RA-20 | 0 | 0 |
| **Real agents, Windows** (CI) | 12 | 0 | 9: RA-08 to RA-12, RA-14 to RA-16 and RA-20 |

Each important rule was also removed on purpose, to see that a test notices it: 35 rules of both milestones, 35 noticed. One of them only after a test was added (number of findings without CVE data).

### The 20 approved scenarios

| No. | Scenario | Linux | Windows |
| --- | --- | --- | --- |
| RA-01 | Retire a device, its agent continues | Passed | Passed |
| RA-02 | Agent off and on again after the waiting time | Passed | Passed |
| RA-03 | Agent never stopped, a week after the retirement | Passed | Passed |
| RA-04 | Agent continues after the reactivation | Passed | Passed |
| RA-05 | Retired and back, twice | Passed | Passed |
| RA-06 | Agent installed again, device in use | Passed | Passed |
| RA-07 | The same, retired device | Passed | Passed |
| RA-08 | Operating system reinstalled, other name | Passed | Not available |
| RA-09 | Other network card, other address | Passed | Not available |
| RA-10 | Other mainboard | Passed | Not available |
| RA-11 | Device copied with its agent | Passed | Not available |
| RA-12 | Network cut during an inventory | Passed, after a correction | Not available |
| RA-13 | Server off for 60 hours | Passed | Passed |
| RA-14 | Network cut for longer than the waiting time | Passed | Not available |
| RA-15 | Two agents enrol at the same time | Passed, after a correction | Not available |
| RA-16 | Agent and scan at the same time | Passed | Not available |
| RA-17 | Device deleted, its agent continues | Passed | Passed |
| RA-18 | Licence full | Passed | Passed |
| RA-19 | Device disposed, its agent continues | Passed | Passed |
| RA-20 | Update from release 185 | Passed | Not available |
| RA-21 | Live connection, retired while connected (added) | Passed | Passed |

### Limits of these tests

- **Hours were simulated.** The time of the last contact was set back in the test database. Nobody waited for 24 real hours.
- **Hardware was simulated** on Linux: serial number, UUID and network cards of the test devices are invented. The agent is the unchanged product.
- **Not available on Windows:** these scenarios need a second Windows device or other hardware. The rules are on the server and are the same for both, but the correction of RA-12 is in both agents and was seen working on Linux only.
- **RA-20:** one attempt ended with *no answer within 45 seconds* from the **old** release 185 server. It did not happen again, and the cause is not known.
- **Order of work:** programming of milestone 2 began while the last test run of milestone 1 was still finishing. Its one failure was in a test script: it brought devices back in an inventory that was already over its trial licence.

## 6. Recorded as technical debt

| No. | Subject |
| --- | --- |
| [TD-1](technical-debt.md) | Restoring backups of older versions |
| [TD-5](technical-debt.md) | Index for `sec_scores` |
| [TD-7](technical-debt.md) | Broader legal holds |
| [TD-8](technical-debt.md) | Duplicates from older versions |
| [TD-9](technical-debt.md) | Identity of deleted devices |
| [TD-10](technical-debt.md) | Retention of the lifecycle history |

TD-6 (protection of custody and disposal evidence) is solved.
