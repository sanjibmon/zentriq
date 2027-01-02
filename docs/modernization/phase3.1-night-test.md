# Phase 3.1: Windows night test of the daily snapshots

Approved on 2027-01-02. Unpublished test build, own database, invented devices. No release, no merge, no customer data.

## 1. Two environments

| | A: fresh Windows machines at GitHub | B: one virtual machine, several nights |
| --- | --- | --- |
| System | Windows Server 2022, new for every night | Windows Server 2022 or 2025, or Windows 11, empty |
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

Needed: about 60 GB of disk space, 8 GB of memory for the virtual machine (4 GB at least), 2 processors, and **a computer that stays on and does not sleep** until the end.

1. Create an empty virtual machine, for example in VirtualBox or Hyper-V, with a Windows Server 2022 evaluation from Microsoft. Accepting Microsoft's terms is up to you.
2. Turn off sleep on **your computer** (*Settings › System › Power*). If it sleeps, the test notices the gap and the night does not count.
3. Copy the files `NightTest.ps1`, `TestBuild.ps1`, `Zentriq-Setup-x64.exe.enc` and the key file to `C:\Kit` in the virtual machine. Make a snapshot of the virtual machine.
4. In the virtual machine, PowerShell **as administrator**, before 23:00 (India):

```powershell
cd C:\Kit
Set-ExecutionPolicy -Scope Process Bypass
.\TestBuild.ps1 open -File .\Zentriq-Setup-x64.exe.enc -Key .\test-build-key.xml
.\NightTest.ps1 install -Setup .\Zentriq-Setup-x64.exe -Nights 5
```

5. It ends with *Ready*. From here it works alone, also without sign-in and after restarts. Leave the virtual machine on.
6. Reports: every day at about 13:00 in `C:\ZentriqNightTest\reports`. With `-CopyTo \\vboxsvr\kit` they are also copied to a shared folder.

With `-Nights 3` nights 1 to 3 run. They cover every subject of the order; 4 and 5 add the late and the missed date.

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
| Unattended as SYSTEM, interrupted and resumed | 17 | 1, check wrong | Went on after the interruption |
| Hand-over of the database to a new machine | 11 | 0 | Recorded date unchanged |

**The failed check** was the same one each time, and wrong in the kit: it expected the number of vulnerabilities to be unknown. The machines had internet access, Zentriq had loaded and evaluated the data, and 0 was right. The check now compares with what was evaluated.
It has not run again with a recorded midnight since the correction; night 1 will show it.

**Corrected in the kit:** this check, the hand-over with a single recorded date, and the number of the night in the report. No product change.

**Under observation:** the open handles of the API rose steadily without use, from 734 to 926 in 55 minutes, then the test restarted it. Memory did not rise. A run of five hours without disturbance was started to see whether this stops.

### Nights

| Night | Environment | Result |
| --- | --- | --- |
| 1, 2 to 3 January | A | Not run yet |
| 2, 3 to 4 January | A | Not run yet |
| 3, 4 to 5 January | A | Not run yet |
| 1 to 5 | B | **Waiting for the virtual machine** |
