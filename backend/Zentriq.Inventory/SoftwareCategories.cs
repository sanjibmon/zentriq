using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Zentriq.Inventory;

/// <summary>
/// Category of an installed program (build 176): desktop, server, development, database, security, backup,
/// virtualization, container, ai, system, other. Rules on the name and publisher, first match wins; AI programs are
/// those an AI signature identifies (set by the server) or that these rules recognise.
/// </summary>
public static class SoftwareCategories
{
    public static readonly string[] All = { "ai", "container", "virtualization", "database", "security", "backup", "development", "server", "system", "desktop", "other" };

    public static readonly Dictionary<string, string> Labels = new()
    {
        ["ai"] = "AI", ["container"] = "Container platforms", ["virtualization"] = "Virtualization", ["database"] = "Databases", ["security"] = "Security",
        ["backup"] = "Backup", ["development"] = "Development tools", ["server"] = "Server applications", ["system"] = "System components and drivers",
        ["desktop"] = "Desktop applications", ["other"] = "Other",
    };

    private static readonly (string Category, Regex Name, Regex? Publisher)[] Rules =
    {
        R("ai", @"\b(ChatGPT|Ollama|LM ?Studio|GPT4All|AnythingLLM|llama\.?cpp)\b"),
        R("container", @"\b(Docker|Podman|containerd|Rancher Desktop|Kubernetes|kubectl|minikube|k3s|cri-o|runc|helm|OpenShift)\b"),
        R("virtualization", @"\b(VMware|VirtualBox|Hyper-V|QEMU|KVM|libvirt|virt-manager|Parallels|Xen|Vagrant|Proxmox|Citrix (Hypervisor|Workspace)|Horizon Client)\b"),
        R("database", @"\b(SQL Server|MySQL|MariaDB|PostgreSQL|postgres|Oracle Database|MongoDB|Redis|SQLite|Cassandra|Elasticsearch|OpenSearch|CouchDB|Neo4j|InfluxDB|ClickHouse|DBeaver|pgAdmin|SSMS|Management Studio|Azure Data Studio|DB Browser)\b"),
        R("security", @"\b(Defender|CrowdStrike|Falcon|SentinelOne|Sophos|Symantec|McAfee|Trellix|Trend Micro|ESET|Kaspersky|Bitdefender|Malwarebytes|Carbon Black|Cylance|Wazuh|Qualys|Tenable|Nessus|ClamAV|Avast|AVG|Norton|Webroot|Zscaler|Cisco Secure|Forti(Client|EDR)|GlobalProtect|KeePass|Bitwarden|1Password|LastPass|YubiKey|fail2ban|auditd|AppArmor|SELinux|OpenVPN|WireGuard|Tailscale)\b"),
        R("backup", @"\b(Veeam|Acronis|Backup Exec|Commvault|Veritas|NetBackup|Duplicati|Macrium|Cohesity|Rubrik|Arcserve|BorgBackup|borg|restic|rsnapshot|Bacula|Bareos|Carbonite|Backblaze|Time Machine|Windows Server Backup|Iperius|Nakivo)\b"),
        R("development", @"\b(Visual Studio|VS ?Code|Code - Insiders|JetBrains|IntelliJ|PyCharm|WebStorm|Rider|CLion|GoLand|DataGrip|Android Studio|Xcode|Eclipse|NetBeans|Git\b|GitHub Desktop|TortoiseGit|SourceTree|Node\.?js|npm|Python|Anaconda|Miniconda|Java\(TM\) SE Development|JDK|OpenJDK|\.NET SDK|Go Programming|golang|Rust|rustup|Ruby|Perl|PHP|CMake|MSYS2|Cygwin|Postman|Insomnia|Notepad\+\+|Sublime Text|WinMerge|Beyond Compare|Terraform|Ansible|gcc|g\+\+|clang|build-essential|maven|gradle|Windows SDK|Windows Kits)\b"),
        R("server", @"\b(IIS|Internet Information Services|Apache|httpd|nginx|Tomcat|JBoss|WildFly|Exchange Server|SharePoint|Active Directory|DHCP Server|DNS Server|BIND|Samba|Postfix|Exim|Dovecot|OpenSSH Server|openssh-server|HAProxy|Squid|RabbitMQ|Kafka|ActiveMQ|Zookeeper|Jenkins|GitLab|Gitea|Grafana|Prometheus|Zabbix|Nagios|Splunk|Keycloak|Vault|Consul|Nomad|Mosquitto|MinIO|Nextcloud)\b"),
        R("system", @"\b(Driver|Chipset|Firmware|BIOS|Redistributable|Runtime|Update for|Security Update|Hotfix|KB\d{6,}|Microsoft Edge WebView2|\.NET Framework|DirectX|Visual C\+\+|VC_?Redist|Intel\(R\)|Realtek|NVIDIA (Graphics|PhysX|HD Audio|USB)|AMD (Chipset|Software)|Synaptics|Dell (Command|SupportAssist|Update)|HP (Support|Wolf|Sure)|Lenovo (Vantage|System Update)|linux-(image|headers|firmware|modules)|(?-i:^lib[a-z0-9][a-z0-9+.:-]*$)|kernel|systemd|grub|glibc|firmware-)", RegexOptions.IgnoreCase),
        R("desktop", @"\b(Office|Microsoft 365|Word|Excel|PowerPoint|Outlook|Teams|OneDrive|OneNote|Chrome|Firefox|Edge|Brave|Opera|Thunderbird|Zoom|Slack|Webex|Skype|Adobe|Acrobat|Reader|Photoshop|LibreOffice|OpenOffice|VLC|7-Zip|WinRAR|WinZip|Spotify|Dropbox|Google Drive|Box|Evernote|Notion|Discord|WhatsApp|Telegram|Signal|AnyDesk|TeamViewer|Paint\.NET|GIMP|Inkscape|Audacity|OBS|Snagit|Greenshot|SumatraPDF|Foxit|Viber|Steam)\b"),
    };

    private static (string, Regex, Regex?) R(string c, string name, RegexOptions extra = RegexOptions.None) =>
        (c, new Regex(name, RegexOptions.Compiled | RegexOptions.IgnoreCase | extra), null);

    /// <summary>The category of a program from its name and publisher.</summary>
    public static string Classify(string name, string? publisher)
    {
        var n = name ?? "";
        foreach (var (category, re, pub) in Rules)
            if (re.IsMatch(n) && (pub is null || pub.IsMatch(publisher ?? ""))) return category;
        var p = publisher ?? "";
        if (Regex.IsMatch(p, @"^(Microsoft Corporation|Microsoft)$") && Regex.IsMatch(n, @"^(Microsoft|Windows)\b")) return "system";
        return "other";
    }

    /// <summary>Sets <see cref="SoftwareItem.Category"/> on every item; <paramref name="ai"/> are names an AI signature matched.</summary>
    public static void Apply(InventoryDocument doc, ICollection<string>? ai = null)
    {
        foreach (var s in doc.Software)
            s.Category = ai is not null && ai.Contains(s.Name) ? "ai" : Classify(s.Name, s.Publisher);
    }
}
