# Night test on the existing VirtualBox machine

For the virtual machine with Windows Server and Zentriq that is **in use today**. Version 1, 2027-01-02.
**Nothing here is started before you confirm.** Part 1 only reads and protects. Part 2 waits for your confirmation.

## 0. The approach

```mermaid
flowchart LR
  O[Your VM<br/>in use] -->|1 survey, backup, snapshot| S[Protected state]
  S -->|2 full copy| C[Copy<br/>ZQ-Night]
  O -->|goes on working| O
  C -->|3 emptied, network apart| T[Five-night test]
  T -->|4 reports| R[Result]
  C -.->|5 copy deleted at the end| X[ ]
```

**Recommended: test on a full copy of your VM, in the same VirtualBox.** Three reasons:

| Testing directly in the VM in use | On a copy |
| --- | --- |
| The test kills services, restarts Windows and adds invented devices to the real inventory | The VM in use is not touched |
| Going back to the snapshot after five days **loses everything that was recorded in these five days** | Nothing is lost |
| Your order asks for a separate database and no real data | The copy is emptied first |

**If there is no space or memory for a copy, tell us before you do anything.** Then we prepare another way together.

## Part 1: before the test (A, B)

### 1.1 The host computer

| Check by hand | Needed | Your value |
| --- | --- | --- |
| VirtualBox version (*Help › About*) | 6.1 or newer | |
| Free disk space | Size of the VM's disk files, twice, plus 30 GB: once for the copy, once for its growth and the snapshot | |
| Memory | VM in use + 8 GB for the copy + 4 GB for Windows itself | |
| Sleep and hibernation (*Settings › System › Power*) | Never, also on battery; lid: do nothing | |
| Windows Update | Paused for one week | |
| Existing snapshots of the VM | Write down the names. They stay untouched | |
| Encrypted disk or other tools that stop the computer at night | None, or changed for this week | |

### 1.2 Survey of the VM (A)

