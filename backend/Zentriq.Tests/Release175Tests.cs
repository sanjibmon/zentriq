using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Zentriq.Infrastructure.Database;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Inventory;
using Zentriq.Worker.Agentless;

namespace Zentriq.Tests;

/// <summary>
/// Build 175 (Phase 4): authenticated deep inventory. Windows (WMI/CIM over WinRM or the agent): hardware, OS, software
/// with install folders, services with their accounts, processes, scheduled tasks, Hyper-V hosts and their VMs.
/// Linux (SSH or the agent): packages with rpm install times, systemd services and unit-file state, processes, timers,
/// cron.d, Proxmox / KVM hosts. Credential lock-out guard, VM de-duplication, repeatable results.
/// </summary>
public sealed class Release175WindowsTests
{
    private sealed class FakeWmi(Dictionary<string, List<Dictionary<string, object?>>> byClass, HashSet<string>? denied = null) : IWmiSource
    {
        public IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string ns, string wql)
        {
            var cls = System.Text.RegularExpressions.Regex.Match(wql, @"FROM\s+(\w+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
            if (denied?.Contains(cls) == true) throw new UnauthorizedAccessException("Access denied");
            if (byClass.TryGetValue(cls, out var rows)) return rows;
            throw new InvalidOperationException("Invalid namespace");
        }
    }

