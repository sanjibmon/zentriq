# Night test on the existing VMware machine

For the virtual machine with Windows Server and Zentriq that is **in use today**. Version 2 for **VMware Workstation**, 2027-01-02.
**Nothing here is started before you confirm.** Part 1 only reads and protects. Part 2 waits for your confirmation.

## 0. The approach

```mermaid
flowchart LR
  O[Your VM<br/>in use] -->|1 survey, backup| S[Switched off]
  S -->|2 folder is copied, only read| C[Copy<br/>ZQ-Night]
  O -->|goes on working| O
  C -->|3 emptied, network apart| T[Five-night test]
  T -->|4 reports| R[Result]
  C -.->|5 copy deleted at the end| X[ ]
```

**Recommended: test on a full copy of your VM, in the same VMware Workstation.** Three reasons:

| Testing directly in the VM in use | On a copy |
| --- | --- |
| The test kills services, restarts Windows and adds invented devices to the real inventory | The VM in use is not touched |
| Going back to the snapshot after five days **loses everything that was recorded in these five days** | Nothing is lost |
| Your order asks for a separate database and no real data | The copy is emptied first |

**If there is no space or memory for a copy, tell us before you do anything.** Then we prepare another way together.

## Part 1: before the test (A, B)

### 1.1 The host computer

