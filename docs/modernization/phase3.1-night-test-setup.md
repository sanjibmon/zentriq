# Night test: setting up and running the virtual machine

For the approved test of five consecutive nights. What is tested and why: [night test](phase3.1-night-test.md).
**Do you use the existing VMware machine? Begin with [Night test on the existing machine](phase3.1-night-test-existing-vm.md).** It replaces sections 1 to 3 here and sends you back to sections 4 to 8.
Times are India time. **Start the installation before 23:00.** The nights count from that day.

## 1. What you need

| | |
| --- | --- |
| Virtual machine | **Windows Server 2025**, as your server, or 2022 (*Standard, Desktop Experience*), **8 GB memory, 60 GB disk, 2 processors or more** |
| Host | A computer that stays on for the whole time. No sleep, no shutdown |
| Separate | Not in your domain, no Zentriq, no agent, no company data, not a copy of an existing server |
| Network | NAT is enough. Internet is useful (Windows activation, vulnerability data), but not required. No connection from outside is needed |
| Files | The test kit from GitHub, and `test-build-key.xml` from our chat |

**Never put the key file** into the repository, a shared folder for others or an e-mail. Who has it can open the unpublished build.

## 2. Prepare the host

1. Turn off sleep and hibernation: *Settings › System › Power › Screen and sleep*: *Never*.
2. Pause Windows updates of the host for one week: *Settings › Windows Update › Pause updates*. A restart of the host would stop the virtual machine.
3. On a laptop: connect the power supply, and set *closing the lid* to *Do nothing*.

## 3. Create the virtual machine

1. Get the Windows Server 2025 evaluation from Microsoft (ISO file) and accept Microsoft's terms yourself.
2. Create a new, empty virtual machine in VMware Workstation, *File › New Virtual Machine › Custom*. Do not open or change your existing one:

   | Page of the assistant | Choose |
   | --- | --- |
   | Guest operating system installation | *I will install the operating system later* |
   | Guest operating system | *Microsoft Windows*, *Windows Server 2025* |
   | Name and location | `Zentriq-NightTest`, folder **`E:\Zentriq-NightTest`** |
   | Firmware | *UEFI* |
   | Processors, memory | 2 or more, **8192 MB** |
   | Network | **NAT** |
   | Disk | New, **60 GB**, *Allocate all disk space now*: **off** |

   After that: *Edit virtual machine settings › CD/DVD › Use ISO image file*, and choose the ISO file. Starting from it, choose **Standard (Desktop Experience)**.
3. Install Windows and sign in as *Administrator*.
4. Check date and time. They must be right; the time zone does not matter, the kit sets it.
5. Activate the evaluation if Windows asks for it (needs internet).
6. Shut down once, and make a **snapshot** or checkpoint with the name `clean`. Every new start of the test begins from it.

## 4. Download the kit

