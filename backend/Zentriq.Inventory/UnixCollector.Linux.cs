using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory;

/// <summary>
/// Linux details beyond the basics: distribution and edition (server / desktop), desktop environment, disks,
/// encryption, firewall, Secure Boot, TPM, security products, administrators and security settings. Same read-only
/// commands for the Linux agent (as root) and agentless SSH (as the given account; fields that need root stay null).
/// </summary>
public static partial class UnixCollector
{
    /// <summary>Node.js packages looked for in application folders (global packages are all listed).</summary>
    public static readonly string[] AiNodePackages =
    {
        "langchain", "@langchain/core", "@langchain/langgraph", "@langchain/openai", "@langchain/anthropic", "llamaindex", "@mastra/core", "ai",
        "openai", "@anthropic-ai/sdk", "@anthropic-ai/claude-agent-sdk", "@anthropic-ai/claude-code", "@openai/agents", "@openai/codex",
        "@google/genai", "@google/generative-ai", "@modelcontextprotocol/sdk", "n8n", "flowise", "@flowiseai/agentflow", "crewai", "autogen",
        "@huggingface/inference", "ollama", "@microsoft/teams-ai", "botpress",
    };

    private static string NodeFindNames() => string.Join(" -o ", AiNodePackages.Select(n => $"-path '*/node_modules/{n}'"));