**Measure first.** On the host, in a normal PowerShell, in the folder of the kit. It only reads, also while the VM is running:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
Unblock-File .\Measure-Vm.ps1
.\Measure-Vm.ps1                                  # lists your virtual machines
.\Measure-Vm.ps1 -Vmx 'PATH FROM THE LIST'        # measures this one, for drive E
```

Send us `zentriq-vm-size.txt` from your *Documents* folder. It shows the real size of the virtual disks and snapshots, the space needed on E, and four things that would forbid a simple copy: suspended, encrypted, disks outside the folder, fixed machine ID.

| Needed on E | |
| --- | --- |
| Copy of the folder | Measured |
| Growth of the copy, with its own snapshot | 15 GB |
| Memory file of the copy | 8 GB |
| Backup | 2 GB |
| Reserve | 15 GB |
| **Together** | **Size of the folder + 40 GB** |

With 140 GB free, the folder may be up to **100 GB**. A snapshot of the original is not needed, because the original is not changed; if you want one, calculate 10 GB more.

| Also check by hand | Needed | Your value |
| --- | --- | --- |
| VMware Workstation version (*Help › About*) | 15 or newer | |
| Sleep and hibernation of the host | Never, also on battery; lid: do nothing | |
| Windows Update of the host | Paused for one week | |
| Drive C of the host | At least 15 GB stay free. Nothing of the test is stored there | |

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
| Snapshot | Not on the original, see 1.4. The copy gets one, 2.1 | |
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

### 1.4 Why the folder is copied, and not *Clone*

*Manage › Clone* of VMware Workstation makes a **snapshot in the original** when it clones the current state. So it changes the original. Copying the folder of a switched-off VM only reads it. The result is the same: a complete, independent machine.

For the same reason we make **no snapshot of the original**. The backup of 1.3 is its protection. The copy protects it as well until it is emptied.

### 1.5 The copy

**Only after our approval of the values from 1.1 and 1.2.** Zentriq is not available during steps 1 to 5: about 30 to 60 minutes, depending on the speed of the drives. Agents keep their data and send it later.

1. In the VM: shut down Windows. Wait until VMware shows it as switched off. **Not** *Suspend*. Then close its tab and VMware Workstation.
2. On the host, in PowerShell, in the folder of the kit. Write down every file of the original, with checksum:

```powershell
$vmx = 'PATH OF THE ORIGINAL .vmx'
$from = Split-Path $vmx
$to = 'E:\ZQ-Night'
Test-Path $to                                      # must say False
.\Measure-Vm.ps1 -Vmx $vmx -Save original.txt
```

3. Copy. The original is the **first** folder; it is only read:

```powershell
robocopy $from $to /E /COPY:DAT /DCOPY:T /J /R:1 /W:1 /XF *.lck /XD *.lck
```

   At the end *FAILED* must be 0 in every line.
4. Prove that the original is unchanged and the copy is complete:

```powershell
.\Measure-Vm.ps1 -Vmx $vmx -Compare original.txt                                              # the original
.\Measure-Vm.ps1 -Vmx (Join-Path $to (Split-Path $vmx -Leaf)) -Compare original.txt           # the copy
.\Measure-Vm.ps1 -Vmx (Join-Path $to (Split-Path $vmx -Leaf))                                 # "Disks outside the folder: none"
```

   Both comparisons must say **EQUAL**. If not, or if disks outside the folder are shown: do not start the copy, tell us.
5. Start VMware Workstation and **your VM in use**. Check `& $ctl status` in it, and in the console that agents report.

### 1.6 Isolation of the copy, before its first start

The copy is a twin of your server: same name, same address, same certificates. It must not meet your agents or the real server.

1. *File › Open* › the `.vmx` file in `E:\ZQ-Night`. **Check the path: E:\ZQ-Night.** Do not start it yet.
2. *Edit virtual machine settings*:

| Where | Setting |
| --- | --- |
| *Options › General* | Name: **ZQ-Night** |
| *Hardware › Network Adapter*, **every one** | Remove the ticks at ***Connected*** and ***Connect at power on***; connection: **NAT**, no longer *Bridged* |
| *Hardware › Memory, Processors* | 8192 MB, 2 or more |
| *Options › Shared Folders* | *Disabled*, until the kit is copied |
| *Options › Autologon, Remote display (VNC)* | Off |

3. Start it. VMware asks whether the machine was moved or copied. Answer **I copied it**. Then the copy gets its own machine ID and its own network addresses. **Never *I moved it*.**
4. In the copy, check that there is no network: `Get-NetAdapter` shows no adapter with *Up*.

| Separation | By |
| --- | --- |
| Files | Own folder on E; no disk outside it (checked in 1.5) |
| Network | Not connected until the copy is empty. Afterwards NAT only |
| Machine ID | *I copied it*. `Clear-Copy.ps1` refuses a machine with the ID of the original |
| Data | Emptied before the test; the test database is new |
| Name | `ZQ-NIGHT` after 2.1 |

### 1.7 Recovery: how to get back

| What went wrong | Way back |
| --- | --- |
| Anything in the copy | Switch it off and delete `E:\ZQ-Night`. The original is not affected |
| The original does not start after the copying | It was only read, so this is not expected. Compare it again with `original.txt`. If needed, the complete copy can be used in its place, **as long as it has not been emptied** |
| The computer or the drive is lost | New server, same Zentriq version, restore the backup with the recovery key: [Backup and restore](../backup-restore.md) |

### 1.8 Your confirmation

| Before the copy: please send | After the copy: please send |
| --- | --- |
| `zentriq-vm-size.txt` | Both comparisons say EQUAL |
| `survey.md` | The VM in use is running, agents report |
| *Backup verification PASSED*, both files stored outside the VM | The copy has no network, name `ZQ-Night` |

**We answer after each of the two steps. Part 2 begins only after your confirmation.**

## Part 2: after your confirmation (C, D)

### 2.0 Update trial with the real data: **NOT APPROVED**

**State on 2027-01-02, 14:54: not approved. Do not run this section.** It stays here only as a description. Instead, the update is tried with invented data on other machines, see the go or no-go assessment.

Once, on the copy, **without network**, before it is emptied. It shows whether your real data survives the update. About 15 minutes, longer with a large database. The data stays on your computer; you send us only counts and results.

In `ZQ-Night`, PowerShell as administrator, kit in `C:\Kit`:

```powershell
cd C:\Kit
Set-ExecutionPolicy -Scope Process Bypass -Force
Get-ChildItem C:\Kit | Unblock-File
Start-Transcript C:\Kit\trial.txt
.\Clear-Copy.ps1                                               # preview only: must show two DIFFERENT IDs
Get-NetAdapter | Format-Table Name, Status                      # no adapter may be Up
```

**Stop if it says *THIS IS THE ORIGINAL*, or if an adapter is *Up*.** If it stops because of the Zentriq Agent, that is fine here: the two IDs above count.

```powershell
$ctl = 'C:\Program Files\Zentriq\tools\zentriqctl.exe'
& $ctl status
& $ctl backup --label trial-before
$b = (Get-ChildItem C:\ProgramData\Zentriq\Backups -Filter *trial-before*.zbak | Select-Object -Last 1).FullName
& $ctl backup-verify $b --deep                                  # shows the numbers before

