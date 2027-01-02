# Phase 3.1: go or no-go before copying the existing VM

2027-01-02. **Nothing has been copied, started or changed on your computer.** Nothing is merged, rebased, deployed or published.

**Decisions of 2027-01-02, 16:23:** a **new small VM** instead of a copy; VMware Workstation Pro 26.0; the Patch Staging faults may be corrected. So the points about the copy below no longer apply. Your existing VM is not touched, and no survey, size report or backup is needed for the test.
**Decision of 19:04: start tonight.** GO under the conditions in the [guide, section 7](phase3.1-night-test-setup.md#7-install-and-start). Merge stays NO-GO until the five nights have passed.

## 1. Result (before these decisions)

| | Decision | Reason |
| --- | --- | --- |
| Windows Server 2025 | **GO for the night test** | Tested on real Windows Server 2025 machines, section 2. One fault found in **Patch Staging**, which is not part of this test. One open point about the PostgreSQL installer |
| Storage | **NO-GO yet** | `zentriq-vm-size.txt` is missing |
| Backup and recovery | **NO-GO yet** | The procedure is proven. Your own backup does not exist yet, or is not checked |
| Isolation | **GO as a design** | To be checked on the copy, before its network is connected |
| Test build | **GO** | Same installer in all tests, SHA-256 `A238F27F…5C7800` |
| **Copying the existing VM** | **NO-GO** | `zentriq-vm-size.txt`, `survey.md` and your approval are missing |
| **Five-night test** | **NO-GO** | As above |
| Merge | **NO-GO** | Five nights are missing |

## 2. Windows Server 2025

Your VM has Windows Server 2025. The earlier tests ran on 2022. These ran on **Windows Server 2025 Datacenter, build 26100**, with the same installer:

| Area | Result on Windows Server 2025 | Evidence |
| --- | --- | --- |
| Application, services, PostgreSQL 17.11: installation, sign-in, restart of the services, repair, backup, restore, removal | Passed | [Acceptance](https://github.com/sanjibmon/zentriq/actions/runs/53278401400): 103 passed, **3 failed**, 1 blocked, 13 not run |
| Agent: registration, inventory, deployment, updates, scripts, revocation | Passed, except Patch Staging below | The same run |
| Worker and nightly work | Passed: undisturbed, unattended, database stopped, failing work, late start, missed night | [Rehearsals](https://github.com/sanjibmon/zentriq/actions/runs/53278417027): 194 checks passed, 0 failed |
| The night test as in the VM (scheduled task, continues after an interruption) | Passed, 32 checks, 0 failed | [Run](https://github.com/sanjibmon/zentriq/actions/runs/53278411953) |
| Update from release 188, recovery | Passed, 17 of 17 | [Run](https://github.com/sanjibmon/zentriq/actions/runs/53280071975); the same on [2022](https://github.com/sanjibmon/zentriq/actions/runs/53280074189) |

The same acceptance on [Windows Server 2022](https://github.com/sanjibmon/zentriq/actions/runs/53278406715): 106 passed, 0 failed, 1 blocked, 13 not run. Blocked is the Linux agent, which needs a Linux on the test machine.

### The three failures on 2025

| Check | Cause | Kind |
| --- | --- | --- |
| T50, T112: Windows vulnerabilities | The invented vulnerability was only for Windows Server 2022, so a 2025 server was rightly not affected | Mistake in the test, corrected. In the repeated [run](https://github.com/sanjibmon/zentriq/actions/runs/53286078323) **both passed**; only T106 failed: 105 passed, 1 failed, 1 blocked |
| **T106: Patch Staging** | **Zentriq reports "installed and healthy" for an update that Windows did not install** | **Fault in the product**, [TD-14](technical-debt.md) |

While looking for the cause we found a second fault. On Windows **Server 2022**, Patch Staging cannot install `.msu` files at all ([TD-15](technical-debt.md)). The test there passed for the wrong reason: it expected a refusal, and got one, but not because the update did not fit.

**Both faults are in published releases since build 152 (2026-12-02). Phase 3.1 did not cause them and does not use this code.** They do not touch the night test. They are corrected in a separate branch, not released yet. Until then: for an update added *From the Catalog*, "installed" can be wrong on 2025. An update that the server needs stays listed as *missing*. The normal way (*Direct*) uses Windows Update and not this code.

### What the makers say

| Part | Statement | Meaning |
| --- | --- | --- |
| VMware Workstation | [Release notes of 17.6](https://docs.vmware.com/en/VMware-Workstation-Pro/17.6/rn/vmware-workstation-176-pro-release-notes/index.html): Windows Server 2025 is a new guest system | **Please check: *Help › About* should show 17.6 or newer** |
| .NET 10 | Microsoft offers [.NET 10 images for Windows Server 2025](https://github.com/dotnet/dotnet-docker/issues/6860). Zentriq brings .NET with it | Fits |
| **PostgreSQL 17** | The [download page](https://www.postgresql.org/download/windows/) lists its Windows installer as tested on **2022 and 2019**; 2025 is listed for version 18 | **Not confirmed by its maker.** Our tests passed, see above. Not a reason against the test. Before a release: decide whether to accept this or to plan version 18 |
| Zentriq | The [installation guide](../installation.md) names 2025 as supported. Until today, the automatic tests ran only on 2022 | Recommended: the release tests on both |

**Still not tested on 2025:** a restart of Windows, several days without interruption, and a Windows that is joined to a domain or hardened by your own rules. The first two are the purpose of the five nights. If your VM belongs to a domain, tell us.

## 3. Storage

The rule: **size of the VM folder + 40 GB**, on one drive.

| Folder of the VM | Needed on E | With 140 GB free |
| --- | --- | --- |
| 60 GB | 100 GB | Enough, 40 GB more than needed |
| 85 GB | 125 GB | Enough, 15 GB more than needed |
| 100 GB | 140 GB | Limit |
| More | | **Not enough** |

The 40 GB are: growth and snapshot of the copy 15, memory file 8, backup 2, reserve 15. We calculate again with your report before you copy anything.

## 4. Update trial: with invented data instead of yours

**The trial with real data is not approved, and it is not technically necessary for the night test.** It has been replaced by this one, on other machines:

| | |
| --- | --- |
| Start | Published release 188 with **5,000 invented devices**, 1,500 invented people (also with names in other scripts), custody, disposals, merged duplicates, 20,000 audit entries, software, updates, vulnerabilities |
| Size | 200 tables, 388,569 rows |
| Method | Checksum of every table before and after, over every column that existed before |
| Result on 2025 and on 2022 | **All checks passed.** Update in 1.3 minutes. Different were only tables that a running server writes itself: jobs, settings, version list, audit log (new entries) and similar |

**What it cannot show:** something special in your data that we do not know, for example entries from very old versions. If you want to reduce this risk before a **release**, there are two ways:

| Way | Your data |
| --- | --- |
| **A. Structure only** (proposed) | You send only numbers: rows per table, from `backup-verify --deep`, and the version history. No content. We make invented data of the same shape |
| B. Trial with real data on an isolated copy | See below. **Only with your explicit approval** |

### If B were ever needed: what it would expose

| | |
| --- | --- |
| Data | Names, e-mail addresses and employee numbers of custodians; device names, serial numbers, addresses, software; audit log; your licence |
| Secrets | Stored passwords for scans and integrations (encrypted, **but the key is on the same machine**), certificates of console and agents, backup key |
| Who could see it | Everybody who can read drive E or sign in to the copy. We do not see it: only numbers and results are sent |
| Isolation | No network adapter connected; no shared folders; copy deleted afterwards |
| What remains | **Deleted files can be recovered from a drive that is not encrypted.** So BitLocker on E, or an encrypted VM, would be a condition |
| Consequence of a mistake | If the copy gets network, it answers as your server: agents could report to the wrong one |

**No approval is requested now.**

### Important: the copy itself also contains your real data

Copying the folder brings all data and secrets above to drive E, even if no trial is made, until `Clear-Copy.ps1` has run, and as recoverable remains after that. Because the trial with real data is not approved, **the copy has no advantage any more**
for the five nights:

| | Copy of the existing VM | **New small VM, Windows Server 2025** |
| --- | --- | --- |
| Real data and secrets on E | Yes | **None** |
| Your VM in use | Off for 30 to 60 minutes | **Not touched at all**, no survey needed |
| Space | Folder + 40 GB | **About 50 GB** |
| Steps | Survey, backup, copy, compare, isolate, empty | Install Windows, start |
| Result of the five nights | The same | **The same** |

**Recommendation: the new small VM.** The decision is yours. If you prefer the copy, everything for it is ready.

## 5. Backup and recovery

| Step | Shown on other machines | For your server |
| --- | --- | --- |
| Backup | Passed | To be done by you |
| Opened with the recovery key **from an outside folder** | Passed | To be done by you, below |
| Deep check: restored into a temporary database | Passed | To be done by you, below |
| **Restored independently:** machine emptied, old release installed new, backup restored with the outside key | **Passed on 2025 and 2022:** same data by checksum, sign-in with the old account works | Needs an isolated machine and contains your real data: **own approval** |
| Recovery key and passwords in output or logs | Searched: **not found** | Same program |

**For your own backup, without a second machine** (in your VM, only after your approval, because the check uses a temporary database beside the real one and removes it):

```powershell
$ctl = 'C:\Program Files\Zentriq\tools\zentriqctl.exe'
& $ctl backup --label before-night-test
# copy the .zbak file and backup-recovery-key.txt to an external drive, for example X:\Zentriq
& $ctl backup-verify 'X:\Zentriq\NAME.zbak' --recovery-key 'X:\Zentriq\backup-recovery-key.txt' --deep
```

This proves that exactly the two files outside your computer are complete and belong together. It is not a full restore on another server. For the five nights on a **new VM** this is not a condition, because your server is not touched.

- **Never paste the content of the key file** into a chat, a ticket or a report. The commands use only its path.
- Keep key and backup in different places.
- After an update to this build, a backup from before cannot be restored over the updated database ([TD-1](technical-debt.md)). It can be restored on an emptied or new server with the old release; this was shown above.

## 6. What may run on the original

| | Allowed | Effect |
| --- | --- | --- |
| `Measure-Vm.ps1`, on the host | Only reads the folder | One text file in your *Documents* |
| `Survey.ps1`, in the VM | **Your decision.** Only needed for the copy | Folder `C:\ZentriqSurvey` |
| `zentriqctl backup` | **Your decision** | One backup file |
| `zentriqctl backup-verify --deep` | **Your decision** | Temporary database, removed again |
| `Clear-Copy.ps1`, `NightTest.ps1`, `TestBuild.ps1`, the installer | **Never** | `Clear-Copy.ps1` and `NightTest.ps1` also refuse by themselves |
| VMware *Clone*, snapshot | **Not used** | *Clone* would make a snapshot in the original |

## 7. Handles of the API

Almost five hours without disturbance (Windows Server 2022): handles of the API between **640 and 821**, always returning; memory about 93 MB, constant. The Worker fell from 446 to 74 MB. **No sign of a leak.** The earlier rise was only the first part of this
up and down. The official result remains **OPEN** until the five nights.

## 8. Remaining risks

| No. | Risk | State |
| --- | --- | --- |
| 1 | Restart of Windows over midnight not tested yet, on no system | Night 2 |
| 2 | PostgreSQL 17 on Windows Server 2025 not listed by its maker | Passed in our tests; decision before a release |
| 3 | Old backup not usable over an updated database | Known, TD-1. Way back shown |
| 4 | Something special in your real data | Way A in section 4, before a release |
| 5 | Your Zentriq version is unknown to us | The update was tried from release 188 only. Not relevant for a new VM |
| 6 | VMware older than 17.6 | Closed: you have 26.0 (release 26H1) |
| 7 | **Patch Staging reports success wrongly (2025) or cannot install (2022)** | Correction in a separate branch: TD-14, TD-15. No effect on the night test |

## 9. What would change it to GO

| For a new small VM (recommended) | For the copy |
| --- | --- |
| Your approval | `zentriq-vm-size.txt` shows enough space and no disk outside the folder |
| VMware 17.6 or newer | `survey.md` without open points |
| Windows Server 2025 evaluation installed, `NightTest.ps1 check` all *OK* | Backup opened with the outside key |
| | Your approval for real data and secrets on E, and for the time without server |