    public static readonly IReadOnlyDictionary<string, string> LinuxExtraCommands = new Dictionary<string, string>
    {
        ["osroles"] = "systemctl get-default 2>/dev/null; echo '##'; readlink -f /etc/systemd/system/display-manager.service 2>/dev/null; echo '##'; " +
                      "ls -1 /usr/share/xsessions /usr/share/wayland-sessions 2>/dev/null; echo '##'; head -1 /etc/redhat-release 2>/dev/null; echo '##'; " +
                      "for s in $(loginctl list-sessions --no-legend 2>/dev/null | awk '{print $1}'); do loginctl show-session \"$s\" -p Name -p Type -p State -p Remote -p Class 2>/dev/null | tr '\\n' ' '; echo; done",
        ["disks"] = "lsblk -J -b -d -o NAME,MODEL,SERIAL,SIZE,ROTA,TRAN,TYPE 2>/dev/null",
        ["crypt"] = "findmnt -rn -o TARGET,SOURCE -t ext2,ext3,ext4,xfs,btrfs,f2fs,jfs,reiserfs,zfs,vfat 2>/dev/null | while read -r t s; do echo \"$t $(lsblk -n -s -o TYPE \"$s\" 2>/dev/null | tr '\\n' ',')\"; done",
        ["firewall"] = "echo \"uid=$(id -u)\"; if command -v ufw >/dev/null 2>&1; then echo \"ufw=$(ufw status 2>/dev/null | head -1)\"; fi; echo \"firewalld=$(systemctl is-active firewalld 2>/dev/null)\"; " +
                       "if command -v nft >/dev/null 2>&1; then echo \"nft=$(nft list ruleset 2>/dev/null | grep -c 'hook input')\"; fi; " +
                       "if command -v iptables >/dev/null 2>&1; then echo \"iptables=$(iptables -S INPUT 2>/dev/null | grep -c '^-A')\"; echo \"iptpolicy=$(iptables -S INPUT 2>/dev/null | grep '^-P' | head -1)\"; fi",
        ["secureboot"] = "if [ -d /sys/firmware/efi ]; then echo uefi; od -An -t u1 /sys/firmware/efi/efivars/SecureBoot-8be4df61-93ca-11d2-aa0d-00e098032b8c 2>/dev/null; else echo bios; fi",
        ["tpm"] = "if [ -e /sys/class/tpm/tpm0 ]; then cat /sys/class/tpm/tpm0/tpm_version_major 2>/dev/null || echo present; fi",
        ["admins"] = "getent group sudo wheel admin 2>/dev/null",
        ["ssh"] = "if [ -x /usr/sbin/sshd ] || command -v sshd >/dev/null 2>&1; then echo installed; echo \"active=$(systemctl is-active sshd ssh 2>/dev/null | grep -c '^active')\"; " +
                  "(/usr/sbin/sshd -T 2>/dev/null || sshd -T 2>/dev/null) | grep -Ei '^(permitrootlogin|passwordauthentication|port) ' | sed 's/^/eff:/'; " +
                  "grep -hEi '^[[:space:]]*(PermitRootLogin|PasswordAuthentication|Port)[[:space:]]' /etc/ssh/sshd_config.d/*.conf /etc/ssh/sshd_config 2>/dev/null | sed 's/^/cfg:/'; fi",
        ["mac"] = "command -v getenforce >/dev/null 2>&1 && echo \"selinux=$(getenforce 2>/dev/null)\"; [ -e /sys/module/apparmor/parameters/enabled ] && echo \"apparmor=$(cat /sys/module/apparmor/parameters/enabled 2>/dev/null)\"",
        ["autoupd"] = "apt-config dump 2>/dev/null | grep -E '^APT::Periodic::Unattended-Upgrade '; echo \"unattended=$(systemctl is-enabled unattended-upgrades 2>/dev/null)\"; " +
                      "echo \"dnfauto=$(systemctl is-enabled dnf-automatic.timer dnf-automatic-install.timer dnf5-automatic.timer 2>/dev/null | grep -c '^enabled')\"; " +
                      "echo \"yumcron=$(systemctl is-enabled yum-cron 2>/dev/null)\"; [ -f /etc/sysconfig/automatic_online_update ] && grep -E '^AOU_ENABLE_CRONJOB' /etc/sysconfig/automatic_online_update",
        ["accounts"] = "awk -F: '$3==0{print $1}' /etc/passwd 2>/dev/null | tr '\\n' ' '; echo; grep -E '^PASS_MAX_DAYS' /etc/login.defs 2>/dev/null",
        ["daemons"] = "echo \"auditd=$(systemctl is-active auditd 2>/dev/null)\"; echo \"ntp=$(timedatectl show -p NTPSynchronized --value 2>/dev/null)\"; " +
                      "if [ -f /var/run/reboot-required ]; then echo reboot=yes; elif command -v needs-restarting >/dev/null 2>&1; then needs-restarting -r >/dev/null 2>&1 && echo reboot=no || echo reboot=check; fi; " +
                      "for u in telnet.socket telnetd inetd xinetd; do systemctl is-active \"$u\" 2>/dev/null | grep -q '^active' && echo \"telnet=$u\"; done",
        // Build 175: processes (no command lines), systemd unit files (enabled / disabled), timers and cron.d, hypervisor role.
        ["processes"] = "ps -eo pid=,ppid=,user:32=,rss=,etimes=,comm= --sort=-rss 2>/dev/null | head -800",
        ["unitfiles"] = "systemctl list-unit-files --type=service --no-legend --no-pager 2>/dev/null | head -800",
        ["timers"] = "systemctl list-timers --all --no-legend --no-pager 2>/dev/null | head -300; echo '##'; ls -1 /etc/cron.d 2>/dev/null | head -300",
        ["hypervisor"] = "if [ -d /etc/pve ]; then echo \"proxmox=$(pveversion 2>/dev/null | head -1)\"; fi; " +
                         "echo \"libvirtd=$(systemctl is-active libvirtd virtqemud 2>/dev/null | grep -c '^active')\"; [ -e /dev/kvm ] && echo kvm=1; " +
                         "command -v xl >/dev/null 2>&1 && [ -d /proc/xen ] && grep -q control_d /proc/xen/capabilities 2>/dev/null && echo xen=dom0; true",
        // Build 176: software intelligence — Python and Node.js packages, editor extensions, containers, listening
        // ports, process executables and the local AI runtime endpoints (read-only GETs on the loopback address).
        ["pypkgs"] = "timeout 50 find / /home /opt /srv /usr/local /var/www -xdev -maxdepth 9 \\( -path /proc -o -path /sys -o -path /dev -o -path /run -o -path /snap " +
                     "-o -path /var/lib/docker -o -path /var/lib/containers -o -path /tmp -o -name .cache -o -name .git \\) -prune -o -type d \\( -name '*.dist-info' -o -name '*.egg-info' \\) " +
                     "-path '*-packages/*' -print 2>/dev/null | sort -u | head -8000",
        ["npmpkgs"] = "for r in /usr/lib/node_modules /usr/local/lib/node_modules /home/*/.npm-global/lib/node_modules /home/*/.nvm/versions/node/*/lib/node_modules /root/.nvm/versions/node/*/lib/node_modules /root/.npm-global/lib/node_modules; do " +
                      "[ -d \"$r\" ] || continue; for d in \"$r\"/* \"$r\"/@*/*; do [ -f \"$d/package.json\" ] && printf '%s\\t%s\\n' \"$d\" \"$(sed -n 's/.*\"version\" *: *\"\\([^\"]*\\)\".*/\\1/p' \"$d/package.json\" | head -1)\"; done; done 2>/dev/null | head -2000; " +
                      "timeout 40 find / /home /opt /srv /var/www -xdev -maxdepth 8 \\( -path /proc -o -path /sys -o -path /var/lib/docker -o -name .cache \\) -prune -o -type d \\( " + NodeFindNames() + " \\) -print 2>/dev/null | sort -u | head -800 | " +
                      "while read -r d; do [ -f \"$d/package.json\" ] && printf '%s\\t%s\\n' \"$d\" \"$(sed -n 's/.*\"version\" *: *\"\\([^\"]*\\)\".*/\\1/p' \"$d/package.json\" | head -1)\"; done",
        ["vscodeext"] = "ls -1d /home/*/.vscode*/extensions/*/ /root/.vscode*/extensions/*/ /home/*/.cursor*/extensions/*/ /root/.cursor*/extensions/*/ /home/*/.windsurf*/extensions/*/ /root/.windsurf*/extensions/*/ 2>/dev/null | head -3000",
        ["containers"] = "for c in docker podman; do command -v $c >/dev/null 2>&1 && timeout 15 $c ps -a --no-trunc --format '{{.Names}}\t{{.Image}}\t{{.State}}\t{{.Ports}}' 2>/dev/null | sed \"s/^/$c\t/\"; done | head -500",
        ["listening"] = "ss -ltnpH 2>/dev/null | head -500",
        // pid, executable, argv[0] (only when it is a full path: never the arguments), and for Python / Node.js
        // processes the site-packages folders they loaded code from (their memory map).
        ["procexe"] = "for p in /proc/[0-9]*; do e=$(readlink \"$p/exe\" 2>/dev/null) || continue; a=$(tr '\\0' '\\n' < \"$p/cmdline\" 2>/dev/null | head -1); case \"$a\" in /*) ;; *) a=;; esac; " +
                      "m=; case \"${e##*/}\" in python*|node*) m=$(grep -o '/[^ ]*/[a-z]*-packages/' \"$p/maps\" 2>/dev/null | sort -u | head -5 | tr '\\n' '|');; esac; " +
                      "printf '%s\\t%s\\t%s\\t%s\\n' \"${p#/proc/}\" \"$e\" \"$a\" \"$m\"; done 2>/dev/null | head -3000",
        ["aiprobe"] = AiLocalProbes.ShellCommand(),
        ["updates"] = "if command -v apt-get >/dev/null 2>&1; then timeout 60 apt-get -s -o Debug::NoLocking=1 upgrade 2>/dev/null | grep '^Inst' | awk '{c++; if ($0 ~ /[Ss]ecurity/) s++} END {print \"apt \" c+0 \" \" s+0}'; " +
                      "elif command -v dnf >/dev/null 2>&1; then echo \"dnf $(timeout 60 dnf -q -C check-update 2>/dev/null | grep -cE '^[A-Za-z0-9_.+-]+\\.[a-z0-9_]+ ') $(timeout 60 dnf -q -C updateinfo list --security 2>/dev/null | grep -c .)\"; " +
                      "elif command -v yum >/dev/null 2>&1; then echo \"yum $(timeout 60 yum -q -C check-update 2>/dev/null | grep -cE '^[A-Za-z0-9_.+-]+\\.[a-z0-9_]+ ') -\"; " +
                      "elif command -v zypper >/dev/null 2>&1; then echo \"zypper $(timeout 60 zypper -q --no-refresh lu 2>/dev/null | grep -c '^v ') $(timeout 60 zypper -q --no-refresh lp --category security 2>/dev/null | grep -c '| needed')\"; fi",
    };

