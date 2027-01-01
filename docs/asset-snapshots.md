# Daily asset snapshots

Once a day Zentriq records how the device inventory looked: how many devices, how many with an agent, how many are new, retired or removed, and the state of updates, vulnerabilities and encryption.
A recorded date never changes. This is the basis for history and trends.

There is no page in the console yet. Administrators use the [API](#api).

## How it works

```mermaid
flowchart LR
  subgraph Worker[Zentriq Worker service]
    H[Every minute:<br/>which dates are open?] --> Q[(Job queue)]
    Q --> R[Record the date]
  end
  T[Triggers on devices] --> E[(asset_inventory_events)]
  D[(Devices, agents, updates,<br/>vulnerabilities, scores)] --> R
  E --> R
  R --> S[(asset_snapshot_runs<br/>asset_daily_snapshots)]
  H -->|12 hours over| M[Missed: audit log<br/>and notification]
  A[Administrator, API] -->|time zone, retention,<br/>run, recover| S
  A --> Q
```

1. The reporting date ends at midnight in the **reporting time zone**.
2. Two minutes later the Worker records it. It uses the existing job queue and service; there is no additional service.
3. Devices are counted at that moment. New, reactivated, retired and removed devices are counted from the events of the date.
4. The figures and the completion are saved together, or not at all.

## Time zone

- **Setting:** `reporting.time_zone`, an international name such as `Asia/Kolkata`. Short names such as `IST` are refused, because the database reads `IST` as the time of Israel.
- **Default:** at its first start after the installation or update, the Worker writes the time zone of the server into the setting. Afterwards only the setting counts, also when the time zone of the server changes.
  If the server's zone has no international name, the setting is `UTC` and the administrators get a notification.
- **Change:** through the [API](#api), permission *System settings*, recorded in the audit log.
  - Recorded dates keep their time zone and their limits. Nothing is calculated again.
  - The running date is the first one in the new zone. It starts where the last one ended, so nothing is counted twice or lost. It is shorter or longer than usual and is marked `isTransition`.
  - It is refused while a date that has ended is not recorded yet (try again some minutes later), and when the zones are 24 hours or more apart.
- **Summer time:** the day of the change has 23 or 25 hours. Dates follow each other without gap or overlap, also where the clocks change at midnight.

## Schedule, late and missed dates

| Situation | What happens |
| --- | --- |
| Server on | Recorded about 2 to 3 minutes after midnight |
| Server off at midnight, on again within 12 hours | Recorded then. It is an original snapshot; `takenAt` shows the time |
| An attempt fails | Tried again after 30 seconds, 2, 8, 32 minutes and 2 hours |
| The Worker stops or crashes while recording | Nothing half-finished stays. The job is taken over after about one minute |
| All attempts failed | `snapshot.failed` in the audit log and a notification. An administrator can start it again with `POST /run` |
| **More than 12 hours after the end of the date** | **Missed.** `snapshot.missed` in the audit log and a notification. It is not recorded automatically |

Dates before the installation of this feature are not missed. They do not exist and are never invented.

## Recovery

An administrator can recover the **last 7 dates** that were missed.

- **Needed:** permission *System settings*, access to all devices, and a reason of 5 to 500 characters. The administrator, the time and the reason are stored with the date and in the audit log.
- **The result is marked `RECOVERED`** in every row, by the database itself. It can never pass for an original.
- **What it shows:** devices, agents, updates, vulnerabilities, scores and encryption as they are **at the recovery, not necessarily as they were on that date.** New, reactivated, retired and removed devices are those of the date itself, because
  they come from events with their time.
- A request is valid for 24 hours. After that it has to be made again.
- **Recorded dates are never overwritten,** neither originals nor recovered ones.

## Figures

State figures describe the moment in `takenAt`. **Null means not known, never zero.** Percentages are not stored; both parts are, so that sums over departments stay correct.

| Figure (API) | Definition | Source |
| --- | --- | --- |
| `totalAssets` | Active and retired records. Without merged and excluded ones | `assets.status` |
| `activeAssets` | In the active inventory, with items in stock and on order | `assets.status = 'active'` |
| `notDeployed`, `missing` | Of these: planned, on order or in stock; missing | `asset_lifecycle.stage` |
| `managedAssets` | Active, with at least one active agent | `agent_registrations` |
| `inventoriedAssets` | Active, last inventory successful | `assets.inventory_status` |
| `recentlySeenAssets` | Active, seen in the last 7 days by an agent, a scan or an inventory | `assets.last_seen_at`, last check-in |
| `newAssets` | First record of the device, on this date | Inventory events |
| `reactivatedAssets` | Retired or disposed before, active again. **Not new** | Inventory events |
| `retiredAssets` | Retired, disposed or replaced on this date | Inventory events |
| `removedAssets` | Merged, deleted or excluded on this date, also shown separately. **Not retired** | Inventory events |
| `retiredPopulation` | All retired and disposed records at that time. Not the number of retirements | `assets.status = 'retired'` |
| `patchCapable`, `patchScanned` | Agent can manage updates; of these, last scan successful | `agent_registrations`, `asset_patch_scans` |
| `patchCompliant` | Scanned, no critical or security update missing or failed. Null when nothing was scanned. Compliance = compliant ÷ scanned | `asset_patches`, `patches` |
| `vulnerabilityAssessable` | With a software inventory | `software_inventory` |
| `openFindings`, `devicesWithCriticalFindings` | Open or in progress. Null without loaded CVE data or before the first evaluation | `vuln_findings`, `vuln_cves` |
| `scoredDevices`, `scoreSum` | Default security baseline. Null before the first evaluation. Average = sum ÷ devices | `sec_scores` |
| `encryptionOn`, `encryptionOff`, `encryptionUnknown` | Windows devices with an inventory. Coverage = on ÷ all three | `asset_inventory_documents` |

- **Each device counts at most once per date** in the movements: its state before the first event is compared with the state after the last one. Retired and back on the same date is nothing.
- **Movements are null** for dates that began before the events were recorded (the date of the update).
- **Check:** active devices of the day before + new + reactivated - retired - removed = active devices. A difference is written to the log of the job. Usual cause: a change that was being saved at midnight.
- The patch, vulnerability and score definitions are those of the Executive Summary. `kpi_snapshots` is not used and not changed.

## Retention

- **1,100 days,** 90 to 3,650 with `retentionDays`. The Worker deletes older dates twice a day (`snapshot.purged` in the audit log).
- **Not deleted:** dates that are running or failed, and dates in the period of a legal hold or an exception on **all devices**. A hold on one device does not apply, because the figures name no device.
- The events themselves have their own retention of 400 days: [Log retention](log-retention.md). The daily figures do not need them any more.

## API

Internal, for administrators. Base: `/api/v1/asset-snapshots`. All addresses need the licence for *Inventory*, the permission *System settings* and access to all devices. Otherwise the answer is 401 or 403.

| Request | Purpose | Answer |
| --- | --- | --- |
| `GET /status` | Time zone, current date, last recorded date, open dates, counts | `state`: `up to date`, `waiting`, `running`, `failing` |
| `GET /runs?from=&to=&status=&page=&pageSize=` | History. `status`: `running`, `completed`, `failed`, `missed` | `items`, `total` |
| `GET /runs/{date}` | One date: run, sums over all devices, and a notice for recovered dates | 404 without a record |
| `GET /missing` | Missed dates, `recoverable`, `recoverableUntil`, `recoveryPending` | `items` |
| `POST /run` | Starts waiting dates now, also those whose attempts are used up. Only within the 12 hours | 202 with `jobId` |
| `POST /runs/{date}/recover` `{"reason": "..."}` | Recovery | 202 with `jobId` and the notice; 409 with the reason of a refusal |
| `PUT /settings` `{"timeZone": "Asia/Kolkata", "retentionDays": 1100}` | One or both | 200; 400 with the reason |

Example of `GET /runs/2027-01-01`, shortened:

```json
{ "run": { "day": "2027-01-01", "status": "completed", "classification": "ORIGINAL", "timeZone": "Asia/Kolkata", "takenAt": "2027-01-01T18:32:04Z", "attempts": 1, "devices": 412, "movementsKnown": true, "recovery": null },
  "figures": { "activeAssets": 412, "managedAssets": 377, "newAssets": 3, "reactivatedAssets": 1, "retiredAssets": 2, "removedAssets": 0, "openFindings": null },
  "notice": null }
```

## Security

- **Limited users** (part of the devices) have no access: not in the API, not in the database, also not with the permission *System settings*. The figures are sums over the whole organisation.
- **Personal data:** the figures contain none. A recovery stores the ID of the administrator and the reason.
- **Protection:** completed dates cannot be changed or deleted by the application. The database checks the limits of a date, the 12 hours, the 7 days, the reason and the sums itself.
- **Audit log:** `snapshot.missed`, `snapshot.failed`, `snapshot.run_request`, `snapshot.recovery_request`, `snapshot.recovery_denied`, `snapshot.recovered`, `snapshot.purged`, `settings.update`.

## Installation and update

- Nothing to install or configure. The update adds the tables; the Worker sets the time zone at its first start.
- **After the update:** check the time zone with `GET /status`. The first date is the date of the update itself. Its movements are null, because the events started in the middle of it.
- The Worker service must run. The server should be on around midnight, or within 12 hours after it.
- **Size:** about 50 MB for 1,100 dates with 121 combinations of department, location, category and system. It grows with the combinations, not with the devices.

## Troubleshooting

| Sign | Cause and remedy |
| --- | --- |
| `timeZone` is null in `/status` | The Worker has not started since the update. Start the service *ZentriqWorker* |
| `state` is `waiting` for more than some minutes | The Worker does not run, or other jobs occupy it. See *System › Jobs* |
| `state` is `failing` | `lastError` in `GET /runs/{date}` and the job. Correct the cause, for example a full disk, then `POST /run` |
| Notification *Daily asset snapshot missed* | The server or the Worker was off for more than 12 hours. Recover the date within 7 days if the figures at the recovery help you; otherwise leave it missed |
| Time zone change refused, *not finished yet* | A date is being recorded. Try again in some minutes, or after it is recorded or missed |
| Recovery refused | The answer says why: not missed, more than 7 days old, or no reason |
| `newAssets` is null | The date began before the events were recorded |
| `openFindings` is null | No CVE data loaded or no evaluation yet: *Vulnerabilities › Data sources* |
| Log: *device(s) are not explained by the movements* | A change around midnight. Repeated every day: devices are being changed directly in the database |
