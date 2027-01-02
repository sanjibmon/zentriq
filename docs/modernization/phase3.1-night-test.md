# Phase 3.1: Windows night test of the daily snapshots

Approved on 2027-01-02. Unpublished test build, own database, invented devices. No release, no merge, no customer data.

## 1. Two environments

| | A: fresh Windows machines at GitHub | B: one virtual machine, several nights |
| --- | --- | --- |
| System | Windows Server 2022 or 2025, new for every night | Windows Server 2022 or 2025, or Windows 11, empty |
| Product | The real installer, real services, PostgreSQL 17 | The same file |
| Midnight | Real, Asia/Kolkata | Real, Asia/Kolkata |
| Several nights | The database is carried to the next night | The same machine runs all the time |
| **Restart of Windows** | **Not possible** | Yes |
| Long-term behaviour (memory, handles) | About 2 hours for each night | 3 to 5 days |
| Counts as the approved test | **No, additional evidence** | **Yes** |

Both use the same kit, `tests/night`. It refuses a physical computer and a machine with Zentriq or PostgreSQL 17 on it.

**The repository is public.** Build results can be downloaded by every GitHub user. Therefore the installer leaves the build only encrypted. The key is not in the repository.

## 2. Plan

| Night | Scenario | A | B |
| --- | --- | --- | --- |
| 1 | Undisturbed. In B also a restart of Windows at noon | Yes | Yes |
| 2 | B: Windows restarts one minute before midnight. A: database, API and Worker are off from 23:58 to 00:01 | Yes | Yes |
| 3 | Three attempts fail; then the Worker is killed while it writes | Yes | Yes |
| 4 | Worker off from 23:50 to 06:00: recorded late | Rehearsal | Yes |
| 5 | Worker off from 23:50 to 12:10: missed, then recovered | Rehearsal | Yes |

Every night also:

| Subject of the order | Check |
| --- | --- |
| Automatic start and restart | Worker and API are killed; Windows must start them again |
| Time zone | Found by the Worker itself from *India Standard Time*; each date ends at midnight of Asia/Kolkata |
| Schedule | Recorded 2 to 15 minutes after midnight |
| No duplicates | One record and one succeeded job for each date, also after starting by hand and another restart |
| Figures | Before midnight one device is added, one retired and one brought back. The snapshot must show exactly this |
| Unchangeable | 8 attempts to change or delete, as application, owner and limited user. All earlier dates are compared by checksum every night |
| Retention and legal hold | Two invented dates of 1,200 days ago, one under a hold: the Worker must delete the other one only |
| Logs, resources | Errors outside the disturbances made on purpose; end of services in the Windows event log; memory, handles, processor, disk every 5 minutes |

## 3. Setting up the virtual machine (B)

**Decided on 2027-01-02:** the existing VMware machine is used. We recommend a full copy of it, so that the installation in use is not touched: **[Night test on the existing machine](phase3.1-night-test-existing-vm.md)**, with survey, backup,
snapshot and recovery. Downloading, checking, installing and daily reports: [Setup guide](phase3.1-night-test-setup.md).

### Points of the order and how they are shown

| Point | Shown by |
| --- | --- |
| A Automatic start of the Worker | Start of Windows at noon and at midnight without sign-in; killed Worker every night |
| B Recovery after a restart of Windows | Nights 1 and 2. Night 2 restarts one minute before midnight |
| C Daily schedule | Every night |
| D No duplicates | Every night, also after starting by hand and after another start of the Worker |
| E Asia/Kolkata | Found by the Worker itself; limits of every date |
| F Interrupted jobs | Night 3: three failures, then killed while writing. Nights 4 and 5: off over midnight |
| G Database integrity | Every night: PostgreSQL's own check of tables and indexes, sums of every date, hash chain of the audit log |
| H Unchangeable | Every night: 8 attempts to change, and all earlier dates by checksum |
| I Retention and legal hold | Every night |
| J Handles and resources | Samples every 5 minutes; rule in the setup guide, fixed before the test |
| K Logs, memory, processor, disk | Every night, in each report |
| L No unexpected error | Every night, with unplanned restarts and pauses of the machine |

## 4. Results

See [section 5](#5-log) for the nights that have run. A night that is not listed has not run.

## 5. Log

### Rehearsals, 2027-01-02

With the next full hour as midnight, or for the missed date a midnight 13 hours ago. **These are not nights.** Installer `1.1.1.65001`, SHA-256 `A238F27F1A83926189C7C1BC58B7CE7A9E7A79FDC7975E6F30B52CFE1F5C7800`, product code of commit `e3bd6ef`.

| Scenario | Passed | Failed | Main values |
| --- | --- | --- | --- |
| Undisturbed | 27 | 1, check wrong | Recorded 120 s after midnight, 1 attempt |
| Database, API and Worker off over midnight | 28 | 1, check wrong | Recorded 121 s after midnight |
| Three failures, then killed while writing | 31 | 1, check wrong | 5 attempts, complete after 819 s, nothing half-finished |
| Worker off over midnight | 28 | 1, check wrong | Recorded as original, 30 s after the start |
| Missed, recovered | 24 | 0 | Marked *RECOVERED* |
| Unattended as SYSTEM, interrupted and resumed | 22 | 1, check wrong | Went on after the interruption |
| Hand-over of the database to a new machine | 11 | 0 | Recorded date unchanged |

**The failed check** was the same one each time, and wrong in the kit: it expected the number of vulnerabilities to be unknown. The machines had internet access, Zentriq had loaded and evaluated the data, and 0 was right. The check now compares with what was evaluated.
Repeated on the same day, unattended and complete to the end, with the checks added for points A to L: **no failed check.** The handle check gave no result, as intended, because the run was too short.

**Corrected in the kit:** this check, the new check of the sums, the hand-over with a single recorded date, and the number of the night in the report. No product change.

**Handles of the API, first indication:** they rose from 734 to 926 in 55 minutes. So a run of almost five hours without disturbance followed ([run](https://github.com/sanjibmon/zentriq/actions/runs/53248283501), Windows Server 2022): they go up and down between **640 and 821**, memory 90 to 97 MB. Worker: 656 to 722 handles, memory falling from 446 to 74 MB.
**No sign of a leak.** The official result stays **OPEN** until the five nights.

### Windows Server 2025, 2027-01-02

All six rehearsals and the unattended one passed: 226 checks, 0 failed. Acceptance, update and recovery: [go or no-go, section 2](phase3.1-go-no-go.md).

### Existing installation, 2027-01-02

On a Windows Server 2022 with the published release 188, empty inventory ([run](https://github.com/sanjibmon/zentriq/actions/runs/53268921428)):

| Step | Result |
| --- | --- |
| Survey | 2 lines to look at, both right; no file of Zentriq changed |
| Clean-up script on the original | Refused |
| Backup and deep check | Passed |
| Update from release 188 to the test build | Passed: database 61 to 64, all checks *OK* |
| Old backup restored over the updated database | **Not possible** (TD-1). The updated database stayed complete and working |
| Clean-up of a copy, then the kit | Passed. The other machine ID of a copy was simulated here |

### Nights

| Night | Environment | Result |
| --- | --- | --- |
| 1 to 3 | A | **Paused.** No night starts before your confirmation |
| 1 to 5 | B | **Not run. Waiting for your confirmation that the virtual machine is ready** |