1. On your own computer, signed in to GitHub, open the run named in [section 9](#9-this-build).
2. At the bottom, *Artifacts*, download **zentriq-night-test** (about 505 MB).
3. Unpack the ZIP file. It contains `Measure-Vm.ps1`, `Survey.ps1`, `Clear-Copy.ps1`, `TestBuild.ps1`, `NightTest.ps1`, `Zentriq-Setup-x64.exe.enc` and `SHA256SUMS.txt`.
4. Copy these files **and** `test-build-key.xml` into the virtual machine, to `C:\Kit`. For example over a shared folder, or with copy and paste in the Remote Desktop window.

## 5. Check the files

In the virtual machine: *Start*, type `PowerShell`, right-click *Windows PowerShell*, **Run as administrator**. Then:

```powershell
cd C:\Kit
Set-ExecutionPolicy -Scope Process Bypass -Force
Get-ChildItem C:\Kit | Unblock-File
Get-FileHash .\* -Algorithm SHA256 | Format-Table Hash, @{ n = 'File'; e = { Split-Path $_.Path -Leaf } } -AutoSize
```

Compare the values with **section 9 of this page**, not only with `SHA256SUMS.txt`: that file came with the same download. If one is different, stop and tell us.

## 6. Open the installer and check the machine

```powershell
.\TestBuild.ps1 open -File .\Zentriq-Setup-x64.exe.enc -Key .\test-build-key.xml
(Get-FileHash .\Zentriq-Setup-x64.exe -Algorithm SHA256).Hash
.\NightTest.ps1 check
```

| Command | Expected |
| --- | --- |
| `TestBuild.ps1 open` | *Opened and checked*. A damaged or changed file is deleted |
| `Get-FileHash` | The value *Installer, opened* of section 9 |
| `NightTest.ps1 check` | Every line *OK*, at the end *Ready for the installation*. It changes nothing |

Then delete the key from the virtual machine: `Remove-Item .\test-build-key.xml`

## 7. Install and start

**Start approved for the night of 2 to 3 January 2027, if all of these are true. Otherwise stop and tell us:**

- All checksums are the same as in section 9, also the one of the opened installer.
- `NightTest.ps1 check` shows only *OK*, and at the end *Ready for the installation.*
- The time in India that it shows is right.
- It is the **new** virtual machine `Zentriq-NightTest`, and the snapshot `clean` exists.
- It is before 23:00. Later: start tomorrow.

Then, before 23:00:

```powershell
.\NightTest.ps1 install -Setup .\Zentriq-Setup-x64.exe -Nights 5
```

This takes 5 to 15 minutes. It installs Zentriq with its own PostgreSQL, adds ten invented devices, sets Windows to India time, turns off automatic Windows updates in the virtual machine, and plans the nights.

**Expected last line:** `Ready. 5 night(s), the first at ... 00:00:00. Leave the virtual machine on.`

If an error comes instead: take a picture of the window, go back to the snapshot `clean`, and tell us. A second installation over the first one is refused.

You can now close the window and lock or sign out. **Do not shut down, restart, pause or save the virtual machine, and do not change its clock.**

## 8. During the nights

| Night | At midnight | You will notice |
| --- | --- | --- |
| 1 | Undisturbed | Windows restarts at 12:00 the next day |
| 2 | Windows restarts at 23:59 | |
| 3 | Recording fails three times, then the Worker is killed | |
| 4 | Worker off from 23:50 to 06:00 | |
| 5 | Worker off from 23:50 to 12:10 | Finished at about 13:00 |

**Once a day, after 13:00,** in PowerShell as administrator:

```powershell
powershell -ExecutionPolicy Bypass -File C:\ZentriqNightTest\NightTest.ps1 status
```

Then send us from `C:\ZentriqNightTest\reports`: `night-1.md` (the number of the night) and `summary.md`. If *status* shows failed checks, also `C:\ZentriqNightTest\night.log`. These files contain no passwords.

**At the end:** all files of `reports`, and from `C:\ZentriqNightTest` `night.log`, `results.tsv` and `samples.tsv`. Keep the virtual machine until we have confirmed the result.

| Problem | What to do |
| --- | --- |
| The host slept or the virtual machine was paused | The report shows *The machine was on all the time: FAILED*. Leave it running and tell us. Five nights in a row then start again |
| The virtual machine is off | Start it. The test goes on by itself. Tell us |
| *status* shows *Scheduled task* without a state | The test is finished, or the task was removed. Tell us |
| You need the computer back | Go back to the snapshot `clean`. Nothing of the test remains |

### How PASS is decided

`summary.md` shows points A to L of your order. **PASS** needs five finished nights, no failed check, and a minimum number of passed ones. Before that it says **OPEN**, even if everything was good so far.

**Handles and resources:** decided before the test, so that the rule cannot follow the result. The longest time without a restart of the process counts, without its first two hours. In the last quarter, handles and memory may be at most 25 % plus 50
above the first quarter. Worker: at least 20 hours. API: at least 48 hours; therefore the API is killed in the first night only, and runs from the second midnight to the end.

## 9. This build

| | |
| --- | --- |
| Download | [Run 53280076297](https://github.com/sanjibmon/zentriq/actions/runs/53280076297), *Artifacts*, **zentriq-night-test**. Available until **9 January 2027**; later we build it again and send new values |
| Product | Version 1.1.1, build 65001 (never published), code of commit `e3bd6ef` |
| `Measure-Vm.ps1` | `EC01B99D46F5AA38A14C67C951626986765392E7A8BE0329ED6B46176A4739CE` |
| `Survey.ps1` | `C5228BA10FCCC0BC0DF842EB514E927D53B1C75FB2A98A8C0CEC56E86114672F` |
| `Clear-Copy.ps1` | `DCACB1755375FCAB604319BB6329A4802B44061E97EE487BAC405F204D8C206E` |
| `TestBuild.ps1` | `4DA7331F50989F99892FEB750D9A15253526E00138F6A7986788DE494EA5BC73` |
| `NightTest.ps1` | `8D911595C4CFF6979C2DD61ECA5C37A51668FF684F973D2FC1105B5AEF637A70` |
| `Zentriq-Setup-x64.exe.enc` | `951E237D7BD90652E1715A8501449CC6F98C148E445B1E62C536A4156A765AF9` |
| **Installer, opened** (`Zentriq-Setup-x64.exe`) | `A238F27F1A83926189C7C1BC58B7CE7A9E7A79FDC7975E6F30B52CFE1F5C7800` |

All values are SHA-256. They replace earlier ones; the product and the opened installer are the same as before. The installer is not signed, so Windows shows *Unknown publisher*. That is expected for a test build; the checksum replaces the
signature here.