    /// <summary>Root-only DMI fields, read with sudo -n when an SSH credential has the "sudo" option (build 175).</summary>
    public const string SudoDmiCommand = "for f in product_serial product_uuid; do printf '%s=' $f; sudo -n cat /sys/class/dmi/id/$f 2>/dev/null || echo; done";

    /// <summary>Security products by systemd unit (Linux).</summary>
    private static readonly (string Unit, string Product)[] SecurityProducts =
    {
        ("clamav-daemon", "ClamAV"), ("clamd", "ClamAV"), ("clamd@scan", "ClamAV"), ("falcon-sensor", "CrowdStrike Falcon"), ("sentinelone", "SentinelOne"),
        ("mdatp", "Microsoft Defender for Endpoint"), ("sophos-spl", "Sophos Protection for Linux"), ("sav-protect", "Sophos Anti-Virus"), ("ds_agent", "Trend Micro Deep Security"),
        ("esets", "ESET Server Security"), ("eea", "ESET Endpoint Antivirus"), ("cbagentd", "VMware Carbon Black"), ("cbsensor", "VMware Carbon Black"),
        ("mfetpd", "Trellix Endpoint Security"), ("mfeespd", "Trellix Endpoint Security"), ("bdsec", "Bitdefender GravityZone"), ("kesl", "Kaspersky Endpoint Security"),
        ("cylancesvc", "Cylance"), ("elastic-agent", "Elastic Defend"), ("wazuh-agent", "Wazuh"), ("qualys-cloud-agent", "Qualys Cloud Agent"),
    };

