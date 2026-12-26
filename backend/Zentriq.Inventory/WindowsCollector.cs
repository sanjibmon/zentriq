using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Zentriq.Inventory;

/// <summary>Runs WQL queries (local System.Management in the agent, a remote CIM session over WinRM in the server).</summary>
public interface IWmiSource
{
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Query(string wmiNamespace, string wql);
}

/// <summary>Reads HKEY_LOCAL_MACHINE (64-bit view; 32-bit data via the WOW6432Node path).</summary>
public interface IRegistrySource
{
    IReadOnlyList<string> SubKeys(string path);
    string? GetString(string path, string name);
    int? GetDword(string path, string name);
}

/// <summary>
/// Windows inventory from WMI/CIM and the registry. Read-only: never calls Win32_Product (which can
/// trigger MSI self-repair) and never changes anything on the device. Each section is independent; a
/// failing section is recorded in <see cref="InventoryDocument.Errors"/> and the rest still succeeds.
/// </summary>
public static class WindowsCollector
{
    private const string Cimv2 = @"root\cimv2";
    private static readonly string[] UninstallRoots =
    {
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
        @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
    };

    public static InventoryDocument Collect(IWmiSource wmi, IRegistrySource? registry, string source, string collectorVersion, bool includeServices = true, ILocalProbe? local = null)
    {
        var doc = new InventoryDocument { Source = source, CollectorVersion = collectorVersion, CollectedAt = DateTimeOffset.UtcNow };
        int? productType = null;

        Section(doc, "computer system", () =>
        {
            var cs = First(wmi, Cimv2, "SELECT Name, DNSHostName, Domain, PartOfDomain, Manufacturer, Model, TotalPhysicalMemory, NumberOfLogicalProcessors, UserName, PCSystemType, HypervisorPresent FROM Win32_ComputerSystem");
            if (cs is null) return;
            doc.Device.Hostname = Str(cs, "DNSHostName") ?? Str(cs, "Name");
            var partOfDomain = Bool(cs, "PartOfDomain") == true;
            doc.Device.Domain = partOfDomain ? Str(cs, "Domain") : null;
            doc.Device.Fqdn = doc.Device.Domain is null ? doc.Device.Hostname : $"{doc.Device.Hostname}.{doc.Device.Domain}".ToLowerInvariant();
            doc.Device.Manufacturer = Clean(Str(cs, "Manufacturer"));
            doc.Device.Model = Clean(Str(cs, "Model"));
            doc.Hardware.MemoryBytes = Long(cs, "TotalPhysicalMemory");
            doc.Users.LoggedOn = Str(cs, "UserName");
            if (Int(cs, "PCSystemType") == 2) doc.Device.Chassis = "laptop";
        });

        // Product number (SKU) of the computer, needed for HP warranty lookups. Separate query: older Windows versions do
        // not have the property and would fail the whole computer system query.
        Section(doc, "system sku", () =>
        {
            var sku = Clean(Str(First(wmi, Cimv2, "SELECT SystemSKUNumber FROM Win32_ComputerSystem") ?? new Dictionary<string, object?>(), "SystemSKUNumber"));
            if (sku is not null && sku.Length <= 64 && !sku.Equals("System SKUNumber", StringComparison.OrdinalIgnoreCase) && !sku.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase))
                doc.Device.Sku = sku;
        }, optional: true);

        // Win32_ComputerSystem.UserName is only the console session. Servers are used over Remote Desktop, so when it
        // is empty take the most recent interactive / Remote Desktop logon session instead.
        if (doc.Users.LoggedOn is null)
            Section(doc, "logon sessions", () => doc.Users.LoggedOn = InteractiveUser(wmi), optional: true);

        Section(doc, "system product", () =>
        {
            var p = First(wmi, Cimv2, "SELECT UUID, IdentifyingNumber FROM Win32_ComputerSystemProduct");
            if (p is null) return;
            doc.Device.SmbiosUuid = NormalizeUuid(Str(p, "UUID"));
            doc.Device.SerialNumber = Clean(Str(p, "IdentifyingNumber"));
        });

        Section(doc, "bios", () =>
        {
            var b = First(wmi, Cimv2, "SELECT SerialNumber, Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS");
            if (b is null) return;
            doc.Device.SerialNumber ??= Clean(Str(b, "SerialNumber"));
            doc.Hardware.BiosVendor = Clean(Str(b, "Manufacturer"));
            doc.Hardware.BiosVersion = Str(b, "SMBIOSBIOSVersion");
            doc.Hardware.BiosDate = Date(b, "ReleaseDate");
        });

        Section(doc, "enclosure", () =>
        {
            var e = First(wmi, Cimv2, "SELECT ChassisTypes FROM Win32_SystemEnclosure");
            var types = e is null ? Array.Empty<long>() : Numbers(e, "ChassisTypes");
            doc.Device.Chassis ??= ChassisName(types);
        });

        Section(doc, "operating system", () =>
        {
            var os = First(wmi, Cimv2, "SELECT Caption, Version, BuildNumber, OSArchitecture, InstallDate, LastBootUpTime, ProductType FROM Win32_OperatingSystem");
            if (os is null) return;
            doc.Os.Family = "windows";
            doc.Os.Name = Str(os, "Caption")?.Replace("Microsoft ", "").Trim();
            doc.Os.Version = Str(os, "Version");
            doc.Os.Build = Str(os, "BuildNumber");
            doc.Os.Architecture = Str(os, "OSArchitecture");
            doc.Os.InstallDate = Date(os, "InstallDate");
            doc.Os.LastBoot = Date(os, "LastBootUpTime");
            productType = Int(os, "ProductType");
            doc.Os.IsServer = productType is 2 or 3;
        });