    private sealed class FakeRegistry(Dictionary<string, Dictionary<string, object>> keys) : IRegistrySource
    {
        public IReadOnlyList<string> SubKeys(string path) =>
            keys.Keys.Where(k => k.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase) && !k[(path.Length + 1)..].Contains('\\')).Select(k => k[(path.Length + 1)..]).ToList();
        public string? GetString(string path, string name) => keys.TryGetValue(path, out var v) && v.TryGetValue(name, out var o) ? o as string : null;
        public int? GetDword(string path, string name) => keys.TryGetValue(path, out var v) && v.TryGetValue(name, out var o) && o is int i ? i : null;
    }

    private static Dictionary<string, object?> Row(params (string K, object? V)[] kv) => kv.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase);

    public sealed record WinCase(string Key, string Caption, string Version, string Build, uint ProductType, string EditionId, string? DisplayVersion, string InstallationType,
        string Manufacturer, string Model, int Ubr);

    public static readonly TheoryData<string> Versions = new() { "win10", "win11", "srv2016", "srv2019", "srv2022", "srv2025" };

    private static readonly Dictionary<string, WinCase> Cases = new()
    {
        ["win10"] = new("win10", "Microsoft Windows 10 Pro", "10.0.19045", "19045", 1, "Professional", "22H2", "Client", "Dell Inc.", "Latitude 5420", 5487),
        ["win11"] = new("win11", "Microsoft Windows 11 Enterprise", "10.0.26100", "26100", 1, "Enterprise", "24H2", "Client", "LENOVO", "21HHCTO1WW", 2605),
        ["srv2016"] = new("srv2016", "Microsoft Windows Server 2016 Standard", "10.0.14393", "14393", 3, "ServerStandard", null, "Server", "HPE", "ProLiant DL380 Gen10", 7515),
        ["srv2019"] = new("srv2019", "Microsoft Windows Server 2019 Datacenter", "10.0.17763", "17763", 2, "ServerDatacenter", null, "Server Core", "VMware, Inc.", "VMware7,1", 6659),
        ["srv2022"] = new("srv2022", "Microsoft Windows Server 2022 Standard", "10.0.20348", "20348", 3, "ServerStandard", "21H2", "Server", "Microsoft Corporation", "Virtual Machine", 3091),
        ["srv2025"] = new("srv2025", "Microsoft Windows Server 2025 Datacenter", "10.0.26100", "26100", 3, "ServerDatacenter", "24H2", "Server", "Dell Inc.", "PowerEdge R760", 2605),
    };

    internal static (IWmiSource Wmi, IRegistrySource Reg) Fixture(WinCase c, bool hyperV = false, HashSet<string>? denied = null)
    {
        var classes = new Dictionary<string, List<Dictionary<string, object?>>>
        {
            ["Win32_ComputerSystem"] = [Row(("Name", c.Key.ToUpperInvariant()), ("DNSHostName", c.Key.ToUpperInvariant()), ("Domain", "corp.example"), ("PartOfDomain", true),
                ("Manufacturer", c.Manufacturer), ("Model", c.Model), ("TotalPhysicalMemory", 34359738368UL), ("NumberOfLogicalProcessors", 16u), ("PCSystemType", (ushort)1),
                ("SystemSKUNumber", "SKU-" + c.Key))],
            ["Win32_ComputerSystemProduct"] = [Row(("UUID", "4C4C4544-0042-3510-8051-B3C04F4A33" + (10 + c.Key.Length)), ("IdentifyingNumber", "SN-" + c.Key.ToUpperInvariant()))],
            ["Win32_BIOS"] = [Row(("SerialNumber", "SN-" + c.Key.ToUpperInvariant()), ("Manufacturer", c.Manufacturer), ("SMBIOSBIOSVersion", "2.19.1"), ("ReleaseDate", "20240314000000.000000+000"))],
            ["Win32_SystemEnclosure"] = [Row(("ChassisTypes", new ushort[] { 23 }))],
            ["Win32_OperatingSystem"] = [Row(("Caption", c.Caption), ("Version", c.Version), ("BuildNumber", c.Build), ("OSArchitecture", "64-bit"),
                ("InstallDate", "20230105101500.000000+060"), ("LastBootUpTime", "20261220080000.000000+000"), ("ProductType", c.ProductType))],
            ["Win32_Processor"] = [Row(("Name", "Intel(R) Xeon(R) Gold 6338 CPU @ 2.00GHz"), ("NumberOfCores", 8u), ("NumberOfLogicalProcessors", 16u))],
            ["Win32_DiskDrive"] = [Row(("Model", "SAMSUNG MZ7L3960"), ("SerialNumber", "S6KANA0W123456"), ("Size", 960193536000UL), ("InterfaceType", "SCSI"), ("MediaType", "Fixed hard disk media"))],
            ["Win32_LogicalDisk"] = [Row(("DeviceID", "C:"), ("FileSystem", "NTFS"), ("Size", 511000000000UL), ("FreeSpace", 200000000000UL))],
            ["Win32_NetworkAdapterConfiguration"] = [Row(("Description", "Intel(R) Ethernet Connection X722"), ("MACAddress", "3C:FD:FE:AA:BB:01"),
                ("IPAddress", new[] { "10.20.30.41", "fe80::1" }), ("DefaultIPGateway", new[] { "10.20.30.1" }), ("DHCPEnabled", false))],
            ["Win32_Service"] = [
                Row(("Name", "MSSQLSERVER"), ("DisplayName", "SQL Server (MSSQLSERVER)"), ("State", "Running"), ("StartMode", "Auto"), ("StartName", @"CORP\svc-sql"),
                    ("PathName", "\"C:\\Program Files\\Microsoft SQL Server\\MSSQL16.MSSQLSERVER\\MSSQL\\Binn\\sqlservr.exe\" -sMSSQLSERVER"), ("ProcessId", 4120u)),
                Row(("Name", "Spooler"), ("DisplayName", "Print Spooler"), ("State", "Stopped"), ("StartMode", "Disabled"), ("StartName", "LocalSystem"),
                    ("PathName", @"C:\Windows\System32\spoolsv.exe"), ("ProcessId", 0u)),
            ],
            ["Win32_Process"] = [
                Row(("Name", "System Idle Process"), ("ProcessId", 0u), ("ParentProcessId", 0u)),
                Row(("Name", "lsass.exe"), ("ProcessId", 712u), ("ParentProcessId", 600u), ("ExecutablePath", @"C:\Windows\System32\lsass.exe"), ("WorkingSetSize", 25_000_000UL),
                    ("CreationDate", "20261220080010.000000+000")),
                Row(("Name", "sqlservr.exe"), ("ProcessId", 4120u), ("ParentProcessId", 704u), ("ExecutablePath", null), ("WorkingSetSize", 2_100_000_000UL),
                    ("CreationDate", "20261220080200.000000+000"), ("CommandLine", "sqlservr.exe -sMSSQLSERVER -P S3cret!")),
            ],
            ["MSFT_ScheduledTask"] = [
                Row(("TaskName", "Nightly backup"), ("TaskPath", "\\Corp\\"), ("State", 3u), ("Author", @"CORP\admin")),
                Row(("TaskName", "ScheduledDefrag"), ("TaskPath", "\\Microsoft\\Windows\\Defrag\\"), ("State", 3u), ("Author", "Microsoft Corporation")),
                Row(("TaskName", "Old export"), ("TaskPath", "\\"), ("State", 1u), ("Author", null)),
            ],
            ["SoftwareLicensingProduct"] = [Row(("Name", "Windows(R), " + c.EditionId + " edition"), ("Description", "Windows(R) Operating System, VOLUME_KMSCLIENT channel"),
                ("LicenseStatus", 1u), ("PartialProductKey", "3V66T"), ("ProductKeyChannel", "Volume:GVLK"), ("GracePeriodRemaining", 259200u), ("LicenseFamily", c.EditionId),
                ("ApplicationID", "55c92734-d682-4d71-983e-d6ec3f16059f"))],
            // Present but empty on these fixtures (the agent's security sections; not part of this test).
            ["AntiVirusProduct"] = [], ["Win32_UserAccount"] = [], ["MSFT_MpComputerStatus"] = [], ["Win32_DeviceGuard"] = [], ["Win32_Group"] = [],
            ["MSFT_DNSClientCache"] = [], ["Win32_EncryptableVolume"] = [], ["Win32_Tpm"] = [], ["SoftwareLicensingService"] = [],
            ["Win32_QuickFixEngineering"] = [Row(("HotFixID", "KB5044281"), ("Description", "Security Update"), ("InstalledOn", "10/9/2026"))],
        };
        if (hyperV)
        {
            classes["Msvm_ComputerSystem"] = [Row(("Name", "6A1D3F2E-1111-4E5B-9C3A-000000000001"), ("EnabledState", (ushort)2)), Row(("Name", "6A1D3F2E-1111-4E5B-9C3A-000000000002"), ("EnabledState", (ushort)3))];
            classes["Msvm_VirtualSystemSettingData"] = [
                Row(("ElementName", "APP-01"), ("VirtualSystemIdentifier", "6A1D3F2E-1111-4E5B-9C3A-000000000001"), ("BIOSGUID", "{2D0E5F3A-9B1C-4E7D-8A6F-1234567890AB}"), ("VirtualSystemSubType", "Microsoft:Hyper-V:SubType:2")),
                Row(("ElementName", "TEST-OLD"), ("VirtualSystemIdentifier", "6A1D3F2E-1111-4E5B-9C3A-000000000002"), ("BIOSGUID", "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"), ("VirtualSystemSubType", "Microsoft:Hyper-V:SubType:1")),
            ];
        }
        const string u = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        const string u32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
        var reg = new FakeRegistry(new()
        {
            [@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"] = new() { ["UBR"] = c.Ubr, ["EditionID"] = c.EditionId, ["InstallationType"] = c.InstallationType, ["DisplayVersion"] = c.DisplayVersion ?? "" },
            [u + @"\{7-Zip}"] = new() { ["DisplayName"] = "7-Zip 24.08 (x64)", ["DisplayVersion"] = "24.08", ["Publisher"] = "Igor Pavlov", ["InstallDate"] = "20260110", ["InstallLocation"] = "C:\\Program Files\\7-Zip\\" },
            [u + @"\{SQL}"] = new() { ["DisplayName"] = "Microsoft SQL Server 2022 (64-bit)", ["DisplayVersion"] = "16.0.1000.6", ["Publisher"] = "Microsoft Corporation", ["InstallLocation"] = "\"C:\\Program Files\\Microsoft SQL Server\"" },
            [u + @"\{Hidden}"] = new() { ["DisplayName"] = "Hidden component", ["SystemComponent"] = 1 },
            [u32 + @"\{Notepad++}"] = new() { ["DisplayName"] = "Notepad++ (32-bit x86)", ["DisplayVersion"] = "8.6.9", ["Publisher"] = "Notepad++ Team", ["InstallDate"] = "20251203" },
        });
        return (new FakeWmi(classes, denied), reg);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public void Windows_deep_inventory_for_each_supported_version(string key)
    {
        var c = Cases[key];
        var (wmi, reg) = Fixture(c);
        var doc = WindowsCollector.Collect(wmi, reg, "agentless", "1.1.1.175");

        // Hardware
        Assert.Equal((c.Manufacturer, c.Model, "SN-" + key.ToUpperInvariant()), (doc.Device.Manufacturer, doc.Device.Model, doc.Device.SerialNumber));
        Assert.Equal(("2.19.1", 8, 16, 34359738368L), (doc.Hardware.BiosVersion, doc.Hardware.CpuCores, doc.Hardware.CpuThreads, doc.Hardware.MemoryBytes));
        Assert.Contains("Xeon", doc.Hardware.CpuName);
        Assert.Equal(960193536000L, Assert.Single(doc.Hardware.Disks).SizeBytes);
        var nic = Assert.Single(doc.Network);
        Assert.Equal(("3c:fd:fe:aa:bb:01", "10.20.30.41"), (nic.Mac?.ToLowerInvariant(), nic.Ipv4.Single()));
        Assert.Equal("64-bit", doc.Os.Architecture);
        // OS
        Assert.Equal((c.Version, c.Build, c.EditionId, c.Ubr), (doc.Os.Version, doc.Os.Build, doc.Os.EditionId, doc.Os.Ubr!.Value));
        Assert.Equal(c.ProductType != 1, doc.Os.IsServer);
        Assert.NotNull(doc.Os.InstallDate);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero), doc.Os.LastBoot);
        var act = Assert.Single(doc.Licenses!, l => l.Application == "windows");
        Assert.Equal(("licensed", "Volume:GVLK", "3V66T"), (act.Status, act.Channel, act.PartialKey));
        // Software: versions, publishers, install dates, folders, architecture; hidden components left out
        Assert.Equal(3, doc.Software.Count);
        var zip = doc.Software.Single(s => s.Name.StartsWith("7-Zip"));
        Assert.Equal(("24.08", "Igor Pavlov", "x64", @"C:\Program Files\7-Zip\"), (zip.Version, zip.Publisher, zip.Architecture, zip.InstallLocation));
        Assert.Equal((2026, 1, 10), (zip.InstallDate!.Value.Year, zip.InstallDate.Value.Month, zip.InstallDate.Value.Day));
        Assert.Equal(@"C:\Program Files\Microsoft SQL Server", doc.Software.Single(s => s.Name.Contains("SQL")).InstallLocation);
        Assert.Equal("x86", doc.Software.Single(s => s.Name.StartsWith("Notepad")).Architecture);
        // Services with account, path, PID
        var sql = doc.Services.Single(s => s.Name == "MSSQLSERVER");
        Assert.Equal((@"CORP\svc-sql", 4120, "Running", "Auto"), (sql.Account, sql.Pid!.Value, sql.State, sql.StartMode));
        Assert.Contains("sqlservr.exe", sql.Path);
        Assert.Null(doc.Services.Single(s => s.Name == "Spooler").Pid);
        // Processes: idle process dropped, largest first, never the command line
        Assert.Equal(new[] { "sqlservr.exe", "lsass.exe" }, doc.Processes!.Select(p => p.Name));
        Assert.Equal((712, 600, 25_000_000L), (doc.Processes![1].Pid, doc.Processes[1].ParentPid!.Value, doc.Processes[1].MemoryBytes!.Value));
        Assert.DoesNotContain("S3cret", JsonSerializer.Serialize(doc));
        // Scheduled tasks: own tasks first, built-in Microsoft tasks marked
        Assert.Equal(new[] { "Old export", "Nightly backup", "ScheduledDefrag" }, doc.ScheduledTasks!.Select(t => t.Name));
        Assert.Equal(("Disabled", false), (doc.ScheduledTasks![0].State, doc.ScheduledTasks[0].BuiltIn));
        Assert.True(doc.ScheduledTasks.Single(t => t.Name == "ScheduledDefrag").BuiltIn);
        Assert.Equal(("Ready", @"CORP\admin"), (doc.ScheduledTasks[1].State, doc.ScheduledTasks[1].Author));
        // Virtual platform
        var expected = key switch { "srv2019" => "vmware", "srv2022" => "hyperv", _ => null };
        Assert.Equal(expected, doc.Hardware.VirtualPlatform);
        Assert.Equal(expected is not null, doc.Hardware.IsVirtual == true);
        Assert.Null(doc.Hardware.Hypervisor);
        Assert.Null(doc.VirtualMachines);
        Assert.Empty(doc.Errors);
    }

    [Fact]
    public void Windows_inventory_is_repeatable()
    {
        var (wmi, reg) = Fixture(Cases["srv2022"]);
        string Canon(InventoryDocument d) { d.CollectedAt = default; return JsonSerializer.Serialize(d); }
        Assert.Equal(Canon(WindowsCollector.Collect(wmi, reg, "agentless", "1")), Canon(WindowsCollector.Collect(wmi, reg, "agentless", "1")));
    }

    [Fact]
    public void Hyper_V_host_lists_its_virtual_machines_and_is_a_hypervisor_host()
    {
        var (wmi, reg) = Fixture(Cases["srv2025"], hyperV: true);
        var doc = WindowsCollector.Collect(wmi, reg, "agentless", "1");
        Assert.Equal(("hyper-v", "hypervisor", "virtual_host"), (doc.Hardware.Hypervisor, doc.Device.Chassis, doc.Device.Category));
        Assert.Equal("hypervisor", InventoryStore.DeviceTypeOf(doc));
        var app = doc.VirtualMachines!.Single(v => v.Name == "APP-01");
        Assert.Equal(("2d0e5f3a-9b1c-4e7d-8a6f-1234567890ab", "running", "2"), (app.BiosUuid?.ToLowerInvariant(), app.State, app.Generation));
        Assert.Equal(("off", "1"), (doc.VirtualMachines!.Single(v => v.Name == "TEST-OLD").State, doc.VirtualMachines!.Single(v => v.Name == "TEST-OLD").Generation));

        // A Windows 11 workstation with Hyper-V turned on stays a workstation (its VMs are still listed).
        var (w2, r2) = Fixture(Cases["win11"], hyperV: true);
        var ws = WindowsCollector.Collect(w2, r2, "agent", "1");
        Assert.Equal(("hyper-v", "endpoint", 2), (ws.Hardware.Hypervisor, ws.Device.Category, ws.VirtualMachines!.Count));
    }

    [Fact]
    public void Least_privilege_account_gets_a_partial_inventory_without_failing()
    {
        // A non-administrator: process paths of other users, Task Scheduler and Hyper-V are denied. Core data is still read.
        var (wmi, reg) = Fixture(Cases["srv2019"], hyperV: true, denied: ["MSFT_ScheduledTask", "Msvm_ComputerSystem", "Win32_Process"]);
        var doc = WindowsCollector.Collect(wmi, reg, "agentless", "1");
        Assert.Equal("SRV2019", doc.Device.Hostname);
        Assert.Null(doc.Processes);
        Assert.Null(doc.ScheduledTasks);
        Assert.Null(doc.VirtualMachines);
        Assert.Null(doc.Hardware.Hypervisor);
        Assert.Empty(doc.Errors);   // optional sections: absent, not an error and not empty lists that would read as "none"
    }

    [Theory]
    [InlineData("VMware, Inc.", "VMware7,1", null, "vmware")]
    [InlineData("Microsoft Corporation", "Virtual Machine", "Hyper-V UEFI Release v4.1", "hyperv")]
    [InlineData("QEMU", "Standard PC (Q35 + ICH9, 2009)", null, "kvm")]
    [InlineData("Proxmox", "pve", null, "kvm")]
    [InlineData("Xen", "HVM domU", null, "xen")]
    [InlineData("innotek GmbH", "VirtualBox", null, "virtualbox")]
    [InlineData("Amazon EC2", "m5.large", null, "aws")]
    [InlineData("Google", "Google Compute Engine", null, "gcp")]
    public void Virtual_platform_from_manufacturer_and_model(string m, string model, string? bios, string expected) =>
        Assert.Equal(expected, WindowsCollector.VirtualPlatform(m, model, bios));
}

public sealed class Release175LinuxTests
{
    public static readonly TheoryData<string, string, string, string> Distros = new()
    {
        { "ubuntu", "NAME=\"Ubuntu\"\nVERSION_ID=\"24.04\"\nID=ubuntu\nID_LIKE=debian\nPRETTY_NAME=\"Ubuntu 24.04.1 LTS\"\nVERSION_CODENAME=noble", "dpkg", "Ubuntu 24.04.1 LTS" },
        { "debian", "PRETTY_NAME=\"Debian GNU/Linux 12 (bookworm)\"\nNAME=\"Debian GNU/Linux\"\nVERSION_ID=\"12\"\nID=debian", "dpkg", "Debian GNU/Linux 12 (bookworm)" },
        { "rhel", "NAME=\"Red Hat Enterprise Linux\"\nVERSION_ID=\"9.4\"\nID=\"rhel\"\nID_LIKE=\"fedora\"\nPRETTY_NAME=\"Red Hat Enterprise Linux 9.4 (Plow)\"", "rpm", "Red Hat Enterprise Linux 9.4 (Plow)" },
        { "rocky", "NAME=\"Rocky Linux\"\nVERSION_ID=\"9.5\"\nID=\"rocky\"\nID_LIKE=\"rhel centos fedora\"\nPRETTY_NAME=\"Rocky Linux 9.5 (Blue Onyx)\"", "rpm", "Rocky Linux 9.5 (Blue Onyx)" },
        { "almalinux", "NAME=\"AlmaLinux\"\nVERSION_ID=\"9.5\"\nID=\"almalinux\"\nID_LIKE=\"rhel centos fedora\"\nPRETTY_NAME=\"AlmaLinux 9.5 (Teal Serval)\"", "rpm", "AlmaLinux 9.5 (Teal Serval)" },
        { "centos", "NAME=\"CentOS Stream\"\nVERSION_ID=\"9\"\nID=\"centos\"\nID_LIKE=\"rhel fedora\"\nPRETTY_NAME=\"CentOS Stream 9\"", "rpm", "CentOS Stream 9" },
        { "sles", "NAME=\"SLES\"\nVERSION_ID=\"15.6\"\nID=\"sles\"\nID_LIKE=\"suse\"\nPRETTY_NAME=\"SUSE Linux Enterprise Server 15 SP6\"", "rpm", "SUSE Linux Enterprise Server 15 SP6" },
    };

    private const string PhysicalDmi = "sys_vendor=Dell Inc.\nproduct_name=PowerEdge R650\nproduct_serial=\nproduct_uuid=\nchassis_type=23\nbios_vendor=Dell Inc.\nbios_version=1.14.1\nbios_date=03/01/2024\n";

    internal static Dictionary<string, string> Outputs(string osRelease, string pm, string virt = "kvm", string? hypervisor = null)
    {
        var packages = pm == "dpkg"
            ? "dpkg\topenssh-server\t1:9.6p1-3ubuntu13\tamd64\ndpkg\tnginx\t1.24.0-2ubuntu7\tamd64\ndpkg\tcron\t3.0pl1-184\tamd64\n"
            : "rpm\topenssh-server\t8.7p1-38.el9\tx86_64\tRed Hat, Inc.\t1733000000\nrpm\tnginx\t1.20.1-20.el9\tx86_64\t(none)\t1734000000\nrpm\tcronie\t1.5.7-12.el9\tx86_64\tRed Hat, Inc.\t\n";
        return new()
        {
            ["hostname"] = "web01.corp.example\n",
            ["osrelease"] = osRelease,
            ["cpuinfo"] = "processor\t: 0\nmodel name\t: AMD EPYC 7763 64-Core Processor\nprocessor\t: 1\nmodel name\t: AMD EPYC 7763 64-Core Processor\n",
            ["meminfo"] = "MemTotal:        8030000 kB\n",
            ["dmi"] = virt == "none" ? PhysicalDmi : "sys_vendor=QEMU\nproduct_name=Standard PC (Q35 + ICH9, 2009)\nproduct_serial=\nproduct_uuid=\nchassis_type=1\nbios_vendor=SeaBIOS\nbios_version=1.16.3\nbios_date=04/01/2014\n",
            ["df"] = "Filesystem Type 1024-blocks Used Available Capacity Mounted on\n/dev/vda1 xfs 41922540 4012000 37910540 10% /\n",
            ["ipaddr"] = "2: eth0    inet 10.20.30.50/24 brd 10.20.30.255 scope global eth0\n",
            ["iplink"] = "2: eth0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500 qdisc fq_codel state UP mode DEFAULT group default qlen 1000\\    link/ether 52:54:00:12:34:56 brd ff:ff:ff:ff:ff:ff\n",
            ["route"] = "default via 10.20.30.1 dev eth0 proto static\n",
            ["packages"] = packages,
            ["uptime"] = "86400.50 170000.00\n",
            ["virt"] = virt + "\n",
            ["services"] = "sshd.service loaded active running OpenSSH server daemon\nnginx.service loaded active running nginx\ncrond.service loaded inactive dead Command Scheduler\n",
            ["unitfiles"] = "sshd.service enabled enabled\nnginx.service enabled disabled\ncrond.service disabled enabled\nsshd@.service static -\n",
            ["processes"] = "    1     0 root          12000 86400 systemd\n  812     1 root           9000 86000 sshd\n 1500     1 www-data      45000  3600 nginx: worker\n  bad line\n",
            ["timers"] = "Sat 2026-12-26 18:00:00 UTC 2h 10min Sat 2026-12-26 06:00:00 UTC 9h ago logrotate.timer logrotate.service\n" +
                         "Sun 2026-12-27 03:00:00 UTC 11h left n/a n/a backup-db.timer backup-db.service\n" +
                         "n/a n/a n/a n/a old-report.timer old-report.service\n##\ne2scrub_all\nzq-backup\n.placeholder\n",
            ["hypervisor"] = hypervisor ?? "libvirtd=0\n",
            ["osroles"] = "multi-user.target\n##\n##\n##\n##\n",
        };
    }

    [Theory]
    [MemberData(nameof(Distros))]
    public void Linux_deep_inventory_for_each_distribution(string id, string osRelease, string pm, string pretty)
    {
        var doc = UnixCollector.ParseLinux(Outputs(osRelease, pm), "Linux\nx86_64\n5.14.0-503.el9.x86_64\n", "1.1.1.175");
        Assert.Equal(("web01", pretty, id), (doc.Device.Hostname, doc.Os.Name, doc.Os.Distribution));
        Assert.Equal(("x86_64", 2, 8030000L * 1024), (doc.Os.Architecture, doc.Hardware.CpuThreads, doc.Hardware.MemoryBytes));
        Assert.Contains("EPYC", doc.Hardware.CpuName);
        Assert.Equal(("virtual", "kvm", true), (doc.Device.Chassis, doc.Hardware.VirtualPlatform, doc.Hardware.IsVirtual == true));
        Assert.Contains(doc.Network, n => n.Ipv4.Contains("10.20.30.50"));
        Assert.Contains(doc.Hardware.Volumes, v => v.Name == "/");
        // Packages with version, architecture; rpm install times
        Assert.Equal(3, doc.Software.Count);
        Assert.All(doc.Software, s => Assert.Equal(pm, s.Source));
        var ssh = doc.Software.Single(s => s.Name == "openssh-server");
        if (pm == "rpm")
        {
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1733000000), ssh.InstallDate);
            Assert.Equal("Red Hat, Inc.", ssh.Publisher);
            Assert.Null(doc.Software.Single(s => s.Name == "cronie").InstallDate);
        }
        else Assert.Null(ssh.InstallDate);
        // systemd services: state from list-units, start mode from list-unit-files
        Assert.Equal(("running", "enabled"), (doc.Services.Single(s => s.Name == "sshd").State, doc.Services.Single(s => s.Name == "sshd").StartMode));
        Assert.Equal(("dead", "disabled"), (doc.Services.Single(s => s.Name == "crond").State, doc.Services.Single(s => s.Name == "crond").StartMode));
        // Processes (no command lines), start times from elapsed seconds
        Assert.Equal(new[] { 1, 812, 1500 }, doc.Processes!.Select(p => p.Pid));
        var ng = doc.Processes!.Single(p => p.Pid == 1500);
        Assert.Equal(("nginx: worker", "www-data", 1, 45000L * 1024), (ng.Name, ng.User, ng.ParentPid!.Value, ng.MemoryBytes!.Value));
        Assert.Equal(doc.CollectedAt.AddSeconds(-3600), ng.StartedAt);
        // Timers and cron.d
        var t = doc.ScheduledTasks!;
        Assert.Equal(new[] { "logrotate", "backup-db", "old-report", "e2scrub_all", "zq-backup" }, t.Select(x => x.Name));
        Assert.Equal(("timer", true, "logrotate.service"), (t[0].Kind, t[0].BuiltIn, t[0].Path));
        Assert.Equal(new DateTimeOffset(2026, 12, 26, 18, 0, 0, TimeSpan.Zero), t[0].NextRun);
        Assert.Equal(("active", false), (t[1].State, t[1].BuiltIn));
        Assert.Equal(("inactive", (DateTimeOffset?)null), (t[2].State, t[2].NextRun));
        Assert.Equal(("cron", "/etc/cron.d", true), (t[3].Kind, t[3].Path, t[3].BuiltIn));
        Assert.False(t[4].BuiltIn);
        Assert.Null(doc.Hardware.Hypervisor);
        Assert.Equal("server", doc.Device.Category);
    }

    [Fact]
    public void Linux_inventory_is_repeatable()
    {
        var o = Outputs("ID=debian\nVERSION_ID=12\nPRETTY_NAME=Debian", "dpkg");
        var a = UnixCollector.ParseLinux(o, "Linux\nx86_64\n6.1.0-28-amd64\n", "1");
        var b = UnixCollector.ParseLinux(o, "Linux\nx86_64\n6.1.0-28-amd64\n", "1");
        b.CollectedAt = a.CollectedAt;
        foreach (var p in b.Processes!) p.StartedAt = a.Processes!.Single(x => x.Pid == p.Pid).StartedAt;
        b.Os.LastBoot = a.Os.LastBoot;
        Assert.Equal(JsonSerializer.Serialize(a), JsonSerializer.Serialize(b));
    }

    [Fact]
    public void Proxmox_and_kvm_hosts_are_hypervisor_hosts()
    {
        var pve = UnixCollector.ParseLinux(Outputs("ID=debian\nVERSION_ID=12\nPRETTY_NAME=\"Debian GNU/Linux 12 (bookworm)\"", "dpkg", virt: "none",
            hypervisor: "proxmox=pve-manager/8.3.2/3e76eec21c4a14a7 (running kernel: 6.8.12-5-pve)\nlibvirtd=0\nkvm=1\n"), "Linux\nx86_64\n6.8.12-5-pve\n", "1");
        Assert.Equal(("proxmox", "8.3.2", "hypervisor", "virtual_host"), (pve.Hardware.Hypervisor, pve.Hardware.HypervisorVersion, pve.Device.Chassis, pve.Device.Category));
        Assert.Null(pve.Hardware.VirtualPlatform);

        var kvm = UnixCollector.ParseLinux(Outputs("ID=rocky\nVERSION_ID=9.5\nPRETTY_NAME=Rocky", "rpm", virt: "none", hypervisor: "libvirtd=1\nkvm=1\n"), "Linux\nx86_64\n5.14\n", "1");
        Assert.Equal(("kvm", "virtual_host"), (kvm.Hardware.Hypervisor, kvm.Device.Category));

        // Nested: a VM with libvirt stays a VM.
        var nested = UnixCollector.ParseLinux(Outputs("ID=rocky\nVERSION_ID=9.5\nPRETTY_NAME=Rocky", "rpm", virt: "kvm", hypervisor: "libvirtd=1\nkvm=1\n"), "Linux\nx86_64\n5.14\n", "1");
        Assert.Equal(("kvm", "virtual", "server"), (nested.Hardware.Hypervisor, nested.Device.Chassis, nested.Device.Category));
    }

    [Fact]
    public void Root_only_identity_fields_come_from_the_sudo_command_when_present()
    {
        var o = Outputs("ID=debian\nVERSION_ID=12\nPRETTY_NAME=Debian", "dpkg");
        Assert.Null(UnixCollector.ParseLinux(o, "Linux\nx86_64\n6.1\n", "1").Device.SerialNumber);
        o["dmiroot"] = "product_serial=VMware-56 4d 1a 2b\nproduct_uuid=2D0E5F3A-9B1C-4E7D-8A6F-1234567890AB\n";
        var doc = UnixCollector.ParseLinux(o, "Linux\nx86_64\n6.1\n", "1");
        Assert.Equal("VMware-56 4d 1a 2b", doc.Device.SerialNumber);
        Assert.Equal("2d0e5f3a-9b1c-4e7d-8a6f-1234567890ab", doc.Device.SmbiosUuid?.ToLowerInvariant());
        Assert.Contains("sudo -n cat /sys/class/dmi/id/$f", UnixCollector.SudoDmiCommand);
        // No standard command runs sudo (reading the sudo group's members is not running sudo).
        Assert.DoesNotContain("sudo -n", string.Join(" ", UnixCollector.LinuxCommands.Values.Concat(UnixCollector.LinuxExtraCommands.Values)));
    }

    [Fact]
    public void Old_agent_without_the_new_commands_reports_nothing_rather_than_empty_lists()
    {
        var o = Outputs("ID=debian\nVERSION_ID=12\nPRETTY_NAME=Debian", "dpkg");
        o.Remove("processes"); o.Remove("timers"); o.Remove("unitfiles"); o.Remove("hypervisor");
        var doc = UnixCollector.ParseLinux(o, "Linux\nx86_64\n6.1\n", "1");
        Assert.Null(doc.Processes);
        Assert.Null(doc.ScheduledTasks);
        Assert.Equal("loaded", doc.Services.Single(s => s.Name == "sshd").StartMode);
    }
}