.\TestBuild.ps1 open -File .\Zentriq-Setup-x64.exe.enc -Key .\test-build-key.xml
$t = Get-Date
$p = Start-Process .\Zentriq-Setup-x64.exe -ArgumentList '/quiet', '/norestart' -Wait -PassThru
"Update ended with $($p.ExitCode) after $([math]::Round(((Get-Date) - $t).TotalMinutes, 1)) minutes"
Start-Sleep 60

& $ctl status
& $ctl backup --label trial-after
$n = (Get-ChildItem C:\ProgramData\Zentriq\Backups -Filter *trial-after*.zbak | Select-Object -Last 1).FullName
& $ctl backup-verify $n --deep                                  # shows the numbers after
Stop-Transcript
```

| Check | Passed when |
| --- | --- |
| End of the update | 0 or 3010 |
| `status` after it | Every line *OK*, *version 64 of 64* |
| Users and devices (`zentriq.users`, `zentriq.assets`) | Same numbers before and after |
| Audit log (`zentriq.audit_events`) | The same or a few more, never less |
| Console in the copy, `https://localhost` | Sign-in works; devices, one device with its history, and *Asset Lifecycle* open |

Send us `C:\Kit\trial.txt`. **If anything fails: leave the copy as it is** and tell us. Your original is not affected, and we look for the cause before the copy is emptied.

### 2.1 Empty the copy

1. Start `ZQ-Night`, without network. Copy the kit to `C:\Kit`, by drag and drop or with a shared folder that you turn off again. **Check that the tab says `ZQ-Night`.**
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

**If it says *THIS IS THE ORIGINAL*: stop.** Nothing was done. You are in the wrong machine, or *I moved it* was answered.

4. Network of `ZQ-Night`: **NAT**, then tick *Connected* and *Connect at power on*. In Windows set the adapter to *Obtain an IP address automatically*, otherwise it still has the address of your server. Other computers cannot reach the copy over NAT. If it belongs to a domain, tell us before this step.
5. Shut down, and take a snapshot of `ZQ-Night` named `clean` (*VM › Snapshot › Take Snapshot*). Start it again.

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

Send all reports. Keep `ZQ-Night` until we confirm the result. Then delete it with all files (*Manage › Delete from Disk*, **check the name**), and delete `test-build-key.xml`.

## Risks (G)

| No. | Risk | What we do |
| --- | --- | --- |
| G1 | **After an update to this build, older backups cannot be restored over the database** ([TD-1](technical-debt.md)). Tried on Windows Server 2022 with release 188: the restore stops, and the updated database stays complete and working | The way back is a complete copy made before, or a new empty server with the old version. **The VM in use is not updated** |
| G2 | The update from release 188 to this build was tried on an **empty** inventory only: 61 to 64 in order, all checks *OK*. Your real amount of data was not tried | Update trial with invented data |
| G3 | The update cannot be taken back by installing the old version: it refuses the newer database | As G1 |
| G4 | Two identical servers in one network | Copy without network until it is empty |
| G5 | Your VM has an older version than 188 | The survey shows it. We then check this version first |
| G6 | The computer is busy with two machines: times in the test can be longer | Shown in the samples. Errors of the product count, slowness of the host is noted |
| G7 | Windows asks for activation in the copy | Harmless for five days. An expired evaluation shuts down every hour: see survey |
| G8 | Retired devices in the VM in use, at a later update | Devices that are retired but switched on will stay retired. Before, they came back after 24 hours |
| G9 | TD-10 and TD-11 later need further migrations | Each with its own approval, backup and snapshot |

**G2:** the update trial with real data (section 2.0) is **not approved**. It is replaced by a trial with invented data.