        Section(doc, "processor", () =>
        {
            var cpus = wmi.Query(Cimv2, "SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            if (cpus.Count == 0) return;
            doc.Hardware.CpuName = Clean(Str(cpus[0], "Name"));
            doc.Hardware.CpuCores = cpus.Sum(c => Int(c, "NumberOfCores") ?? 0);
            doc.Hardware.CpuThreads = cpus.Sum(c => Int(c, "NumberOfLogicalProcessors") ?? 0);
        });

        Section(doc, "disks", () =>
        {
            foreach (var d in wmi.Query(Cimv2, "SELECT Model, SerialNumber, Size, InterfaceType, MediaType FROM Win32_DiskDrive"))
                doc.Hardware.Disks.Add(new Disk { Model = Clean(Str(d, "Model")), Serial = Clean(Str(d, "SerialNumber")), SizeBytes = Long(d, "Size"), Interface = Str(d, "InterfaceType"), MediaType = Str(d, "MediaType") });
            foreach (var v in wmi.Query(Cimv2, "SELECT DeviceID, FileSystem, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 3"))
                doc.Hardware.Volumes.Add(new Volume { Name = Str(v, "DeviceID"), FileSystem = Str(v, "FileSystem"), SizeBytes = Long(v, "Size"), FreeBytes = Long(v, "FreeSpace") });
        });

        Section(doc, "bitlocker", () =>
        {
            var vols = wmi.Query(@"root\cimv2\Security\MicrosoftVolumeEncryption", "SELECT DriveLetter, ProtectionStatus FROM Win32_EncryptableVolume");
            foreach (var v in vols)
            {
                var letter = Str(v, "DriveLetter");
                var vol = doc.Hardware.Volumes.FirstOrDefault(x => string.Equals(x.Name, letter, StringComparison.OrdinalIgnoreCase));
                if (vol is not null) vol.Encrypted = Int(v, "ProtectionStatus") == 1;
            }
            var system = doc.Hardware.Volumes.FirstOrDefault(v => string.Equals(v.Name, "C:", StringComparison.OrdinalIgnoreCase));
            doc.Security.DiskEncryption = system?.Encrypted;
        }, optional: true);

        Section(doc, "tpm", () =>
        {
            var t = First(wmi, @"root\cimv2\Security\MicrosoftTpm", "SELECT IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm");
            doc.Hardware.TpmPresent = t is not null;
            if (t is not null) doc.Hardware.TpmVersion = Str(t, "SpecVersion")?.Split(',')[0].Trim();
        }, optional: true);

        Section(doc, "network", () =>
        {
            foreach (var n in wmi.Query(Cimv2, "SELECT Description, MACAddress, IPAddress, DefaultIPGateway, DHCPEnabled FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = TRUE"))
            {
                var ips = Strings(n, "IPAddress");
                doc.Network.Add(new NetworkAdapter
                {
                    Name = Str(n, "Description"),
                    Mac = NormalizeMac(Str(n, "MACAddress")),
                    Ipv4 = ips.Where(i => i.Contains(".")).ToList(),
                    Ipv6 = ips.Where(i => i.Contains(":")).ToList(),
                    Gateway = Strings(n, "DefaultIPGateway").FirstOrDefault(),
                    Dhcp = Bool(n, "DHCPEnabled"),
                });
            }
        });

        if (registry is not null)
        {
            Section(doc, "software", () => doc.Software.AddRange(ReadUninstallKeys(registry)));
            Section(doc, "firewall", () =>
            {
                var domain = registry.GetDword(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\DomainProfile", "EnableFirewall");
                var std = registry.GetDword(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall");
                var pub = registry.GetDword(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile", "EnableFirewall");
                if (domain is not null || std is not null || pub is not null) doc.Security.FirewallEnabled = (domain ?? 1) == 1 && (std ?? 1) == 1 && (pub ?? 1) == 1;
                var sb = registry.GetDword(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled");
                if (sb is not null) doc.Security.SecureBoot = sb == 1;
            }, optional: true);
        }

        // Full OS build (10.0.17763 + UBR) and feature update from the registry: the build alone does not say which
        // monthly cumulative update is installed, and that is what Windows vulnerability matching compares.
        if (registry is not null && doc.Os.Family == "windows")
            Section(doc, "os build", () =>
            {
                const string cv = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
                doc.Os.Ubr = registry.GetDword(cv, "UBR");
                doc.Os.DisplayVersion = registry.GetString(cv, "DisplayVersion") ?? registry.GetString(cv, "ReleaseId");
                doc.Os.InstallationType = registry.GetString(cv, "InstallationType");
                doc.Os.EditionId = registry.GetString(cv, "EditionID");
            }, optional: true);

        // Security settings for Security Configuration (read-only; nothing is changed on the device).
        if (registry is not null && doc.Os.Family == "windows")
            Section(doc, "security settings", () => ReadHardening(doc, registry), optional: true);

        Section(doc, "patches", () =>
        {
            foreach (var q in wmi.Query(Cimv2, "SELECT HotFixID, Description, InstalledOn FROM Win32_QuickFixEngineering"))
            {
                var id = Str(q, "HotFixID");
                if (string.IsNullOrEmpty(id) || id == "File 1") continue;
                doc.Patches.Add(new PatchItem { Id = id!, Description = Str(q, "Description"), InstalledOn = ParseLooseDate(Str(q, "InstalledOn")) });
            }
        });

        if (includeServices)
            Section(doc, "services", () =>
            {
                foreach (var s in wmi.Query(Cimv2, "SELECT Name, DisplayName, State, StartMode, StartName, PathName, ProcessId FROM Win32_Service"))
                    doc.Services.Add(new ServiceItem
                    {
                        Name = Str(s, "Name") ?? "", DisplayName = Str(s, "DisplayName"), State = Str(s, "State"), StartMode = Str(s, "StartMode"),
                        Account = Str(s, "StartName"), Path = Trim(Str(s, "PathName"), 400), Pid = Int(s, "ProcessId") is > 0 and var pid ? pid : null,
                    });
            });

        // Running processes: name, ID, parent, executable, memory, start time. Command lines are not read: they can hold
        // passwords and keys. Without administrator rights Windows hides the path of other users' processes.
        if (includeServices)
            Section(doc, "processes", () =>
            {
                var list = new List<ProcessItem>();
                foreach (var p in wmi.Query(Cimv2, "SELECT Name, ProcessId, ParentProcessId, ExecutablePath, CreationDate, WorkingSetSize FROM Win32_Process"))
                {
                    var pid = Int(p, "ProcessId") ?? 0;
                    var name = Str(p, "Name");
                    if (pid == 0 || name is null) continue;
                    list.Add(new ProcessItem
                    {
                        Name = name, Pid = pid, ParentPid = Int(p, "ParentProcessId"), Path = Trim(Str(p, "ExecutablePath"), 400),
                        MemoryBytes = Long(p, "WorkingSetSize"), StartedAt = Date(p, "CreationDate"),
                    });
                }
                doc.Processes = list.OrderByDescending(x => x.MemoryBytes ?? 0).Take(1000).ToList();
            }, optional: true);

        // Scheduled tasks (Task Scheduler CIM provider, Windows 8 / Server 2012 and later).
        if (includeServices)
            Section(doc, "scheduled tasks", () =>
            {
                var list = new List<ScheduledTaskItem>();
                foreach (var t in wmi.Query(@"root\Microsoft\Windows\TaskScheduler", "SELECT TaskName, TaskPath, State, Author FROM MSFT_ScheduledTask"))
                {
                    var name = Str(t, "TaskName");
                    if (name is null) continue;
                    var path = Str(t, "TaskPath") ?? "\\";
                    list.Add(new ScheduledTaskItem
                    {
                        Name = name, Path = path, Kind = "task", Author = Trim(Str(t, "Author"), 200),
                        State = Int(t, "State") switch { 1 => "Disabled", 2 => "Queued", 3 => "Ready", 4 => "Running", _ => "Unknown" },
                        BuiltIn = path.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase),
                    });
                }
                doc.ScheduledTasks = list.OrderBy(x => x.BuiltIn).ThenBy(x => x.Path, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(1000).ToList();
            }, optional: true);

        // Listening TCP ports with the owning process (build 176): which AI runtime serves which port.
        if (includeServices)
            Section(doc, "listening ports", () =>
            {
                var names = (doc.Processes ?? new List<ProcessItem>()).GroupBy(x => x.Pid).ToDictionary(g => g.Key, g => g.First().Name);
                var list = new List<ListeningPort>();
                foreach (var c in wmi.Query(@"root\StandardCimv2", "SELECT LocalAddress, LocalPort, OwningProcess FROM MSFT_NetTCPConnection WHERE State = 2"))
                {
                    var port = Int(c, "LocalPort") ?? 0;
                    if (port <= 0) continue;
                    var pid = Int(c, "OwningProcess");
                    var addr = Str(c, "LocalAddress");
                    if (list.Any(x => x.Port == port && x.Address == addr)) continue;
                    list.Add(new ListeningPort { Port = port, Address = addr, Pid = pid, Process = pid is { } i && names.TryGetValue(i, out var n) ? n : null });
                }
                doc.Listening = list.OrderBy(x => x.Port).Take(500).ToList();
            }, optional: true);

        // Store (MSIX / AppX) apps of every user, from the machine's own list (build 176): ChatGPT, Copilot, Claude …
        if (registry is not null && doc.Os.Family == "windows")
            Section(doc, "store apps", () =>
            {
                const string store = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Appx\AppxAllUserStore";
                var pkgs = new List<PackageItem>();
                foreach (var sid in registry.SubKeys(store).Where(k => k.StartsWith("S-1-5-21-", StringComparison.Ordinal)))
                    foreach (var full in registry.SubKeys(store + "\\" + sid))
                        if (ParseAppx(full) is { } pk && !pkgs.Any(x => x.Name == pk.Name && x.User == sid))
                        {
                            pk.User = sid;
                            pkgs.Add(pk);
                        }
                if (pkgs.Count > 0) (doc.Packages ??= new List<PackageItem>()).AddRange(pkgs.Take(3000));
            }, optional: true);

        // On the device itself (the agent): Python and Node.js packages, editor extensions, containers and the
        // local AI runtime endpoints (build 176). Not available over WinRM (no file access).
        if (local is not null && includeServices)
            Section(doc, "local packages", () => WindowsLocalScan.Scan(doc, local), optional: true);

        // Hyper-V host: the virtual machines it runs (root\virtualization\v2 exists only with the Hyper-V role). The BIOS
        // GUID of each VM is the SMBIOS UUID its guest reports, so the guest's own record is linked, never duplicated.
        if (doc.Os.Family == "windows")
            Section(doc, "hyper-v", () =>
            {
                const string ns = @"root\virtualization\v2";
                var states = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in wmi.Query(ns, "SELECT Name, EnabledState FROM Msvm_ComputerSystem WHERE Caption = 'Virtual Machine'"))
                    if (Str(c, "Name") is { } id)
                        states[id] = Int(c, "EnabledState") switch { 2 => "running", 3 => "off", 32768 => "paused", 32769 => "saved", 6 => "saved", _ => "other" };
                var vms = new List<VirtualMachineItem>();
                foreach (var v in wmi.Query(ns, "SELECT ElementName, VirtualSystemIdentifier, BIOSGUID, VirtualSystemSubType FROM Msvm_VirtualSystemSettingData WHERE VirtualSystemType = 'Microsoft:Hyper-V:System:Realized'"))
                {
                    var id = Str(v, "VirtualSystemIdentifier");
                    vms.Add(new VirtualMachineItem
                    {
                        Name = Str(v, "ElementName") ?? id ?? "?", Id = id, BiosUuid = NormalizeUuid(Str(v, "BIOSGUID")?.Trim('{', '}')),
                        State = id is not null && states.TryGetValue(id, out var st) ? st : null,
                        Generation = Str(v, "VirtualSystemSubType") switch { "Microsoft:Hyper-V:SubType:2" => "2", "Microsoft:Hyper-V:SubType:1" => "1", _ => null },
                    });
                }
                doc.Hardware.Hypervisor = "hyper-v";
                doc.VirtualMachines = vms.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(2000).ToList();
            }, optional: true);

        // Windows and Office activation (Software License Management: genuine / licensed check) with the last five
        // characters of each product key.
        if (doc.Os.Family == "windows")
            Section(doc, "activation", () => doc.Licenses = Activation(wmi), optional: true);

        // Product keys the device keeps in full (firmware, Windows, Office from an installer package, other software).
        // The server stores them encrypted and apart from the inventory document.
        if (doc.Os.Family == "windows" && registry is not null)
            Section(doc, "product keys", () => doc.ProductKeys = ProductKeys.Collect(wmi, registry, doc.Os.Name, doc.Software), optional: true);

        // Web applications in use (Web Apps & Accounts): host names in the DNS client cache. The server keeps only the
        // names that belong to a known web application and discards the rest.
        if (includeServices && doc.Os.Family == "windows")
            Section(doc, "web applications", () =>
            {
                var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in wmi.Query(@"root\StandardCimv2", "SELECT Entry, Type FROM MSFT_DNSClientCache"))
                {
                    var t = Long(r, "Type");
                    if (t is not (1 or 5 or 28)) continue;   // A, CNAME, AAAA
                    if (WebHost(Str(r, "Entry")) is { } h) hosts.Add(h);
                    if (hosts.Count >= 1000) break;
                }
                doc.WebHosts = hosts.OrderBy(h => h, StringComparer.Ordinal).ToList();
            }, optional: true);

        Section(doc, "antivirus", () =>
        {
            if (productType == 1)
            {
                foreach (var av in wmi.Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
                {
                    var state = Long(av, "productState") ?? 0;
                    doc.Security.Antivirus.Add(new AntivirusProduct { Name = Str(av, "displayName") ?? "Antivirus", Enabled = ((state >> 12) & 0xF) == 1, UpToDate = ((state >> 4) & 0xF) == 0 });
                }
            }
            if (doc.Security.Antivirus.Count == 0)
            {
                var d = First(wmi, @"root\Microsoft\Windows\Defender", "SELECT AntivirusEnabled, AntivirusSignatureAge FROM MSFT_MpComputerStatus");
                if (d is not null)
                    doc.Security.Antivirus.Add(new AntivirusProduct { Name = "Microsoft Defender Antivirus", Enabled = Bool(d, "AntivirusEnabled"), UpToDate = (Long(d, "AntivirusSignatureAge") ?? 99) <= 7 });
            }
        }, optional: true);

        Section(doc, "local accounts", () =>
        {
            if (productType == 2) return; // domain controllers have no local accounts
            var h = doc.Security.Hardening ??= new HardeningInfo();
            foreach (var a in wmi.Query(Cimv2, "SELECT SID, Disabled FROM Win32_UserAccount WHERE LocalAccount = TRUE"))
            {
                var sid = Str(a, "SID") ?? "";
                var enabled = Bool(a, "Disabled") is { } d ? !d : (bool?)null;
                if (sid.EndsWith("-501", StringComparison.Ordinal)) h.GuestEnabled = enabled;
                else if (sid.EndsWith("-500", StringComparison.Ordinal)) h.BuiltinAdminEnabled = enabled;
            }
        }, optional: true);

        Section(doc, "defender", () =>
        {
            var d = First(wmi, @"root\Microsoft\Windows\Defender", "SELECT RealTimeProtectionEnabled, AntivirusSignatureAge, IsTamperProtected FROM MSFT_MpComputerStatus");
            if (d is null) return;
            var h = doc.Security.Hardening ??= new HardeningInfo();
            h.DefenderRealtime = Bool(d, "RealTimeProtectionEnabled");
            h.DefenderSignatureAgeDays = Int(d, "AntivirusSignatureAge");
            h.TamperProtection = Bool(d, "IsTamperProtected");
        }, optional: true);

        Section(doc, "device guard", () =>
        {
            var g = First(wmi, @"root\Microsoft\Windows\DeviceGuard", "SELECT SecurityServicesRunning FROM Win32_DeviceGuard");
            if (g is null) return;
            var running = g.TryGetValue("SecurityServicesRunning", out var v) ? v : null;
            var list = running is System.Collections.IEnumerable e && running is not string ? e.Cast<object?>().Select(x => Convert.ToInt64(x, CultureInfo.InvariantCulture)).ToList() : new List<long>();
            (doc.Security.Hardening ??= new HardeningInfo()).CredentialGuard = list.Contains(1);
        }, optional: true);

        Section(doc, "local administrators", () =>
        {
            if (productType == 2) return; // domain controllers have no local groups
            var group = First(wmi, Cimv2, "SELECT Name, Domain FROM Win32_Group WHERE LocalAccount = TRUE AND SID = 'S-1-5-32-544'");
            if (group is null) return;
            var gName = Str(group, "Name")!.Replace("'", "''");
            var gDomain = Str(group, "Domain")!.Replace("'", "''");
            foreach (var m in wmi.Query(Cimv2, $"SELECT PartComponent FROM Win32_GroupUser WHERE GroupComponent = \"Win32_Group.Domain='{gDomain}',Name='{gName}'\""))
            {
                var part = Str(m, "PartComponent") ?? "";
                var dom = Between(part, "Domain=\"", "\"");
                var name = Between(part, "Name=\"", "\"");
                if (name is not null) doc.Users.LocalAdmins.Add(dom is null ? name : $"{dom}\\{name}");
            }
        }, optional: true);

        Classify(doc);
        return doc;
    }

    /// <summary>Reads Windows security settings from HKLM (policy values first, then the effective setting).</summary>
    internal static void ReadHardening(InventoryDocument doc, IRegistrySource r)
    {
        var h = doc.Security.Hardening ??= new HardeningInfo();
        bool? Is(int? v, int on) => v is null ? null : v == on;
        var build = int.TryParse(doc.Os.Build, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) ? b : 0;

        const string fw = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
        const string fwPol = @"SOFTWARE\Policies\Microsoft\WindowsFirewall\";
        bool? Fw(string profile, string policyProfile) => Is(r.GetDword(fwPol + policyProfile, "EnableFirewall"), 1) ?? Is(r.GetDword(fw + profile, "EnableFirewall"), 1);
        h.FirewallDomain = Fw("DomainProfile", "DomainProfile");
        h.FirewallPrivate = Fw("StandardProfile", "PrivateProfile");
        h.FirewallPublic = Fw("PublicProfile", "PublicProfile");

        const string sys = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        h.UacEnabled = Is(r.GetDword(sys, "EnableLUA"), 1) ?? true;          // absent = default (on)
        h.UacAdminPrompt = r.GetDword(sys, "ConsentPromptBehaviorAdmin");
        h.InactivityTimeoutSecs = r.GetDword(sys, "InactivityTimeoutSecs");

        // SMBv1: server parameter, or the SMB1 client driver still installed and not disabled.
        var smb1Server = r.GetDword(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1");
        var smb1Driver = r.GetDword(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start");
        h.Smb1Enabled = smb1Server == 1 || (smb1Driver is not null && smb1Driver != 4) || (smb1Server is null && smb1Driver is null && build > 0 && build < 16299);
        h.SmbSigningRequired = Is(r.GetDword(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "RequireSecuritySignature"), 1) ?? false;

        const string ts = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
        var deny = r.GetDword(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "fDenyTSConnections") ?? r.GetDword(ts, "fDenyTSConnections");
        h.RdpEnabled = deny is null ? null : deny == 0;
        h.RdpNla = Is(r.GetDword(@"SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services", "UserAuthentication"), 1)
                   ?? Is(r.GetDword(ts + @"\WinStations\RDP-Tcp", "UserAuthentication"), 1);
        h.RdpPort = r.GetDword(ts + @"\WinStations\RDP-Tcp", "PortNumber");

        h.LlmnrDisabled = Is(r.GetDword(@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient", "EnableMulticast"), 0) ?? false;
        var autorun = r.GetDword(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun")
                      ?? r.GetDword(@"SOFTWARE\Policies\Microsoft\Windows\Explorer", "NoAutoplayfornonVolume");
        h.AutorunDisabled = autorun is null ? false : autorun == 255 || autorun == 1;

        h.WDigestCleartext = Is(r.GetDword(@"SYSTEM\CurrentControlSet\Control\SecurityProviders\WDigest", "UseLogonCredential"), 1) ?? false;
        const string lsa = @"SYSTEM\CurrentControlSet\Control\Lsa";
        var ppl = r.GetDword(lsa, "RunAsPPL");
        h.LsaProtection = ppl is 1 or 2;
        h.LmCompatibilityLevel = r.GetDword(lsa, "LmCompatibilityLevel") ?? 3;   // Windows default
        h.NoLmHash = Is(r.GetDword(lsa, "NoLMHash"), 1) ?? true;

        // Server-side protocols. Absent = Windows default: TLS 1.0/1.1 are off by default from Windows 11 24H2 / Server 2025 (build 26100).
        const string sch = @"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols\";
        bool? Proto(string name, bool defaultOn)
        {
            var en = r.GetDword(sch + name + @"\Server", "Enabled");
            var dis = r.GetDword(sch + name + @"\Server", "DisabledByDefault");
            if (en == 0 || dis == 1) return false;
            if (en is not null && en != 0) return true;
            return defaultOn;
        }
        h.Tls10Enabled = Proto("TLS 1.0", build < 26100);
        h.Tls11Enabled = Proto("TLS 1.1", build < 26100);
        h.Ssl3Enabled = Proto("SSL 3.0", false);

        h.AutoUpdateDisabled = Is(r.GetDword(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate"), 1) ?? false;
        h.ScriptBlockLogging = Is(r.GetDword(@"SOFTWARE\Policies\Microsoft\Windows\PowerShell\ScriptBlockLogging", "EnableScriptBlockLogging"), 1) ?? false;
    }

    public static IEnumerable<SoftwareItem> ReadUninstallKeys(IRegistrySource registry)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Machine-wide keys, then the per-user keys of the user profiles that are loaded (build 176: ChatGPT, Claude,
        // Cursor, Windsurf and many developer tools install for one user only).
        var roots = UninstallRoots.Select(r => (Root: r, Sid: (string?)null)).ToList();
        IReadOnlyList<string> sids;
        try { sids = registry.SubKeys("HKU"); } catch (Exception) { sids = new string[0]; }
        foreach (var sid in sids.Where(x => x.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !x.EndsWith("_Classes", StringComparison.Ordinal)))
            roots.Add(("HKU\\" + sid + "\\" + UninstallRoots[0], sid));
        foreach (var (root, sid) in roots)
        {
            var arch = sid is not null ? null : root.Contains("WOW6432Node") ? "x86" : "x64";
            IReadOnlyList<string> keys;
            try { keys = registry.SubKeys(root); } catch (Exception) { continue; }
            foreach (var k in keys)
            {
                var path = root + "\\" + k;
                var name = registry.GetString(path, "DisplayName");
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (registry.GetDword(path, "SystemComponent") == 1) continue;              // hidden components
                if (!string.IsNullOrEmpty(registry.GetString(path, "ParentKeyName"))) continue; // updates of another product
                var version = registry.GetString(path, "DisplayVersion");
                if (!seen.Add(name!.Trim() + "|" + version + "|" + arch)) continue;
                yield return new SoftwareItem
                {
                    Name = name.Trim(),
                    Version = version?.Trim(),
                    Publisher = registry.GetString(path, "Publisher")?.Trim(),
                    InstallDate = ParseYyyyMmDd(registry.GetString(path, "InstallDate")),
                    Architecture = arch,
                    Source = "registry",
                    InstallLocation = Trim(registry.GetString(path, "InstallLocation")?.Trim().Trim('"'), 400),
                    Key = Trim(k, 200),
                    UserSid = sid,
                };
            }
        }
    }

    /// <summary>Asset category and virtualization from the collected facts.</summary>
    public static void Classify(InventoryDocument doc)
    {
        var model = (doc.Device.Model ?? "") + " " + (doc.Device.Manufacturer ?? "");
        doc.Hardware.IsVirtual ??= IsVirtualModel(model);
        // VirtualBox, Hyper-V and others report a laptop chassis (PCSystemType 2) or pass the host battery through; a VM is a VM.
        if (doc.Hardware.IsVirtual == true)
        {
            doc.Device.Chassis = "virtual";
            doc.Hardware.VirtualPlatform ??= VirtualPlatform(doc.Device.Manufacturer, doc.Device.Model, doc.Hardware.BiosVersion);
        }
        doc.Device.Category = doc.Os.IsServer == true ? "server" : doc.Os.Family is "windows" or "macos" ? "endpoint" : doc.Device.Category;
        // A physical server running a hypervisor (Hyper-V role, Proxmox VE, KVM / libvirt) is a hypervisor host. A Windows
        // laptop or desktop with Hyper-V turned on stays an endpoint (its virtual machines are still listed).
        if (doc.Hardware.Hypervisor is not null && doc.Hardware.IsVirtual != true && (doc.Os.Family != "windows" || doc.Os.IsServer == true))
        {
            doc.Device.Chassis = "hypervisor";
            doc.Device.Category = "virtual_host";
        }
    }

    /// <summary>The virtualization platform of a virtual machine, from its manufacturer, model and BIOS.</summary>
    /// <summary>"OpenAI.ChatGPT-Desktop_1.2025.112.0_x64__2p2nqsd0c76g0" → name OpenAI.ChatGPT-Desktop, version 1.2025.112.0.</summary>
    public static PackageItem? ParseAppx(string fullName)
    {
        var p = fullName.Split('_');
        if (p.Length < 5 || p[0].Length == 0) return null;
        return new PackageItem { Ecosystem = "appx", Name = p[0], Version = p[1].Length > 0 ? p[1] : null, Location = p[4] };
    }

    public static string? VirtualPlatform(string? manufacturer, string? model, string? biosVersion)
    {
        var s = ((manufacturer ?? "") + " " + (model ?? "") + " " + (biosVersion ?? "")).ToLowerInvariant();
        if (s.Contains("vmware")) return "vmware";
        if (s.Contains("virtualbox") || s.Contains("innotek")) return "virtualbox";
        if (s.Contains("parallels")) return "parallels";
        if (s.Contains("amazon ec2") || s.Contains("amazon")) return "aws";
        if (s.Contains("google")) return "gcp";
        if (s.Contains("xen") || s.Contains("hvm domu")) return "xen";
        if (s.Contains("qemu") || s.Contains("kvm") || s.Contains("proxmox") || s.Contains("bochs") || s.Contains("openstack")) return "kvm";
        if (s.Contains("microsoft") && s.Contains("virtual")) return "hyperv";
        return s.Trim().Length == 0 ? null : "other";
    }

    /// <summary>systemd-detect-virt names → the platforms above (containers keep their own name).</summary>
    public static string? VirtualPlatformFromSystemd(string? v) => (v ?? "").Trim() switch
    {
        "" or "none" => null,
        "kvm" or "qemu" or "bochs" => "kvm",
        "vmware" => "vmware",
        "microsoft" => "hyperv",
        "oracle" => "virtualbox",
        "xen" => "xen",
        "amazon" => "aws",
        "google" => "gcp",
        "parallels" => "parallels",
        var other => other,
    };

    private static string? Trim(string? s, int max) => s is null ? null : s.Length <= max ? s : s.Substring(0, max);

    public static bool IsVirtualModel(string s)
    {
        s = s.ToLowerInvariant();
        return s.Contains("virtual machine") || s.Contains("vmware") || s.Contains("virtualbox") || s.Contains("kvm") || s.Contains("qemu")
               || s.Contains("hvm domu") || s.Contains("xen") || s.Contains("bochs") || s.Contains("parallels") || s.Contains("google compute engine")
               || s.Contains("amazon ec2") || s.Contains("openstack");
    }

    public static string? ChassisName(long[] types)
    {
        foreach (var t in types)
        {
            if (t is 8 or 9 or 10 or 11 or 12 or 14 or 18 or 21 or 30 or 31 or 32) return "laptop";
            if (t is 17 or 22 or 23 or 25 or 28 or 29) return "server";
            if (t is 3 or 4 or 5 or 6 or 7 or 13 or 15 or 16 or 24 or 33 or 34 or 35 or 36) return "desktop";
        }
        return types.Length == 0 ? null : "other";
    }

    // ---- activation (SoftwareLicensingProduct) ---------------------------------------------------------

    private const string WindowsAppId = "55c92734-d682-4d71-983e-d6ec3f16059f";
    private const string OfficeAppId = "0ff1ce15-a989-479d-af46-f275c6370663";

    /// <summary>Activation of Windows and Office products that have a product key installed.</summary>
    internal static List<LicenseItem> Activation(IWmiSource wmi)
    {
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows;
        try { rows = wmi.Query(Cimv2, "SELECT Name, Description, LicenseStatus, PartialProductKey, ProductKeyChannel, GracePeriodRemaining, LicenseFamily, ApplicationID FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL"); }
        catch (Exception) { rows = wmi.Query(Cimv2, "SELECT Name, Description, LicenseStatus, PartialProductKey, GracePeriodRemaining, LicenseFamily, ApplicationID FROM SoftwareLicensingProduct WHERE PartialProductKey IS NOT NULL"); }
        var list = new List<LicenseItem>();
        foreach (var r in rows)
        {
            var app = (Str(r, "ApplicationID") ?? "").ToLowerInvariant();
            var description = Str(r, "Description");
            list.Add(new LicenseItem
            {
                Product = Clean(Str(r, "Name")) ?? "Unknown product",
                Description = Clean(description),
                Application = app == WindowsAppId ? "windows" : app == OfficeAppId ? "office" : "other",
                Family = Clean(Str(r, "LicenseFamily")),
                Channel = Clean(Str(r, "ProductKeyChannel")) ?? ChannelFromDescription(description),
                Status = LicenseStatusName(Long(r, "LicenseStatus")),
                PartialKey = Clean(Str(r, "PartialProductKey")),
                GraceMinutes = Long(r, "GracePeriodRemaining"),
            });
        }
        // The licence embedded in the firmware by the manufacturer (OEM activation 3.0): its description only.
        try
        {
            var svc = First(wmi, Cimv2, "SELECT OA3xOriginalProductKeyDescription FROM SoftwareLicensingService");
            if (Clean(svc is null ? null : Str(svc, "OA3xOriginalProductKeyDescription")) is { } oem)
                list.Add(new LicenseItem { Product = "Firmware (OEM) licence", Description = oem, Application = "firmware", Channel = ChannelFromDescription(oem) ?? "OEM", Status = "embedded" });
        }
        catch (Exception) { /* older Windows */ }
        return list;
    }

    /// <summary>SoftwareLicensingProduct.LicenseStatus as a name.</summary>
    public static string LicenseStatusName(long? status) => status switch
    {
        0 => "unlicensed", 1 => "licensed", 2 => "oob_grace", 3 => "oot_grace", 4 => "non_genuine_grace", 5 => "notification", 6 => "extended_grace",
        _ => "unknown",
    };

    /// <summary>"Windows(R) Operating System, RETAIL channel" → "Retail"; "VOLUME_KMSCLIENT channel" → "Volume:GVLK".</summary>
    public static string? ChannelFromDescription(string? description)
    {
        if (string.IsNullOrEmpty(description)) return null;
        var d = description!.ToUpperInvariant();
        if (d.Contains("KMSCLIENT")) return "Volume:GVLK";
        if (d.Contains("MAK")) return "Volume:MAK";
        if (d.Contains("OEM")) return "OEM";
        if (d.Contains("RETAIL")) return "Retail";
        if (d.Contains("TIMEBASED_SUB") || d.Contains("SUBSCRIPTION")) return "Subscription";
        if (d.Contains("VOLUME")) return "Volume";
        return null;
    }

    /// <summary>A DNS name that can belong to a web application: lower case, at least two labels, not an address or a reverse / local name.</summary>
    public static string? WebHost(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var h = name!.Trim().TrimEnd('.').ToLowerInvariant();
        if (h.Length > 253 || h.IndexOf('.') <= 0 || h.EndsWith(".arpa") || h.EndsWith(".local") || h.EndsWith(".lan") || h.EndsWith(".internal") || h.EndsWith(".localdomain")) return null;
        if (System.Net.IPAddress.TryParse(h, out _)) return null;
        foreach (var c in h) if (!(c is >= 'a' and <= 'z' || c is >= '0' and <= '9' || c is '-' or '.' or '_')) return null;
        return h;
    }

    // ---- value helpers (System.Management and MMI return slightly different CLR types) --------

    private static void Section(InventoryDocument doc, string name, Action body, bool optional = false)
    {
        try { body(); }
        catch (Exception ex) { if (!optional) doc.Errors.Add($"{name}: {ex.GetType().Name}: {Short(ex.Message)}"); }
    }

    private static string Short(string s) => s.Length > 200 ? s.Substring(0, 200) : s;

    private static IReadOnlyDictionary<string, object?>? First(IWmiSource wmi, string ns, string wql) => wmi.Query(ns, wql).FirstOrDefault();

    private static readonly System.Text.RegularExpressions.Regex RefDomain = new("Domain\\s*=\\s*\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex RefName = new("(?<![A-Za-z])Name\\s*=\\s*\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private static readonly System.Text.RegularExpressions.Regex RefLogonId = new("LogonId\\s*=\\s*\"?(\\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// User of the newest interactive (2), Remote Desktop (10) or cached interactive (11) logon session, as DOMAIN\user.
    /// References are strings locally ("Win32_Account.Domain=\"X\",Name=\"y\"") and CIM instances over WinRM, whose text
    /// form has the same key = "value" pairs. Windows' own sessions (DWM-*, UMFD-*) are ignored.
    /// </summary>
    internal static string? InteractiveUser(IWmiSource wmi)
    {
        var sessions = new Dictionary<string, DateTimeOffset>();
        foreach (var r in wmi.Query(Cimv2, "SELECT LogonId, LogonType, StartTime FROM Win32_LogonSession WHERE LogonType = 2 OR LogonType = 10 OR LogonType = 11"))
        {
            var id = Convert.ToString(r.TryGetValue("LogonId", out var v) ? v : null, CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(id)) sessions[id!] = Date(r, "StartTime") ?? DateTimeOffset.MinValue;
        }
        if (sessions.Count == 0) return null;
        string? best = null;
        var bestStart = DateTimeOffset.MinValue;
        foreach (var r in wmi.Query(Cimv2, "SELECT Antecedent, Dependent FROM Win32_LoggedOnUser"))
        {
            var dep = Convert.ToString(r.TryGetValue("Dependent", out var d) ? d : null, CultureInfo.InvariantCulture) ?? "";
            var ant = Convert.ToString(r.TryGetValue("Antecedent", out var a) ? a : null, CultureInfo.InvariantCulture) ?? "";
            var lid = RefLogonId.Match(dep);
            if (!lid.Success || !sessions.TryGetValue(lid.Groups[1].Value, out var start)) continue;
            var name = RefName.Match(ant);
            if (!name.Success) continue;
            var user = name.Groups[1].Value;
            var domain = RefDomain.Match(ant) is { Success: true } dm ? dm.Groups[1].Value : null;
            if (user.Length == 0 || user.StartsWith("DWM-", StringComparison.OrdinalIgnoreCase) || user.StartsWith("UMFD-", StringComparison.OrdinalIgnoreCase)
                || string.Equals(domain, "Window Manager", StringComparison.OrdinalIgnoreCase) || string.Equals(domain, "Font Driver Host", StringComparison.OrdinalIgnoreCase)) continue;
            if (best is null || start > bestStart) { best = string.IsNullOrEmpty(domain) ? user : domain + "\\" + user; bestStart = start; }
        }
        return best;
    }

    internal static string? Str(IReadOnlyDictionary<string, object?> r, string k) =>
        r.TryGetValue(k, out var v) && v is not null ? (v is string s ? (s.Length == 0 ? null : s) : Convert.ToString(v, CultureInfo.InvariantCulture)) : null;

    internal static long? Long(IReadOnlyDictionary<string, object?> r, string k)
    {
        if (!r.TryGetValue(k, out var v) || v is null) return null;
        try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); } catch (Exception) { return null; }
    }

    internal static int? Int(IReadOnlyDictionary<string, object?> r, string k) => Long(r, k) is { } l ? (int)Math.Min(int.MaxValue, l) : null;

    internal static bool? Bool(IReadOnlyDictionary<string, object?> r, string k)
    {
        if (!r.TryGetValue(k, out var v) || v is null) return null;
        if (v is bool b) return b;
        return bool.TryParse(Convert.ToString(v, CultureInfo.InvariantCulture), out var p) ? p : null;
    }

    internal static DateTimeOffset? Date(IReadOnlyDictionary<string, object?> r, string k)
    {
        if (!r.TryGetValue(k, out var v) || v is null) return null;
        if (v is DateTime dt) return new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime());
        if (v is DateTimeOffset dto) return dto.ToUniversalTime();
        return ParseCimDate(Convert.ToString(v, CultureInfo.InvariantCulture));
    }

    /// <summary>CIM datetime "yyyyMMddHHmmss.ffffff+UUU" (UUU = UTC offset in minutes).</summary>
    public static DateTimeOffset? ParseCimDate(string? s)
    {
        if (string.IsNullOrEmpty(s) || s!.Length < 14) return null;
        if (!DateTime.TryParseExact(s.Substring(0, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) return null;
        var offset = TimeSpan.Zero;
        if (s.Length >= 25 && int.TryParse(s.Substring(21, 4), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var mins)) offset = TimeSpan.FromMinutes(mins);
        try { return new DateTimeOffset(local, offset).ToUniversalTime(); } catch (ArgumentException) { return null; }
    }

    public static DateTimeOffset? ParseYyyyMmDd(string? s) =>
        s is { Length: 8 } && DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? new DateTimeOffset(d.ToUniversalTime()) : null;

    public static DateTimeOffset? ParseLooseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        string[] formats = { "M/d/yyyy", "MM/dd/yyyy", "yyyyMMdd", "yyyy-MM-dd", "d/M/yyyy" };
        if (DateTime.TryParseExact(s!.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)) return new DateTimeOffset(d.ToUniversalTime());
        // Some systems store a hex FILETIME.
        if (long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ft) && ft > 0)
            try { return DateTimeOffset.FromFileTime(ft).ToUniversalTime(); } catch (ArgumentOutOfRangeException) { }
        return null;
    }

    internal static string[] Strings(IReadOnlyDictionary<string, object?> r, string k)
    {
        if (!r.TryGetValue(k, out var v) || v is null) return Array.Empty<string>();
        if (v is string s) return new[] { s };
        if (v is System.Collections.IEnumerable e) return e.Cast<object?>().Where(x => x is not null).Select(x => Convert.ToString(x, CultureInfo.InvariantCulture)!).ToArray();
        return new[] { Convert.ToString(v, CultureInfo.InvariantCulture)! };
    }

    internal static long[] Numbers(IReadOnlyDictionary<string, object?> r, string k)
    {
        if (!r.TryGetValue(k, out var v) || v is null) return Array.Empty<long>();
        if (v is System.Collections.IEnumerable e && v is not string)
            return e.Cast<object?>().Where(x => x is not null).Select(x => Convert.ToInt64(x, CultureInfo.InvariantCulture)).ToArray();
        return new[] { Convert.ToInt64(v, CultureInfo.InvariantCulture) };
    }

    private static string? Between(string s, string start, string end)
    {
        var i = s.IndexOf(start, StringComparison.Ordinal);
        if (i < 0) return null;
        i += start.Length;
        var j = s.IndexOf(end, i, StringComparison.Ordinal);
        return j < 0 ? null : s.Substring(i, j - i);
    }

    /// <summary>Drops placeholder values OEMs leave in SMBIOS ("To be filled by O.E.M.", "Default string", "0", ...).</summary>
    public static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s!.Trim();
        var l = t.ToLowerInvariant();
        if (l is "to be filled by o.e.m." or "default string" or "system serial number" or "not specified" or "none" or "0" or "n/a" or "oem" or "system product name" or "system manufacturer" or "chassis serial number" or "123456789")
            return null;
        return t;
    }

    public static string? NormalizeUuid(string? s)
    {
        var c = Clean(s);
        if (c is null) return null;
        if (!Guid.TryParse(c, out var g) || g == Guid.Empty) return null;
        var t = g.ToString("D").ToUpperInvariant();
        return t is "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF" or "03000200-0400-0500-0006-000700080009" ? null : t;
    }

    public static string? NormalizeMac(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var hex = new string(s!.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12 || hex == "000000000000") return null;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }
}