    /// <summary>
    /// Processes, service enablement, systemd timers, cron.d entries and the hypervisor role (build 175). The parts that
    /// did not run (older agents, no systemd, BusyBox ps) are left out, not guessed.
    /// </summary>
    internal static void DeepLinux(InventoryDocument doc, IReadOnlyDictionary<string, string> o)
    {
        if (o.TryGetValue("processes", out var ps) && ps.Trim().Length > 0)
        {
            var list = new List<ProcessItem>();
            foreach (var line in Lines(ps))
            {
                // pid ppid user rss(KiB) etimes(s) comm (comm may contain spaces: the rest of the line)
                var m = Regex.Match(line, @"^\s*(\d+)\s+(\d+)\s+(\S+)\s+(\d+)\s+(\d+)\s+(.+?)\s*$");
                if (!m.Success) continue;
                var pid = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (pid <= 0) continue;
                list.Add(new ProcessItem
                {
                    Pid = pid, ParentPid = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), User = m.Groups[3].Value,
                    MemoryBytes = long.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture) * 1024,
                    StartedAt = doc.CollectedAt.AddSeconds(-long.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture)), Name = m.Groups[6].Value,
                });
            }
            if (list.Count > 0) doc.Processes = list.Take(1500).ToList();
        }
        if (o.TryGetValue("unitfiles", out var uf))
        {
            var state = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in Lines(uf))
            {
                var p = Regex.Split(line.Trim(), @"\s+");
                if (p.Length >= 2 && p[0].EndsWith(".service", StringComparison.Ordinal)) state[p[0].Substring(0, p[0].Length - 8)] = p[1];
            }
            foreach (var s in doc.Services)
                if (state.TryGetValue(s.Name, out var st)) s.StartMode = st;   // enabled | disabled | static | masked | generated …
        }
        if (o.TryGetValue("timers", out var tm) && tm.Trim().Length > 0)
        {
            var parts = tm.Split(new[] { "##" }, 2, StringSplitOptions.None);
            var list = new List<ScheduledTaskItem>();
            foreach (var line in Lines(parts[0]))
            {
                var tok = Regex.Split(line.Trim(), @"\s+");
                var ti = Array.FindIndex(tok, t => t.EndsWith(".timer", StringComparison.Ordinal));
                if (ti < 0) continue;
                var name = tok[ti].Substring(0, tok[ti].Length - 6);
                list.Add(new ScheduledTaskItem
                {
                    Name = name, Kind = "timer", Path = ti + 1 < tok.Length ? tok[ti + 1] : null, NextRun = TimerTime(tok, 0),
                    State = tok[0] is "n/a" or "-" ? "inactive" : "active",
                    BuiltIn = BuiltInTimers.Any(b => name.StartsWith(b, StringComparison.Ordinal)),
                });
            }
            if (parts.Length > 1)
                foreach (var line in Lines(parts[1]))
                {
                    var n = line.Trim();
                    if (n.Length == 0 || n.StartsWith(".", StringComparison.Ordinal) || n.EndsWith("~", StringComparison.Ordinal)) continue;
                    list.Add(new ScheduledTaskItem { Name = n, Kind = "cron", Path = "/etc/cron.d", State = "active", BuiltIn = BuiltInCron.Contains(n) });
                }
            if (list.Count > 0) doc.ScheduledTasks = list.Take(1500).ToList();
        }
        LinuxPackages(doc, o);
        if (o.TryGetValue("hypervisor", out var hv))
        {
            var kv = KeyValues(hv, '=');
            if (kv.TryGet("proxmox") is { } pve)
            {
                doc.Hardware.Hypervisor = "proxmox";
                var v = Regex.Match(pve, @"pve-manager/([0-9][0-9.]*)");
                doc.Hardware.HypervisorVersion = v.Success ? v.Groups[1].Value : pve.Trim().NullIfEmpty();
            }
            else if (kv.TryGet("xen") == "dom0") doc.Hardware.Hypervisor = "xen";
            else if (int.TryParse(kv.TryGet("libvirtd"), out var lv) && lv > 0 && kv.TryGet("kvm") == "1") doc.Hardware.Hypervisor = "kvm";
        }
    }

    /// <summary>Build 176: packages, extensions, containers, listening ports, process paths, local endpoints.</summary>
    internal static void LinuxPackages(InventoryDocument doc, IReadOnlyDictionary<string, string> o)
    {
        if (o.TryGetValue("procexe", out var pe) && doc.Processes is { } procs)
        {
            var info = new Dictionary<int, string[]>();
            foreach (var line in Lines(pe))
            {
                var t = line.Split('\t');
                if (t.Length >= 2 && int.TryParse(t[0].Trim(), out var pid)) info[pid] = t;
                else if (line.IndexOf(' ') is var sp && sp > 0 && int.TryParse(line.Substring(0, sp), out var pid2)) info[pid2] = new[] { "", line.Substring(sp + 1) };
            }
            foreach (var p in procs)
            {
                if (!info.TryGetValue(p.Pid, out var t)) continue;
                p.Path ??= t[1].Trim().Replace(" (deleted)", "").NullIfEmpty();
                if (t.Length > 2 && t[2].Trim().NullIfEmpty() is { } a0 && a0 != p.Path) p.Argv0 = a0;
                if (t.Length > 3 && t[3].Trim().Length > 0)
                    p.Environments = t[3].Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimEnd('/')).Distinct().ToList();
            }
        }
        var pkgs = new List<PackageItem>();
        if (o.TryGetValue("pypkgs", out var py))
            foreach (var line in Lines(py))
            {
                var path = line.Trim().TrimEnd('/');
                var cut = path.LastIndexOf('/');
                if (cut <= 0 || PackageNames.FromDistInfo(path.Substring(cut + 1)) is not { } pk) continue;
                pk.Location = path.Substring(0, cut); pk.User = PackageNames.UserOf(path);
                if (!pkgs.Any(x => x.Ecosystem == "pypi" && x.Name == pk.Name && x.Location == pk.Location)) pkgs.Add(pk);
            }
        if (o.TryGetValue("npmpkgs", out var npm))
            foreach (var line in Lines(npm))
            {
                var t = line.Split('\t');
                var path = t[0].Trim().TrimEnd('/');
                var i = path.LastIndexOf("/node_modules/", StringComparison.Ordinal);
                if (i < 0) continue;
                var name = path.Substring(i + 14);
                if (name.Length == 0 || name.Contains("/node_modules/")) continue;
                var loc = path.Substring(0, i + 13);
                if (pkgs.Any(x => x.Ecosystem == "npm" && x.Name == name && x.Location == loc)) continue;
                pkgs.Add(new PackageItem { Ecosystem = "npm", Name = name, Version = t.Length > 1 ? t[1].Trim().NullIfEmpty() : null, Location = loc, User = PackageNames.UserOf(path) });
            }
        if (o.TryGetValue("vscodeext", out var ext))
            foreach (var line in Lines(ext))
            {
                var path = line.Trim().TrimEnd('/');
                var cut = path.LastIndexOf('/');
                if (cut <= 0 || PackageNames.FromExtensionFolder(path.Substring(cut + 1)) is not { } pk) continue;
                pk.Location = path.Substring(0, cut); pk.User = PackageNames.UserOf(path);
                pkgs.Add(pk);
            }
        if (pkgs.Count > 0) doc.Packages = pkgs.Take(8000).ToList();

        if (o.TryGetValue("containers", out var ct) && ct.Trim().Length > 0)
        {
            var list = new List<ContainerItem>();
            foreach (var line in Lines(ct))
            {
                var t = line.Split('\t');
                if (t.Length < 4) continue;
                list.AddRange(WindowsLocalScan.ContainerLines(t[0], string.Join("\t", t.Skip(1))));
            }
            if (list.Count > 0) doc.Containers = list;
        }
        if (o.TryGetValue("listening", out var ls) && ls.Trim().Length > 0)
        {
            var list = new List<ListeningPort>();
            foreach (var line in Lines(ls))
            {
                var t = Regex.Split(line.Trim(), @"\s+");
                if (t.Length < 4) continue;
                var local = t[0] == "LISTEN" ? t[3] : t[2];
                var c = local.LastIndexOf(':');
                if (c < 0 || !int.TryParse(local.Substring(c + 1), out var port)) continue;
                var m = Regex.Match(line, "users:\\(\\(\"([^\"]+)\",pid=(\\d+)");
                var addr = local.Substring(0, c).Trim('[', ']');
                if (list.Any(x => x.Port == port && x.Address == addr)) continue;
                list.Add(new ListeningPort { Port = port, Address = addr, Process = m.Success ? m.Groups[1].Value : null, Pid = m.Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : (int?)null });
            }
            if (list.Count > 0) doc.Listening = list.OrderBy(x => x.Port).ToList();
        }
        if (o.TryGetValue("aiprobe", out var ap))
        {
            var eps = AiLocalProbes.Parse(ap);
            if (eps.Count > 0) doc.LocalEndpoints = eps;
        }
    }

    private static readonly string[] BuiltInTimers =
    {
        "apt-daily", "dpkg-db-backup", "e2scrub", "fstrim", "fwupd", "logrotate", "man-db", "motd-news", "plocate", "mlocate", "snapd", "systemd-",
        "ua-timer", "update-notifier", "dnf-makecache", "unbound-anchor", "raid-check", "sysstat", "btrfs", "packagekit", "certbot", "phpsessionclean",
    };
    private static readonly HashSet<string> BuiltInCron = new(StringComparer.Ordinal) { "e2scrub_all", "popularity-contest", "php", "sysstat", "0hourly", "raid-check", "anacron", "certbot" };

    /// <summary>"Sat 2026-12-26 14:00:00 UTC …": the date and time at token <paramref name="i"/> + 1 and + 2.</summary>
    private static DateTimeOffset? TimerTime(string[] tok, int i)
    {
        if (tok.Length < i + 3 || tok[i] is "n/a" or "-") return null;
        return DateTimeOffset.TryParseExact(tok[i + 1] + " " + tok[i + 2], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var t) ? t : null;
    }

    /// <summary>Adds the Linux details to a document made by <see cref="ParseLinux"/>.</summary>
    internal static void EnrichLinux(InventoryDocument doc, IReadOnlyDictionary<string, string> o, string? kernel)
    {
        doc.Os.Kernel = kernel;
        var osr = KeyValues(Get(o, "osrelease"), '=').ToDictionary(k => k.Key, k => Unquote(k.Value) ?? "", StringComparer.Ordinal);

        // Packages (names), package manager.
        var packages = new HashSet<string>(doc.Software.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
        var sources = doc.Software.Select(s => s.Source).Where(s => s is not null).GroupBy(s => s).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        doc.Os.PackageManager = sources;

        // Roles: default target, display manager, sessions, redhat-release, sessions in use.
        var roles = Sections(Get(o, "osroles"), 5);
        var sessions = Lines(roles[2]).Select(l => l.Trim()).Where(l => l.EndsWith(".desktop", StringComparison.Ordinal))
            .Select(l => l.Substring(0, l.Length - 8)).Distinct().ToList();
        string? loggedOn = null; var graphical = false;
        foreach (var line in Lines(roles[4]))
        {
            var kv = Regex.Matches(line, @"(\w+)=(\S*)").Cast<Match>().GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Groups[2].Value);
            if (!kv.TryGetValue("Class", out var cls) || cls != "user") continue;
            kv.TryGetValue("Type", out var type); kv.TryGetValue("State", out var state); kv.TryGetValue("Name", out var name);
            if (type is "x11" or "wayland" or "mir") graphical = true;
            if (loggedOn is null || (state == "active" && type is "x11" or "wayland")) loggedOn = name;
        }
        if (loggedOn is not null) doc.Users.LoggedOn = loggedOn;

        var id = LinuxOs.Identify(new LinuxOsFacts
        {
            OsRelease = osr,
            Packages = packages,
            DefaultTarget = Lines(roles[0]).FirstOrDefault(),
            DisplayManager = Lines(roles[1]).FirstOrDefault(),
            Sessions = sessions,
            RedhatRelease = Lines(roles[3]).FirstOrDefault(),
            Chassis = doc.Device.Chassis,
            GraphicalSession = graphical,
        });
        doc.Os.Distribution = id.Distribution;
        doc.Os.DistributionFamily = id.Family;
        doc.Os.Name = id.Name ?? doc.Os.Name;
        doc.Os.Version = id.Version ?? doc.Os.Version;
        doc.Os.DisplayVersion = id.Codename;
        doc.Os.EditionId = id.Edition;
        doc.Os.InstallationType = id.InstallationType;
        doc.Os.IsServer = id.IsServer;
        doc.Os.DesktopEnvironment = id.DesktopEnvironment;
        doc.Os.Lts = id.Lts;
        doc.Device.Category = id.IsServer ? "server" : "endpoint";

        // Disks.
        var disks = Get(o, "disks").Trim();
        if (disks.StartsWith("{", StringComparison.Ordinal))
            try
            {
                using var j = JsonDocument.Parse(disks);
                if (j.RootElement.TryGetProperty("blockdevices", out var devs) && devs.ValueKind == JsonValueKind.Array)
                    foreach (var d in devs.EnumerateArray())
                    {
                        var type = Str(d, "type");
                        var name = Str(d, "name") ?? "";
                        if (type != "disk" || name.StartsWith("loop", StringComparison.Ordinal) || name.StartsWith("zram", StringComparison.Ordinal) || name.StartsWith("ram", StringComparison.Ordinal)) continue;
                        var rota = d.TryGetProperty("rota", out var r) ? (r.ValueKind == JsonValueKind.True || (r.ValueKind == JsonValueKind.String && r.GetString() == "1") || (r.ValueKind == JsonValueKind.Number && r.GetInt32() == 1)) : (bool?)null;
                        var tran = Str(d, "tran");
                        doc.Hardware.Disks.Add(new Disk
                        {
                            Model = WindowsCollector.Clean(Str(d, "model")) ?? name,
                            Serial = WindowsCollector.Clean(Str(d, "serial")),
                            SizeBytes = Long(d, "size"),
                            MediaType = name.StartsWith("nvme", StringComparison.Ordinal) ? "SSD (NVMe)" : rota == true ? "HDD" : rota == false ? "SSD" : null,
                            Interface = tran?.ToUpperInvariant() ?? (name.StartsWith("vd", StringComparison.Ordinal) ? "VIRTIO" : null),
                        });
                    }
            }
            catch (JsonException) { }

        // Encryption: file systems on dm-crypt (LUKS): "mountpoint type,type,…" from the device up to the disk.
        var encrypted = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var line in Lines(Get(o, "crypt")))
        {
            var i = line.LastIndexOf(' ');
            if (i <= 0) continue;
            var chain = line.Substring(i + 1);
            if (chain.Length == 0) continue;
            encrypted[line.Substring(0, i).Replace("\\x20", " ")] = chain.Split(',').Contains("crypt");
        }
        if (encrypted.TryGetValue("/", out var rootEncrypted)) doc.Security.DiskEncryption = rootEncrypted;
        foreach (var v in doc.Hardware.Volumes)
            if (v.Name is not null && encrypted.TryGetValue(v.Name, out var e)) v.Encrypted = e;

        // Firewall: ufw, firewalld, nftables or iptables with input rules. Without root, "off" cannot be told from "not readable".
        var fw = KeyValues(Get(o, "firewall"), '=');
        string? firewall = null;
        if ((fw.TryGet("ufw") ?? "").IndexOf("Status: active", StringComparison.OrdinalIgnoreCase) >= 0) firewall = "ufw";
        else if (fw.TryGet("firewalld") == "active") firewall = "firewalld";
        else if (int.TryParse(fw.TryGet("nft"), out var nft) && nft > 0) firewall = "nftables";
        else if (int.TryParse(fw.TryGet("iptables"), out var ipt) && ipt > 0 || (fw.TryGet("iptpolicy") ?? "").Contains("DROP")) firewall = "iptables";
        if (firewall is not null) doc.Security.FirewallEnabled = true;
        else if (fw.TryGet("uid") == "0") doc.Security.FirewallEnabled = false;

        // Secure Boot and TPM.
        var sb = Lines(Get(o, "secureboot"));
        if (sb.FirstOrDefault() == "bios") doc.Security.SecureBoot = false;
        else if (sb.FirstOrDefault() == "uefi")
        {
            var bytes = sb.Skip(1).SelectMany(l => Regex.Split(l.Trim(), @"\s+")).Where(x => x.Length > 0).ToList();
            doc.Security.SecureBoot = bytes.Count >= 5 ? bytes.Last() == "1" : (bool?)null;
        }
        var tpm = Get(o, "tpm").Trim();
        if (tpm.Length > 0) { doc.Hardware.TpmPresent = true; doc.Hardware.TpmVersion = tpm == "2" ? "2.0" : tpm == "1" ? "1.2" : null; }
        else if (o.ContainsKey("tpm")) doc.Hardware.TpmPresent = false;

        // Security products (by service).
        foreach (var (unit, product) in SecurityProducts)
        {
            var svc = doc.Services.FirstOrDefault(s => string.Equals(s.Name, unit, StringComparison.OrdinalIgnoreCase));
            if (svc is null || doc.Security.Antivirus.Any(a => a.Name == product)) continue;
            doc.Security.Antivirus.Add(new AntivirusProduct { Name = product, Enabled = svc.State == "running" });
        }

        // Administrators: root and members of sudo / wheel / admin.
        var admins = new List<string>();
        foreach (var line in Lines(Get(o, "admins")))
        {
            var p = line.Split(':');
            if (p.Length >= 4) admins.AddRange(p[3].Split(',').Select(x => x.Trim()).Where(x => x.Length > 0));
        }
        if (o.ContainsKey("admins")) doc.Users.LocalAdmins = new[] { "root" }.Concat(admins).Distinct().ToList();

        // Security settings.
        var h = new LinuxHardeningInfo { Firewall = firewall };
        var ssh = Lines(Get(o, "ssh"));
        if (ssh.Contains("installed"))
        {
            h.SshServer = ssh.Any(l => l.StartsWith("active=", StringComparison.Ordinal) && l != "active=0");
            string? Val(string key)
            {
                var eff = ssh.FirstOrDefault(l => l.StartsWith("eff:" + key + " ", StringComparison.OrdinalIgnoreCase));
                if (eff is not null) return eff.Substring(eff.IndexOf(' ') + 1).Trim();
                var cfg = ssh.FirstOrDefault(l => Regex.IsMatch(l, @"^cfg:\s*" + key + @"\s", RegexOptions.IgnoreCase));   // first value wins, as in sshd
                return cfg is null ? null : Regex.Split(cfg.Substring(4).Trim(), @"\s+").ElementAtOrDefault(1);
            }
            var hasEffective = ssh.Any(l => l.StartsWith("eff:", StringComparison.Ordinal));
            h.SshRootLogin = (Val("permitrootlogin") ?? (hasEffective ? null : "prohibit-password"))?.ToLowerInvariant();
            if (h.SshRootLogin == "without-password") h.SshRootLogin = "prohibit-password";
            var pa = Val("passwordauthentication")?.ToLowerInvariant();
            h.SshPasswordAuth = pa is null ? true : pa == "yes";
            h.SshPort = int.TryParse(Val("port"), out var port) ? port : 22;
        }
        else if (o.ContainsKey("ssh")) h.SshServer = false;
        var mac = KeyValues(Get(o, "mac"), '=');
        h.Selinux = mac.TryGet("selinux")?.ToLowerInvariant();
        if (mac.TryGet("apparmor") is { } aa) h.AppArmor = aa.StartsWith("Y", StringComparison.OrdinalIgnoreCase);
        var au = Get(o, "autoupd");
        if (o.ContainsKey("autoupd"))
            h.AutoUpdates = Regex.IsMatch(au, @"Unattended-Upgrade ""?[1-9]") && !Regex.IsMatch(au, @"unattended=disabled")
                            || Regex.IsMatch(au, @"dnfauto=[1-9]") || Regex.IsMatch(au, @"yumcron=enabled") || Regex.IsMatch(au, @"AOU_ENABLE_CRONJOB=""?true", RegexOptions.IgnoreCase);
        var acc = Lines(Get(o, "accounts"));
        if (acc.Count > 0)
        {
            var uid0 = Regex.Split(acc[0].Trim(), @"\s+").Where(x => x.Length > 0 && x != "root").ToList();
            if (!acc[0].StartsWith("PASS_MAX_DAYS", StringComparison.Ordinal)) h.ExtraUid0 = uid0;
            var pm = acc.FirstOrDefault(l => l.StartsWith("PASS_MAX_DAYS", StringComparison.Ordinal));
            if (pm is not null && int.TryParse(Regex.Split(pm.Trim(), @"\s+").ElementAtOrDefault(1), out var days)) h.PassMaxDays = days;
        }
        var dm = KeyValues(Get(o, "daemons"), '=');
        if (dm.TryGet("auditd") is { } ad) h.Auditd = ad == "active";
        if (dm.TryGet("ntp") is { } ntp) h.TimeSync = ntp == "yes";
        if (dm.TryGet("reboot") is { } rb && rb != "check") h.RebootRequired = rb == "yes";
        if (o.ContainsKey("daemons")) h.TelnetServer = dm.ContainsKey("telnet") || packages.Contains("telnetd") || packages.Contains("telnet-server") || packages.Contains("inetutils-telnetd");
        var upd = Lines(Get(o, "updates")).FirstOrDefault();
        if (upd is not null)
        {
            var p = Regex.Split(upd.Trim(), @"\s+");
            if (p.Length >= 2 && int.TryParse(p[1], out var n)) h.PendingUpdates = n;
            if (p.Length >= 3 && int.TryParse(p[2], out var sec)) h.PendingSecurityUpdates = sec;
        }
        doc.Security.Linux = h;
    }

    /// <summary>Splits command output at '##' marker lines into <paramref name="count"/> parts.</summary>
    private static string[] Sections(string text, int count)
    {
        var parts = Regex.Split(text.Replace("\r", ""), @"^##$", RegexOptions.Multiline);
        var result = new string[count];
        for (var i = 0; i < count; i++) result[i] = i < parts.Length ? parts[i] : "";
        return result;
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim().NullIfEmpty() : null;

    private static long? Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }
}