It reads only, and takes about one minute. Get the kit as in the [setup guide, section 4](phase3.1-night-test-setup.md#4-download-the-kit), and copy **only `Survey.ps1`** to `C:\Kit` in the VM in use. The installer and the key are not needed there.

PowerShell **as administrator**:

```powershell
cd C:\Kit
Set-ExecutionPolicy -Scope Process Bypass -Force
Unblock-File .\Survey.ps1
(Get-FileHash .\Survey.ps1 -Algorithm SHA256).Hash     # compare with section 9 of the setup guide
.\Survey.ps1
```

**Send us `C:\ZentriqSurvey\survey.md`.** It contains the computer name, addresses and versions, but no passwords, keys or inventory data.

| Your checklist | Covered by | Must be |
| --- | --- | --- |
| Windows Server version and build | Windows | Server 2022. Another version: wait for our answer |
| Memory and disk | Hardware | 8 GB, 2 processors, 25 GB free on C: |
| Current Zentriq version | Zentriq › Version | Older than 1.1.1.65001 |
| Database version and health | Zentriq › database schema, connection | Schema up to date, at most 64 |
| Services and Worker | Services, worker heartbeat | Running |
| Database backup | Newest backup | After 1.3: today |
| Snapshot | By hand, 1.4 | Exists, VM switched off when it was taken |
| Test build fits | Test build | *ok* |
| Power settings | Power, and 1.1 by hand | Never sleeps |
| Also read | Windows activation, pending restart, agent on the VM, unexpected service ends | Evaluation: more than 14 days left |

Keep the folder `C:\ZentriqSurvey`. It marks this machine as the original; the clean-up script refuses to run on it.

### 1.3 Database backup (B)

In the VM in use, PowerShell as administrator:

```powershell
$ctl = 'C:\Program Files\Zentriq\tools\zentriqctl.exe'
& $ctl status
& $ctl backup --label before-night-test
$f = (Get-ChildItem C:\ProgramData\Zentriq\Backups -Filter *before-night-test*.zbak | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
& $ctl backup-verify $f --deep
Get-FileHash $f -Algorithm SHA256
```

| Step | Expected |
| --- | --- |
| `status` | Every line *OK* |
| `backup` | *Backup created*, with the file name |
| `backup-verify --deep` | *Deep restore validation PASSED* and *Backup verification PASSED*. It restores into a temporary database beside the real one and removes it. It needs free space of about the database size |

Then copy **two files** to a place outside the VM and outside this computer, for example an external disk:

1. the backup file (`$f`),
2. the recovery key `C:\ProgramData\Zentriq\Secrets\backup-recovery-key.txt`. **Without it, or the backup password, the backup cannot be opened on another machine.** Keep it as safely as a password, and not in the same folder as the backup.

### 1.4 VirtualBox snapshot (B)

Zentriq is not available for 5 to 10 minutes. Agents keep their data and send it later.

1. In the VM: shut down Windows normally. In VirtualBox wait for *Powered Off*. **Not** *Save state*.
2. VirtualBox: select the VM › *Snapshots* › **Take**. Name: `before-night-test`.
3. Check: the snapshot is in the list, and no error is shown.

The same on the command line of the host, with the name of your VM:

```powershell
cd 'C:\Program Files\Oracle\VirtualBox'
.\VBoxManage.exe list vms
.\VBoxManage.exe snapshot 'NAME' take 'before-night-test'
.\VBoxManage.exe snapshot 'NAME' list
```

**Leave the VM switched off and go on with 1.5.**

### 1.5 The copy

1. Right-click the VM › **Clone**. Name: `ZQ-Night`.
2. *MAC Address Policy*: **Generate new MAC addresses for all network adapters**.
3. *Keep Hardware UUIDs*: **not ticked**. This is how the scripts tell the copy from the original.
4. **Full clone**, *Current machine state*.
5. `ZQ-Night` › *Settings › Network*: **remove the tick at *Cable connected*** on every adapter. The copy is a twin of your server. It must not meet your agents or the real server.
6. `ZQ-Night` › *Settings › System*: 8192 MB memory, 2 processors or more.
7. **Start your VM in use again.** Check with `& $ctl status` and in the console that agents report.

On the command line, instead of steps 1 to 6:

```powershell
.\VBoxManage.exe clonevm 'NAME' --name 'ZQ-Night' --mode machine --register
.\VBoxManage.exe modifyvm 'ZQ-Night' --memory 8192 --cpus 2 --cableconnected1 off
```

If the VM has more than one network adapter, also `--cableconnected2 off`, and so on.

### 1.6 Recovery: how to get back

| What went wrong | Way back |
| --- | --- |
| Anything in the copy | Delete `ZQ-Night`. Your VM is not affected |
| The VM in use does not start after 1.4 | Snapshot › **Restore** `before-night-test`. Only the minutes since the snapshot are lost |
| The computer or the disk is lost | New server, same Zentriq version, restore the backup with the recovery key: [Backup and restore](../backup-restore.md) |

**Do not restore the snapshot of the VM in use later than needed.** Everything recorded since then would be lost. When the test is over and everything works, delete the snapshot, because it grows.

### 1.7 Your confirmation

Please send us:

- [ ] `survey.md`
- [ ] The values of 1.1
- [ ] *Backup verification PASSED*, and the two files are stored outside
- [ ] The snapshot exists
- [ ] `ZQ-Night` exists, network not connected
- [ ] Your VM in use is running again, and agents report

**We check them and answer. Part 2 begins only after that.**

## Part 2: after your confirmation (C, D)

### 2.1 Empty the copy

1. Start `ZQ-Night`, without network. Copy the kit to `C:\Kit` over a shared folder or a virtual CD. **Check that the window title says `ZQ-Night`.**
2. **If the survey shows the Zentriq Agent on the machine:** open the console in the copy (`https://localhost`), *Agents › Uninstall code*, and remove *Zentriq Agent* in *Apps & features* with it.
3. PowerShell as administrator:

```powershell
cd C:\Kit
Set-ExecutionPolicy -Scope Process Bypass -Force
Get-ChildItem C:\Kit | Unblock-File
.\Clear-Copy.ps1                     # shows what would be removed, does nothing
.\Clear-Copy.ps1 -DeleteEverything   # removes Zentriq, PostgreSQL 17 and all data from this copy
Rename-Computer ZQ-NIGHT
Restart-Computer
```

**If it says *THIS IS THE ORIGINAL*: stop.** Nothing was done. You are in the wrong machine, or *Keep Hardware UUIDs* was ticked.

4. Network of `ZQ-Night`: *Attached to* **NAT**, then tick *Cable connected*. NAT lets the copy reach the internet; nobody can reach the copy. If the copy belongs to a domain, tell us before this step.
5. Shut down, and take a snapshot of `ZQ-Night` named `clean`. Start it again.

### 2.2 Install the test build

As in the [setup guide, sections 5 to 7](phase3.1-night-test-setup.md#5-check-the-files): check the files, open the installer, `.\NightTest.ps1 check`, and **before 23:00**

```powershell
.\NightTest.ps1 install -Setup .\Zentriq-Setup-x64.exe -Nights 5
```

### 2.3 Five nights (D)

| Day | Time | What happens | What you do |
| --- | --- | --- | --- |
| 1 | Before 23:00 | Installation, ten invented devices | Start it, then leave it alone |
| 1 to 2 | 00:00 | Night 1: undisturbed; then services killed, protection, retention, hold | – |
| 2 | 12:00 | Windows restarts | After 13:00 send `night-1.md`, `summary.md` |
| 2 to 3 | 23:59 | Night 2: Windows restarts over midnight | After 13:00 send `night-2.md`, `summary.md` |
| 3 to 4 | 00:00 | Night 3: three failures, then Worker killed while writing | The same, night 3 |
| 4 to 5 | 23:50 to 06:00 | Night 4: Worker off | The same, night 4 |
| 5 to 6 | 23:50 to 12:10 | Night 5: Worker off for more than 12 hours, then recovery | After 13:00 all files |

Every day you get a report from us: passed, failed, values, and what we do about failures. A failure is not hidden by repeating: the first result stays in the report.

**Stop at once, and tell us,** if the VM in use behaves differently, or the host runs out of disk space: switch off `ZQ-Night` only.

### 2.4 At the end

Send all reports. Keep `ZQ-Night` until we confirm the result. Then delete it with all files, delete `test-build-key.xml`, and delete the snapshot of the VM in use.

## Risks (G)

| No. | Risk | What we do |
| --- | --- | --- |
| G1 | **After an update to this build, older backups cannot be restored over the database** ([TD-1](technical-debt.md)). Tried on Windows Server 2022 with release 188: the restore stops, and the updated database stays complete and working | Way back is the snapshot, or a new empty server with the old version. **The VM in use is not updated** |
| G2 | The update from release 188 to this build was tried on an **empty** inventory only: 61 to 64 in order, all checks *OK*. Your real amount of data was not tried | Optional extra step, see below |
| G3 | The update cannot be taken back by installing the old version: it refuses the newer database | As G1 |
| G4 | Two identical servers in one network | Copy without network until it is empty |
| G5 | Your VM has an older version than 188 | The survey shows it. We then check this version first |
| G6 | The computer is busy with two machines: times in the test can be longer | Shown in the samples. Errors of the product count, slowness of the host is noted |
| G7 | Windows asks for activation in the copy | Harmless for five days. An expired evaluation shuts down every hour: see survey |
| G8 | Retired devices in the VM in use, at a later update | Devices that are retired but switched on will stay retired. Before, they came back after 24 hours |
| G9 | TD-10 and TD-11 later need further migrations | Each with its own approval, backup and snapshot |

**Optional, useful for G2:** before 2.1, the copy can be updated once with the test build, still without network, to see whether your real data survives the update. About 15 minutes. It uses a copy of your real data, which never leaves your computer,
and is deleted directly afterwards. Your order says *no production data*, so we do this **only if you allow it**.