public sealed class Release175SecurityTests
{
    [Fact]
    public void Credential_guard_pauses_a_credential_after_the_limit()
    {
        var g = new CredentialGuard(3);
        var id = Guid.NewGuid();
        for (var i = 0; i < 2; i++) { Assert.True(g.TryBegin(id)); Assert.False(g.Rejected(id, "bad password")); }
        Assert.True(g.TryBegin(id));
        Assert.True(g.Rejected(id, "bad password"));     // third rejection pauses it
        Assert.False(g.TryBegin(id));
        Assert.True(g.IsPaused(id));
        var s = g.All[id];
        Assert.Equal((3, 3, 0, true), (s.Attempts, s.Rejected, s.Successes, s.Paused));

        var other = Guid.NewGuid();
        Assert.True(g.TryBegin(other)); g.Succeeded(other);
        Assert.False(g.IsPaused(other));

        var off = new CredentialGuard(0);
        for (var i = 0; i < 50; i++) { Assert.True(off.TryBegin(id)); Assert.False(off.Rejected(id, "x")); }
    }

    [Fact]
    public void Credential_guard_is_thread_safe()
    {
        var g = new CredentialGuard(1000);
        var id = Guid.NewGuid();
        Parallel.For(0, 500, _ => { if (g.TryBegin(id)) g.Rejected(id, "x"); });
        Assert.Equal((500, 500, false), (g.All[id].Attempts, g.All[id].Rejected, g.All[id].Paused));
    }

    [Fact]
    public void Uuid_byte_swap_matches_the_other_smbios_order()
    {
        Assert.Equal("3A5F0E2D-1C9B-7D4E-8A6F-1234567890AB", VirtualMachineStore.SwapUuid("2D0E5F3A-9B1C-4E7D-8A6F-1234567890AB"));
        Assert.Equal("2D0E5F3A-9B1C-4E7D-8A6F-1234567890AB", VirtualMachineStore.SwapUuid(VirtualMachineStore.SwapUuid("2D0E5F3A-9B1C-4E7D-8A6F-1234567890AB")));
        Assert.Null(VirtualMachineStore.SwapUuid("short"));
    }
}

/// <summary>Hyper-V VMs reported by their host and inventoried on their own are one device each, linked to the host.</summary>
public sealed class Release175DatabaseTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    [DbFact]
    public async Task Vm_seen_by_its_host_and_on_its_own_is_one_device_linked_to_the_host()
    {
        await using var c = new NpgsqlConnection(_db.AppConnection);
        await c.OpenAsync();
        var store = Release174DatabaseTests.Store();
        var lic = Release174DatabaseTests.Trial();

        // 1. The guest is inventoried first (WinRM) — Windows shows its SMBIOS UUID with the first three groups swapped.
        var guestCase = new Release175WindowsTests.WinCase("app01", "Microsoft Windows Server 2022 Standard", "10.0.20348", "20348", 3, "ServerStandard", "21H2", "Server", "Microsoft Corporation", "Virtual Machine", 3091);
        var (gw, gr) = Release175WindowsTests.Fixture(guestCase);
        var guest = WindowsCollector.Collect(gw, gr, "winrm", "1");
        guest.Device.SmbiosUuid = VirtualMachineStore.SwapUuid("2D0E5F3A-9B1C-4E7D-8A6F-1234567890AB")!.ToLowerInvariant();
        guest.Device.SerialNumber = "SN-APP01"; guest.Network[0].Mac = "00:15:5D:00:00:01"; guest.Network[0].Ipv4 = ["10.20.30.61"];
        var g = await store.ApplyAsync(c, guest, new MatchHints(Ip: System.Net.IPAddress.Parse("10.20.30.61")), lic, default);

        // 2. Then the Hyper-V host, which lists APP-01 (BIOSGUID in the other byte order) and TEST-OLD (not inventoried).
        var hostCase = new Release175WindowsTests.WinCase("hv01", "Microsoft Windows Server 2025 Datacenter", "10.0.26100", "26100", 3, "ServerDatacenter", "24H2", "Server", "Dell Inc.", "PowerEdge R760", 2605);
        var (hw, hr) = Release175WindowsTests.Fixture(hostCase, hyperV: true);
        var host = WindowsCollector.Collect(hw, hr, "winrm", "1");
        host.Network[0].Mac = "3C:FD:FE:AA:BB:99"; host.Network[0].Ipv4 = ["10.20.30.5"];
        var h = await store.ApplyAsync(c, host, new MatchHints(Ip: System.Net.IPAddress.Parse("10.20.30.5")), lic, default);

        Assert.Equal(2L, await Scalar<long>(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active'"));
        Assert.Equal("hypervisor", await Scalar<string>(c, $"SELECT device_type FROM zentriq.assets WHERE id = '{h.AssetId}'"));
        Assert.Equal(2L, await Scalar<long>(c, $"SELECT count(*) FROM zentriq.host_virtual_machines WHERE asset_id = '{h.AssetId}'"));
        Assert.Equal(g.AssetId, await Scalar<Guid?>(c, "SELECT guest_asset_id FROM zentriq.host_virtual_machines WHERE name = 'APP-01'"));
        Assert.Null(await Scalar<Guid?>(c, "SELECT guest_asset_id FROM zentriq.host_virtual_machines WHERE name = 'TEST-OLD'"));

        // 3. The guest is inventoried again: still one device, still linked. The host scanned again: same rows, no new devices.
        var g2 = await store.ApplyAsync(c, guest, new MatchHints(Ip: System.Net.IPAddress.Parse("10.20.30.61")), lic, default);
        var h2 = await store.ApplyAsync(c, host, new MatchHints(Ip: System.Net.IPAddress.Parse("10.20.30.5")), lic, default);
        Assert.Equal((g.AssetId, h.AssetId), (g2.AssetId, h2.AssetId));
        Assert.Equal(2L, await Scalar<long>(c, "SELECT count(*) FROM zentriq.assets WHERE status = 'active'"));
        Assert.Equal(2L, await Scalar<long>(c, "SELECT count(*) FROM zentriq.host_virtual_machines"));

        // 4. TEST-OLD deleted on the host: its row goes, APP-01 stays.
        host.VirtualMachines!.RemoveAll(v => v.Name == "TEST-OLD");
        await store.ApplyAsync(c, host, new MatchHints(Ip: System.Net.IPAddress.Parse("10.20.30.5")), lic, default);
        Assert.Equal("APP-01", await Scalar<string>(c, "SELECT string_agg(name, ',') FROM zentriq.host_virtual_machines"));

        // 5. Install folders are stored with the software.
        Assert.Equal(@"C:\Program Files\7-Zip\", await Scalar<string>(c, $"SELECT install_location FROM zentriq.software_inventory WHERE asset_id = '{g.AssetId}' AND name LIKE '7-Zip%'"));
        Assert.Equal(10L, await Scalar<long>(c, "SELECT (value #>> '{}')::bigint FROM zentriq.system_settings WHERE key = 'discovery.max_credential_failures'"));
    }

    private static async Task<T> Scalar<T>(NpgsqlConnection c, string sql)
    {
        await using var cmd = new NpgsqlCommand(sql, c);
        var v = await cmd.ExecuteScalarAsync();
        return v is null or DBNull ? default! : (T)v;
    }
}

public sealed class SshTargetsFactAttribute : FactAttribute
{
    public SshTargetsFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH")) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG")))
            Skip = "ZENTRIQ_TEST_SSH and ZENTRIQ_TEST_PG are needed (live SSH inventory against Linux containers and the runner).";
    }
}

/// <summary>
/// Live SSH inventory against real sshd servers (CI: the Ubuntu runner itself with systemd, and Debian 12, Rocky Linux 9,
/// AlmaLinux 9 and openSUSE Leap 15.6 containers). ZENTRIQ_TEST_SSH = "name=host:port,…"; the account and its password
/// come from ZENTRIQ_TEST_SSH_USER / ZENTRIQ_TEST_SSH_PASS (test accounts made by the workflow).
/// </summary>
public sealed class Release175SshLiveTests : IAsyncLifetime
{
    private readonly TestDatabase _db = new();
    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_PG") is { Length: > 0 })
            await new SqlMigrator(NullLogger<SqlMigrator>.Instance).MigrateAsync(_db.OwnerConnection, _db.App, "1.1.0-test");
    }
    public Task DisposeAsync() => _db.DisposeAsync();

    private static List<(string Name, string Host, int Port)> Targets() =>
        (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => { var kv = t.Split('='); var hp = kv[1].Split(':'); return (kv[0], hp[0], int.Parse(hp[1])); }).ToList();

    private static ScanCredential Cred(int port, string? pass = null, bool sudo = false) => new(Guid.NewGuid(), "ci-ssh", "ssh_password",
        Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH_USER") ?? "zqscan",
        new CredentialSecret { Password = pass ?? Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH_PASS") },
        JsonDocument.Parse(sudo ? $"{{\"port\":{port},\"sudo\":true}}" : $"{{\"port\":{port}}}").RootElement, []);

    private NpgsqlDataSource Ds() => NpgsqlDataSource.Create(_db.AppConnection);

    [SshTargetsFact]
    public async Task Ssh_inventory_of_each_distribution_is_complete_and_repeatable()
    {
        await using var ds = Ds();
        var report = new List<string>();
        foreach (var (name, host, port) in Targets())
        {
            var cred = Cred(port, sudo: name == "runner");
            var a = await SshCollector.CollectAsync(ds, host, cred, TimeSpan.FromSeconds(20), "1.1.1.175", default);
            var b = await SshCollector.CollectAsync(ds, host, cred, TimeSpan.FromSeconds(20), "1.1.1.175", default);
            var line = $"{name}: os='{a.Os.Name}' dist={a.Os.Distribution} pkgs={a.Software.Count} services={a.Services.Count} procs={a.Processes?.Count} tasks={a.ScheduledTasks?.Count} " +
                       $"cpu='{a.Hardware.CpuName}' mem={a.Hardware.MemoryBytes} vols={a.Hardware.Volumes.Count} nics={a.Network.Count} virt={a.Hardware.VirtualPlatform} serial={a.Device.SerialNumber is not null} errors={a.Errors.Count}";
            report.Add(line);
            Assert.True(a.Os.Name is not null && a.Device.Hostname is not null, line);
            Assert.True(a.Software.Count >= 50, line);
            Assert.True(a.Processes is { Count: >= 1 }, line);
            Assert.True(a.Hardware.MemoryBytes > 0 && a.Hardware.CpuName is not null, line);
            Assert.True(a.Network.Count >= 1 && a.Hardware.Volumes.Count >= 1, line);
            Assert.True(a.ScheduledTasks?.Any(t => t.Kind == "cron" && t.Name == "zq-check") == true, line);
            if (a.Software.Any(s => s.Source == "rpm")) Assert.True(a.Software.Count(s => s.InstallDate is not null) > a.Software.Count / 2, line);
            if (name == "runner")
            {
                // systemd host: services with unit-file state, timers; root-only serial via sudo -n.
                Assert.True(a.Services.Count >= 10 && a.Services.Any(s => s.StartMode == "enabled"), line);
                Assert.True(a.ScheduledTasks!.Any(t => t.Kind == "timer"), line);
                Assert.True(a.Device.SmbiosUuid is not null, line);
            }
            // Repeatable: same identity, same package set, same services.
            Assert.Equal((a.Device.Hostname, a.Os.Name, a.Os.Version, a.Device.SmbiosUuid), (b.Device.Hostname, b.Os.Name, b.Os.Version, b.Device.SmbiosUuid));
            Assert.Equal(a.Software.Select(s => s.Name + " " + s.Version).OrderBy(x => x), b.Software.Select(s => s.Name + " " + s.Version).OrderBy(x => x));
            // Services: the same set (on systemd hosts per-login units such as user@UID come and go between two sign-ins).
            var sa = a.Services.Select(s => s.Name).ToHashSet(); var sb = b.Services.Select(s => s.Name).ToHashSet();
            Assert.True(sa.Count == 0 ? sb.Count == 0 : sa.Intersect(sb).Count() >= sa.Count * 0.9, line);
        }
        Assert.True(report.Count >= 4, "targets: " + string.Join(" | ", report));
        if (Environment.GetEnvironmentVariable("ZENTRIQ_TEST_SSH_REPORT") is { Length: > 0 } path)
            await File.WriteAllTextAsync(path, "# Live SSH inventory (build 175)\n\n" + string.Join("\n", report.Select(r => "- PASS " + r)) + "\n");
    }

    [SshTargetsFact]
    public async Task Wrong_password_is_auth_failed_without_data_and_the_guard_stops_retrying()
    {
        await using var ds = Ds();
        var (_, host, port) = Targets().First(t => t.Name != "runner");
        var inv = new AgentlessInventory(ds, NullLogger<AgentlessInventory>.Instance);
        var bad = Cred(port, pass: "wrong-" + Guid.NewGuid().ToString("N")[..8]);
        var guard = new CredentialGuard(2);
        var ip = System.Net.IPAddress.Parse(host);
        var results = new List<CollectionAttempt>();
        for (var i = 0; i < 4; i++)
            results.Add(await inv.TryCollectAsync(ip, null, [port], true, [bad], TimeSpan.FromSeconds(15), default, guard));
        Assert.All(results, r => { Assert.Equal(CollectionAttempt.AuthFailed, r.Outcome); Assert.Null(r.Document); Assert.Null(r.CredentialId); });
        Assert.Contains("Credentials rejected", results[0].Detail);
        Assert.Contains("paused for this scan", results[3].Detail);
        Assert.Equal((2, 2, true), (guard.All[bad.Id].Attempts, guard.All[bad.Id].Rejected, guard.All[bad.Id].Paused));
        Assert.DoesNotContain(bad.Secret.Password!, string.Join(" ", results.Select(r => r.Detail)));
    }

    [SshTargetsFact]
    public async Task Changed_host_key_is_refused_before_credentials_are_sent()
    {
        await using var ds = Ds();
        var (_, host, port) = Targets().First(t => t.Name != "runner");
        await SshCollector.CollectAsync(ds, host, Cred(port), TimeSpan.FromSeconds(20), "1", default);   // pins the key
        await using (var cmd = ds.CreateCommand("UPDATE zentriq.ssh_known_hosts SET fingerprint = 'AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA' WHERE host = @h"))
        {
            cmd.Parameters.AddWithValue("h", $"{host}:{port}");
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }
        var ex = await Assert.ThrowsAsync<SshCollector.HostKeyMismatchException>(() => SshCollector.CollectAsync(ds, host, Cred(port), TimeSpan.FromSeconds(20), "1", default));
        Assert.Contains("Credentials were not sent", ex.Message);
    }

    [SshTargetsFact]
    public async Task Unreachable_port_times_out_without_crashing()
    {
        await using var ds = Ds();
        var inv = new AgentlessInventory(ds, NullLogger<AgentlessInventory>.Instance);
        var r = await inv.TryCollectAsync(System.Net.IPAddress.Parse("127.0.0.1"), null, [2299], true, [Cred(2299)], TimeSpan.FromSeconds(5), default, new CredentialGuard(10));
        Assert.Equal(CollectionAttempt.Failed, r.Outcome);
        Assert.Null(r.Document);
    }
}
