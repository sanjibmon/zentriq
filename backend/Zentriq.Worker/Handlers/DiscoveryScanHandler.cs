using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Application.Discovery;
using Zentriq.Domain;
using Zentriq.Infrastructure.Inventory;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Infrastructure.Secrets;
using Zentriq.Worker.Agentless;
using Zentriq.Worker.Discovery;

namespace Zentriq.Worker.Handlers;

/// <summary>
/// Real, authorised network discovery for IP / single-host / list / Active Directory scans.
///  * Targets are re-validated against the approved scopes captured when the scan was created.
///  * Hostnames are resolved (DNS) and skipped if they resolve outside the approved scopes.
///  * Every address is probed with all methods of the port profile at once (build 173): ICMP echo, TCP connects, UDP
///    probes (SNMP, NetBIOS, mDNS, SSDP, DNS, NTP) and the ARP table on directly connected subnets; mDNS and SSDP are
///    also asked once per scan on the local segments. An address is never called offline only because ping is blocked.
///  * Each result carries a reachability (online, partial, filtered, unresponsive, offline, error), the methods that
///    produced evidence, the response time, ports, services, name and MAC address; discovered_addresses keeps the
///    latest evidence per address with first and last seen.
///  * Bounded concurrency, per-probe timeouts and retries, cooperative cancellation, live progress and phase.
///  * Resumable: targets that already have a result are skipped, so a retried or recovered job (for example after a
///    worker restart) continues where it stopped.
///  * Credentialed (agentless) inventory over WinRM/DCOM, SSH and SNMP when the scan has credentials; a host is
///    "success" only when an inventory was actually collected.
///  * Devices are matched by MAC address first; an IP address alone never decides which device it is.
/// </summary>
public sealed class DiscoveryScanHandler(NpgsqlDataSource ds, INetworkProber prober, DiscoveryAssets assets, LicensingService licensing, AgentlessInventory agentless,
    CredentialProtector protector, InventoryStore inventoryStore, Zentriq.Infrastructure.ActiveDirectory.DirectoryStore directoryStore, Zentriq.Infrastructure.Audit.AuditWriter audit, ILogger<DiscoveryScanHandler> logger) : IJobHandler
{
    public string JobType => JobTypes.DiscoveryScan;

    private static readonly int[] ManagementPorts = [22, 135, 445, 5985, 5986];
    private sealed record DirectorySource(string? Server, string? BaseDn, bool Ldaps, Guid? CredentialId, int? InactiveDays, Guid? ConnectionId = null);
    private sealed record Config(string ScanType, string TargetsText, string ExcludeText, int Concurrency, int TimeoutMs, int[] Ports, List<string> ApprovedScopes, int MaxTargets,
        Guid[]? CredentialIds = null, DirectorySource? Directory = null, bool? SnmpPublic = null, bool? FollowNeighbors = null,
        Guid? PortProfileId = null, string? PortProfileName = null, string[]? UdpProbes = null, bool? Icmp = null, int? Retries = null, Guid[]? NetworkIds = null);
    private List<ScanCredential> _creds = [];
    private CredentialGuard _guard = new(10);
    private bool _snmpPublic = true;
    private Dictionary<IPAddress, SegmentSighting> _sightings = new();

    /// <summary>
    /// Ports that identify devices which cannot run an agent: printing (9100, 515, 631), Telnet, web management (8080, 8443,
    /// 4443, 10443), video (554), SIP phones (5060), MikroTik (8291), VMware hosts (902), iSCSI storage (3260). Added to the
    /// ports of scans created before build 173; newer scans use the ports of their port profile.
    /// </summary>
    internal static readonly int[] IdentificationPorts = [9100, 9101, 9102, 515, 631, 23, 8080, 8443, 4443, 10443, 554, 5060, 8291, 902, 3260];

    /// <summary>Read-only SNMP v2c with the factory community "public": most printers and many switches answer it.</summary>
    internal static readonly ScanCredential PublicSnmp = new(Guid.Empty, "SNMP community 'public' (read-only)", "snmp_v2c", null,
        new Zentriq.Infrastructure.Secrets.CredentialSecret { Community = "public" }, default, []);
    private Dictionary<string, DirectoryComputer> _adObjects = new(StringComparer.OrdinalIgnoreCase);

    public async Task<object?> ExecuteAsync(JobContext context, CancellationToken ct)
    {
        var scanId = JsonDocument.Parse(context.Job.Payload).RootElement.GetProperty("scanId").GetGuid();
        var (status, configJson) = await LoadScanAsync(scanId, ct) ?? throw new PermanentJobException($"Scan {scanId} no longer exists.");
        if (status is "cancelled" or "completed" or "completed_errors" or "failed") return new { skipped = true, status };

        var cfg = JsonSerializer.Deserialize<Config>(configJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))
                  ?? throw new PermanentJobException("Scan configuration is unreadable.");
        _snmpPublic = cfg.SnmpPublic != false;
        var legacy = cfg.UdpProbes is null;
        if (legacy) cfg = cfg with { Ports = cfg.Ports.Concat(IdentificationPorts).Distinct().Take(48).ToArray() };
        // Custom SNMP vendor profiles (System administrators' own vendor objects), read fresh for every scan.
        try { Zentriq.Inventory.SnmpVendorProfiles.Custom = await Zentriq.Infrastructure.Inventory.SnmpProfileStore.LoadAsync(ds, ct); }
        catch (NpgsqlException ex) { logger.LogWarning(ex, "Custom SNMP vendor profiles could not be read; built-in profiles only."); }
        try { _creds = await ScanCredential.LoadAsync(ds, protector, cfg.CredentialIds ?? [], ct); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await FinishAsync(scanId, "failed", "Scan credentials could not be decrypted: " + ex.Message, ct);
            throw new PermanentJobException("Scan credentials could not be decrypted: " + ex.Message);
        }
        var plan = PlanFor(cfg, legacy);
        _guard = new CredentialGuard(await SettingIntAsync("discovery.max_credential_failures", 10, ct));

        List<string> targets;
        if (cfg.ScanType == "ad")
        {
            await SetPhaseAsync(scanId, "Reading Active Directory", ct);
            targets = await DirectoryTargetsAsync(scanId, cfg, context, ct);
        }
        else
        {
            var parsed = TargetParser.Parse(cfg.TargetsText, cfg.ExcludeText, new ScanSafeguards(cfg.ApprovedScopes, cfg.MaxTargets, 0));
            if (!parsed.IsValid)
            {
                await FinishAsync(scanId, "failed", string.Join("; ", parsed.Errors), ct);
                throw new PermanentJobException("Targets failed validation: " + string.Join("; ", parsed.Errors));
            }
            targets = TargetParser.Expand(parsed, cfg.MaxTargets).ToList();
        }
        var done = await ExistingResultsAsync(scanId, ct);
        await MarkRunningAsync(scanId, targets.Count, done.Count, ct);
        await context.LogAsync(done.Count > 0
            ? $"Resuming: {done.Count} of {targets.Count} targets already processed."
            : $"Validated & authorised {targets.Count} target(s). Port profile: {cfg.PortProfileName ?? "explicit ports"}; TCP {Summarise(plan.TcpPorts)}; " +
              $"UDP {(plan.UdpProbes.Length == 0 ? "none" : string.Join(", ", plan.UdpProbes))}; ICMP {(plan.Icmp ? "on" : "off")}; " +
              $"timeout {plan.TimeoutMs} ms, {plan.Retries} retr{(plan.Retries == 1 ? "y" : "ies")}, concurrency {cfg.Concurrency}.", ct: ct);

        // mDNS and SSDP: ask the directly connected segments once; answers from targets are evidence for those addresses.
        var targetSet = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
        if ((plan.Has("mdns") || plan.Has("ssdp")) && targets.Any(t => IPAddress.TryParse(t, out var a) && prober.OnLocalSubnet(a)))
        {
            await SetPhaseAsync(scanId, "Listening for mDNS and SSDP answers on the local network", ct);
            try
            {
                _sightings = await SegmentListener.ListenAsync(plan.Has("mdns"), plan.Has("ssdp"), TimeSpan.FromSeconds(3), a => targetSet.Contains(a.ToString()), ct);
                if (_sightings.Count > 0) await context.LogAsync($"{_sightings.Count} device(s) answered the mDNS / SSDP query on the local network.", ct: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Segment listening failed: {Message}", ex.Message); }
        }
        await SetPhaseAsync(scanId, "Probing addresses", ct);

        var processed = done.Count;
        var created = 0; var updated = 0; var errors = 0;
        var counts = new ConcurrentDictionary<string, int>();
        var reach = new ConcurrentDictionary<string, int>();
        using var gate = new SemaphoreSlim(cfg.Concurrency);
        var lastReport = DateTime.UtcNow;
        var license = await licensing.GetStatusAsync(ct);
        var timeout = TimeSpan.FromMilliseconds(cfg.TimeoutMs);

        var tasks = new List<Task>();
        try
        {
            var batch = targets;
            for (var hop = 0; ; hop++)
            {
                foreach (var target in batch)
                {
                    if (done.Contains(target)) continue;
                    await gate.WaitAsync(ct);
                    tasks.Add(Task.Run(async () =>
                    {
                        try
                        {
                            var r = await ProbeTargetAsync(scanId, target, cfg, plan, timeout, license, ct);
                            counts.AddOrUpdate(r.Status, 1, (_, n) => n + 1);
                            if (r.Reachability is { } re) reach.AddOrUpdate(re, 1, (_, n) => n + 1);
                            if (r.Created) Interlocked.Increment(ref created);
                            if (r.Updated) Interlocked.Increment(ref updated);
                            if (r.Status is ScanResultStatus.InventoryFailed or ScanResultStatus.AuthFailed) Interlocked.Increment(ref errors);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref errors);
                            reach.AddOrUpdate(Reachability.Error, 1, (_, n) => n + 1);
                            logger.LogWarning(ex, "Probe of {Target} failed", target);
                            var ipOk = IPAddress.TryParse(target, out var tip);
                            await assets.RecordResultAsync(new ResultRow(scanId, target, ipOk ? tip : null, null, ScanResultStatus.InventoryFailed, [],
                                "Probe error: " + ex.Message, null, false, null, Reachability: Reachability.Error), CancellationToken.None);
                        }
                        finally
                        {
                            Interlocked.Increment(ref processed);
                            gate.Release();
                        }
                    }, CancellationToken.None));

                    if ((DateTime.UtcNow - lastReport).TotalSeconds >= 2)
                    {
                        lastReport = DateTime.UtcNow;
                        await ProgressAsync(scanId, processed, created, updated, ct);
                        await context.ProgressAsync(targets.Count == 0 ? 100 : (int)(processed * 100L / targets.Count), $"{processed}/{targets.Count} targets", ct);
                    }
                }
                await Task.WhenAll(tasks);
                // Follow LLDP/CDP neighbours: network devices the found switches and routers report, that were not in the
                // target list, are scanned too (inside the approved scopes, never excluded addresses; up to 2 hops, 256 devices).
                if (cfg.ScanType == "ad" || cfg.FollowNeighbors == false || hop >= 2) break;
                batch = await NeighborTargetsAsync(scanId, cfg, targets, ct);
                if (batch.Count == 0) break;
                await SetPhaseAsync(scanId, "Following network neighbours (LLDP / CDP)", ct);
                await context.LogAsync($"Following LLDP/CDP neighbours: {batch.Count} more network device(s): {string.Join(", ", batch.Take(10))}{(batch.Count > 10 ? " …" : "")}", ct: ct);
                targets.AddRange(batch);
                await MarkRunningAsync(scanId, targets.Count, processed, ct);
            }
        }
        catch (OperationCanceledException)
        {
            await Task.WhenAll(tasks.Select(t => t.ContinueWith(_ => { }, TaskScheduler.Default)));
            await ProgressAsync(scanId, processed, created, updated, CancellationToken.None);
            var cancelledNow = await IsCancelRequestedAsync(context.Job.Id);
            if (cancelledNow)
            {
                var recorded = await ExistingResultsAsync(scanId, CancellationToken.None);
                await assets.RecordCancelledAsync(scanId, targets.Where(t => !recorded.Contains(t)).ToList(), CancellationToken.None);
                await FinishAsync(scanId, "cancelled", null, CancellationToken.None);
                await context.LogAsync($"Scan cancelled after {processed} of {targets.Count} targets.", "warning", CancellationToken.None);
            }
            throw;
        }

        await ProgressAsync(scanId, processed, created, updated, ct);
        // Link devices found by this scan to the switch ports they are connected to.
        await SetPhaseAsync(scanId, "Linking devices to switch ports", ct);
        try
        {
            await using var nconn = await ds.OpenConnectionAsync(ct);
            await NetworkStore.RefreshAsync(nconn, null, ct);
        }
        catch (NpgsqlException ex) { logger.LogWarning("Network links could not be refreshed: {Message}", ex.Message); }
        var final = errors > 0 ? "completed_errors" : "completed";
        await FinishAsync(scanId, final, null, ct);
        await AuditCredentialsAsync(scanId, context, ct);
        var summary = string.Join(", ", counts.OrderBy(k => k.Key).Select(k => $"{k.Key}: {k.Value}"));
        var reachSummary = string.Join(", ", Reachability.All.Where(reach.ContainsKey).Select(k => $"{k} {reach[k]}"));
        await context.LogAsync($"Finished. Reachability: {(reachSummary.Length == 0 ? "none" : reachSummary)}. Results: {summary}. Assets created {created}, updated {updated}.", ct: ct);
        return new { scanId, status = final, processed, created, updated, counts, reachability = reach };
    }

    /// <summary>The probes of this scan. Scans created before build 173 keep their earlier behaviour: their ports plus
    /// the identification ports, SNMP as the only UDP probe, ping only as evidence for hosts that answer nothing else.</summary>
    private ProbePlan PlanFor(Config cfg, bool legacy)
    {
        var communities = _creds.Where(c => c.Kind == "snmp_v2c" && !string.IsNullOrEmpty(c.Secret.Community)).Select(c => c.Secret.Community!).ToList();
        if (_snmpPublic && !communities.Contains("public")) communities.Add("public");
        string[] udp = legacy ? (communities.Count > 0 || _creds.Any(c => c.IsSnmp) ? new[] { "snmp" } : Array.Empty<string>()) : cfg.UdpProbes!;
        var v1 = _creds.Where(c => c.Kind == "snmp_v1" && !string.IsNullOrEmpty(c.Secret.Community)).Select(c => c.Secret.Community!).Distinct().ToList();
        return new ProbePlan(cfg.Ports, udp, cfg.Icmp ?? true, cfg.TimeoutMs, Math.Clamp(cfg.Retries ?? (legacy ? 0 : 1), 0, 3), communities, v1);
    }

    private static string Summarise(int[] ports) => ports.Length <= 16 ? string.Join(",", ports) : $"{ports.Length} ports ({string.Join(",", ports.Take(12))} …)";

    private sealed record TargetOutcome(string Status, bool Created, bool Updated, string? Reachability);

    private async Task<TargetOutcome> ProbeTargetAsync(Guid scanId, string target, Config cfg, ProbePlan plan, TimeSpan timeout, Application.Licensing.LicenseStatus license, CancellationToken ct)
    {
        IPAddress? ip;
        string? hostname = null;
        var methods = new List<string>();
        if (IPAddress.TryParse(target, out var parsedIp)) ip = parsedIp;
        else
        {
            hostname = target;
            ip = await prober.ResolveAsync(target, timeout * 2, ct);
            if (ip is null)
            {
                await assets.RecordResultAsync(new ResultRow(scanId, target, null, hostname, ScanResultStatus.Unreachable, [], "Name could not be resolved (DNS).", null, false, null,
                    Reachability: Reachability.Error), ct);
                return new(ScanResultStatus.Unreachable, false, false, Reachability.Error);
            }
            methods.Add(DiscoveryMethods.Dns);
            if (!TargetParser.AddressInScope(ip, cfg.ApprovedScopes))
            {
                await RecordAsync(scanId, target, ip, hostname, ScanResultStatus.Skipped, [], $"Resolved to {ip}, outside the approved scopes. Not probed.", null, false, null, ct);
                return new(ScanResultStatus.Skipped, false, false, null);
            }
        }

        var ev = await prober.ProbeAsync(ip, plan, ct);
        if (_sightings.TryGetValue(ip, out var seen))
        {
            ev.MulticastAnswer = true;
            ev.MdnsHost ??= seen.MdnsHost;
            foreach (var svc in seen.MdnsServices.Where(x => !ev.MdnsServices.Contains(x))) ev.MdnsServices.Add(svc);
            ev.SsdpServer ??= seen.SsdpServer;
            ev.SsdpLocation ??= seen.SsdpLocation;
        }
        methods.AddRange(ev.Methods().Where(m => !methods.Contains(m)));
        _adObjects.TryGetValue(target, out var adObject);
        var adNote = adObject is null ? "" : $" Active Directory: {adObject.DistinguishedName}{(adObject.LastLogon is { } ll ? $", last logon {ll:yyyy-MM-dd}" : "")}.";

        if (!ev.Present)
        {
            var silent = Evidence(ev, false, false, false, false);
            var r = ReachabilityClassifier.Classify(silent);
            var marked = r is Reachability.Offline or Reachability.Unresponsive ? await MarkUnreachableAsync(ip, ct) : 0;
            var row = new ResultRow(scanId, target, ip, hostname, ScanResultStatus.Unreachable, [], ReachabilityClassifier.Explain(r, silent) + adNote
                + (ev.Error is { } err ? $" Probe error: {err}." : "")
                + (marked > 0 ? " The device recorded at this address is not counted for the license while it does not answer." : ""),
                ev.DurationMs, false, null, Reachability: r, Methods: methods);
            await assets.RecordResultAsync(row, ct);
            await assets.RecordAddressAsync(row, false, ct);
            return new(ScanResultStatus.Unreachable, false, false, r);
        }

        if (hostname is null && await prober.ReverseLookupAsync(ip, timeout, ct) is { } ptr) { hostname = ptr; methods.Add(DiscoveryMethods.ReverseDns); }
        hostname ??= ev.NetBiosName?.ToLowerInvariant() ?? LocalName(ev.MdnsHost);

        // SNMP credentials are only tried on devices that answered the SNMP probe (when the profile probes SNMP).
        var snmpAnswered = ev.Udp.Any(u => u.Probe == "snmp");
        var hostCreds = plan.Has("snmp") && !snmpAnswered ? _creds.Where(c => !c.IsSnmp).ToList() : _creds;
        CollectionAttempt? attempt = null;
        if (hostCreds.Count > 0)
        {
            attempt = await agentless.TryCollectAsync(ip, hostname, ev.OpenPorts, true, hostCreds, TimeSpan.FromSeconds(Math.Max(15, cfg.TimeoutMs / 1000.0 * 10)), ct, _guard);
            if (attempt.Outcome == CollectionAttempt.Success) return await StoreInventoryAsync(scanId, target, ip, attempt, ev, methods, adObject, license, ct);
        }
        // Printers, switches, routers, firewalls, UPS: not Windows computers, so try the factory SNMP community too
        // (when the device answered SNMP; scans before build 173 had no SNMP probe and tried it on any non-Windows device).
        var windowsPorts = ev.OpenPorts.Intersect(new[] { 135, 139, 445, 3389, 5985, 5986 }).Any();
        var publicAllowed = _snmpPublic && !_creds.Any(c => c.Kind == "snmp_v2c" && c.Secret.Community == "public");
        if (publicAllowed && !windowsPorts && (snmpAnswered || cfg.UdpProbes is null))
        {
            var pub = await agentless.TryCollectAsync(ip, hostname, ev.OpenPorts, true, [PublicSnmp], Max(timeout, TimeSpan.FromMilliseconds(3000)), ct);
            if (pub.Outcome == CollectionAttempt.Success) return await StoreInventoryAsync(scanId, target, ip, pub, ev, methods, adObject, license, ct);
        }

        // No inventory protocol: recognise the device from its web interface, open ports, SNMP, SSDP and mDNS.
        var web = await WebFingerprinter.ProbeAsync(ip, ev.OpenPorts, TimeSpan.FromMilliseconds(Math.Max(1500, cfg.TimeoutMs * 2)), ct);
        if (web is not null) methods.Add(DiscoveryMethods.Http);
        var fingerprint = Zentriq.Inventory.DeviceFingerprint.Combine(WebFingerprinter.Recognise(web),
            Zentriq.Inventory.DeviceFingerprint.FromText(ev.SnmpDescription, "SNMP sysDescr"),
            Zentriq.Inventory.DeviceFingerprint.FromText(ev.SsdpServer, "SSDP server"),
            FromMdns(ev.MdnsServices),
            Zentriq.Inventory.DeviceFingerprint.FromPorts(ev.OpenPorts));
        var mgmt = ev.OpenPorts.Intersect(ManagementPorts).ToArray();
        string status, detail;
        if (attempt is { Outcome: CollectionAttempt.AuthFailed })
        {
            status = ScanResultStatus.AuthFailed;
            detail = attempt.Detail;
        }
        else if (attempt is { Outcome: CollectionAttempt.Failed })
        {
            status = ScanResultStatus.InventoryFailed;
            detail = attempt.Detail;
        }
        else if (mgmt.Length > 0)
        {
            status = ScanResultStatus.ReachableUnauthenticated;
            detail = $"Responded; management ports open ({string.Join(',', mgmt)}). " + (attempt?.Detail ?? "Add credentials to the scan, or install the Zentriq Agent, to collect inventory.");
        }
        else
        {
            status = ScanResultStatus.InventoryUnavailable;
            detail = ev.OpenPorts.Length > 0
                ? $"Responded (open: {string.Join(',', ev.OpenPorts)}); no supported inventory protocol is exposed."
                : ev.TcpRefused && !ev.IcmpReply && !ev.ArpReply ? "Host refused connections on probed ports."
                : "Host is up but exposes no probed TCP port.";
        }

        if (fingerprint.DeviceType is { } recognised)
            detail += $" Recognised as {Zentriq.Inventory.DeviceTypes.Get(recognised)?.Label ?? recognised}{(fingerprint.Manufacturer is { } mk ? $" ({(fingerprint.Model is { } md ? (md.StartsWith(mk, StringComparison.OrdinalIgnoreCase) ? md : mk + " " + md) : mk)})" : "")}: {string.Join("; ", fingerprint.Evidence)}.";
        // Only refused connections, no name, nothing recognised: often a router or firewall answering for an unused address.
        // Such an address is listed in the scan results but not added as a device (and so takes no license).
        var identified = !ev.RefusedOnly || hostname is not null || ev.Mac is not null || fingerprint.DeviceType is not null;
        var o = await assets.ReconcileAsync(ip, hostname, ev.Mac, ev.OpenPorts, fingerprint, license, identified, ct);
        var assetNote = o.Note;
        if (o.Id is null && !identified)
            assetNote = "Not added to the inventory: only refused connections and nothing identifies a device at this address (routers and firewalls often answer for unused addresses). " +
                        "It is added once it has a name in DNS, an open port or the Zentriq Agent.";
        if (o.Id is { } aid && adObject is not null) await AddIdentifierAsync(aid, "ad_object_guid", adObject.ObjectGuid.ToString("D"), ct);
        if (o.Id is { } aiAsset) await AiNetworkAsync(aiAsset, ip, ev.OpenPorts, ct);

        var e = Evidence(ev, false, hostname is not null, fingerprint.DeviceType is not null, false);
        var reachability = ReachabilityClassifier.Classify(e);
        detail = ReachabilityClassifier.Explain(reachability, e) + " " + detail + (assetNote is null ? "" : " " + assetNote) + adNote + EvidenceNote(ev);
        var result = new ResultRow(scanId, target, ip, hostname, status, ev.OpenPorts, detail, ev.DurationMs, o.Created, o.Id,
            Reachability: reachability, Methods: methods, ResponseMs: ev.ResponseMs, Mac: ev.Mac, UdpServices: ev.Udp.Select(u => u.Probe).Distinct().ToList(), Services: Services(ev, web));
        await assets.RecordResultAsync(result, ct);
        await assets.RecordAddressAsync(result, true, ct);
        return new(status, o.Created, o.Updated, reachability);
    }

    private async Task<TargetOutcome> StoreInventoryAsync(Guid scanId, string target, IPAddress ip, CollectionAttempt attempt, HostEvidence ev, List<string> methods,
        DirectoryComputer? ad, Application.Licensing.LicenseStatus license, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        var r = await inventoryStore.ApplyAsync(conn, attempt.Document!, new MatchHints(Ip: ip), license, ct);
        var detail = attempt.Detail + (r.Note is null ? "" : " " + r.Note);
        if (r.AssetId is { } id && ad is not null) await AddIdentifierAsync(id, "ad_object_guid", ad.ObjectGuid.ToString("D"), ct);
        if (r.AssetId is { } aiAsset) await AiNetworkAsync(aiAsset, ip, ev.OpenPorts, ct);
        var host = attempt.Document!.Device.Fqdn ?? attempt.Document.Device.Hostname;
        var status = r.AssetId is null ? ScanResultStatus.InventoryFailed : ScanResultStatus.Success;
        var e = Evidence(ev, r.AssetId is not null, host is not null, true, false);
        var reachability = ReachabilityClassifier.Classify(e);
        var all = methods.Append(DiscoveryMethods.Inventory).Distinct().ToList();
        var mac = ev.Mac ?? attempt.Document.Network.Select(n => n.Mac).FirstOrDefault(Protocols.IsUsableMac);
        var row = new ResultRow(scanId, target, ip, host, status, ev.OpenPorts, ReachabilityClassifier.Explain(reachability, e) + " " + detail + EvidenceNote(ev),
            ev.DurationMs, r.Created, r.AssetId, attempt.Protocol, attempt.CredentialId, reachability, all, ev.ResponseMs, mac,
            ev.Udp.Select(u => u.Probe).Distinct().ToList(), Services(ev, null));
        await assets.RecordResultAsync(row, ct);
        await assets.RecordAddressAsync(row, true, ct);
        return new(status, r.Created, !r.Created && r.AssetId is not null, reachability);
    }

    private static ReachabilityEvidence Evidence(HostEvidence ev, bool inventoried, bool hasName, bool recognised, bool error) => new()
    {
        IcmpReply = ev.IcmpReply, IcmpHostUnreachable = ev.IcmpHostUnreachable, IcmpProhibited = ev.IcmpProhibited, ArpReply = ev.ArpReply,
        OnLocalSubnet = ev.OnLocalSubnet, OpenTcpPorts = ev.OpenPorts.Length, TcpRefused = ev.TcpRefused || ev.UdpRefused, UdpServices = ev.Udp.Count,
        MulticastAnswer = ev.MulticastAnswer, Inventoried = inventoried, HasName = hasName || ev.NetBiosName is not null || ev.MdnsHost is not null,
        HasMac = ev.Mac is not null, Recognised = recognised, ProbeError = error || ev.Error is not null,
    };

    /// <summary>"Evidence: …" sentence listing what answered and how fast.</summary>
    private static string EvidenceNote(HostEvidence ev)
    {
        var parts = new List<string>();
        if (ev.IcmpReply) parts.Add($"ping {ev.IcmpMs} ms");
        if (ev.ArpReply) parts.Add($"ARP {ev.Mac}");
        else if (ev.Mac is not null) parts.Add($"MAC {ev.Mac}");
        if (ev.OpenPorts.Length > 0) parts.Add("TCP " + string.Join(", ", ev.OpenPorts));
        else if (ev.TcpRefused) parts.Add("TCP refused");
        foreach (var u in ev.Udp) parts.Add(u.Summary);
        if (ev.MulticastAnswer && ev.Udp.All(u => u.Probe is not ("mdns" or "ssdp"))) parts.Add("answered the local mDNS / SSDP query");
        if (ev.MdnsServices.Count > 0 && ev.Udp.All(u => u.Probe != "mdns")) parts.Add("mDNS services " + string.Join(", ", ev.MdnsServices.Take(6)));
        if (ev.SsdpServer is not null && ev.Udp.All(u => u.Probe != "ssdp")) parts.Add("SSDP " + ev.SsdpServer);
        return parts.Count == 0 ? "" : " Evidence: " + string.Join("; ", parts) + ".";
    }

    private static List<ServiceSeen> Services(HostEvidence ev, WebFingerprinter.WebInfo? web)
    {
        var list = new List<ServiceSeen>();
        int? webPort = web is not null && Uri.TryCreate(web.Url, UriKind.Absolute, out var u) ? u.Port : null;
        foreach (var p in ev.OpenPorts)
        {
            var entry = ServiceCatalog.ForTcp(p);
            list.Add(new ServiceSeen(p, "tcp", entry?.Name ?? $"TCP {p}", entry?.Category ?? "Other", p == webPort && web!.Text.Length > 0 ? Trunc(web.Text, 200) : null));
        }
        foreach (var a in ev.Udp)
        {
            var entry = ServiceCatalog.ForUdp(a.Probe);
            list.Add(new ServiceSeen(a.Port, "udp", entry?.Name ?? a.Probe, entry?.Category ?? "Other", Trunc(a.Summary, 200)));
        }
        return list;
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    /// <summary>"printer.local" → "printer".</summary>
    private static string? LocalName(string? mdnsHost) =>
        string.IsNullOrWhiteSpace(mdnsHost) ? null : (mdnsHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? mdnsHost[..^6] : mdnsHost).ToLowerInvariant();

    /// <summary>Device type from the services a device announces over mDNS (printers, cameras, NAS, media players).</summary>
    internal static Zentriq.Inventory.Fingerprint? FromMdns(IReadOnlyCollection<string> services)
    {
        bool Any(params string[] s) => services.Any(x => s.Any(t => x.StartsWith(t, StringComparison.OrdinalIgnoreCase)));
        string? type = Any("_ipp.", "_ipps.", "_printer.", "_pdl-datastream.") ? (Any("_scanner.", "_uscan.") ? "mfp" : "printer")
            : Any("_uscan.", "_scanner.") ? "scanner"
            : Any("_axis-video.", "_rtsp.") ? "ip_camera"
            : Any("_adisk.", "_afpovertcp.", "_nfs.") ? "storage"
            : Any("_sip.") ? "ip_phone"
            : Any("_airplay.", "_raop.", "_googlecast.", "_hap.", "_homekit.", "_spotify-connect.") ? "iot"
            : null;
        if (type is null) return null;
        return new Zentriq.Inventory.Fingerprint { DeviceType = type, Evidence = ["mDNS services: " + string.Join(", ", services.Take(5))] };
    }

    private async Task AddIdentifierAsync(Guid assetId, string kind, string value, CancellationToken ct)
    {
        if (value == Guid.Empty.ToString("D")) return;
        await using var cmd = ds.CreateCommand("INSERT INTO zentriq.asset_identifiers (asset_id, kind, value) VALUES (@a, @k, @v) ON CONFLICT (kind, value) DO NOTHING");
        cmd.Parameters.AddWithValue("a", assetId);
        cmd.Parameters.AddWithValue("k", kind);
        cmd.Parameters.AddWithValue("v", value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Enabled AD computer objects under the base DN become hostname targets.</summary>
    /// <summary>AI services that identify themselves on the device's open ports (build 176); never fails the scan.</summary>
    private async Task AiNetworkAsync(Guid assetId, IPAddress ip, int[] openPorts, CancellationToken ct)
    {
        try
        {
            var catalog = await AiStore.CatalogAsync(ds, ct);
            var (found, probed) = await AiNetworkProber.ProbeAsync(ip, openPorts, catalog, TimeSpan.FromSeconds(3), ct);
            if (!probed) return;
            await using var conn = await ds.OpenConnectionAsync(ct);
            await AiStore.SaveNetworkAsync(conn, assetId, found, probed, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogDebug(ex, "AI service probe of {Ip} failed", ip); }
    }

    private async Task<int> SettingIntAsync(string key, int fallback, CancellationToken ct)
    {
        try
        {
            await using var cmd = ds.CreateCommand("SELECT value::text FROM zentriq.system_settings WHERE key = @k");
            cmd.Parameters.AddWithValue("k", key);
            return int.TryParse(((await cmd.ExecuteScalarAsync(ct)) as string)?.Trim('"'), out var v) ? v : fallback;
        }
        catch (NpgsqlException) { return fallback; }
    }

    /// <summary>
    /// One audit event per credential the scan used (build 175): sign-ins attempted, succeeded and rejected, and whether
    /// the credential was paused. Names only: no secrets, no user names of other credentials.
    /// </summary>
    private async Task AuditCredentialsAsync(Guid scanId, JobContext context, CancellationToken ct)
    {
        foreach (var (id, st) in _guard.All)
        {
            var c = _creds.FirstOrDefault(x => x.Id == id);
            if (c is null || st.Attempts == 0) continue;
            var outcome = st.Rejected > 0 || st.Paused ? "Failure" : "Success";
            try
            {
                await audit.WriteAsync(Zentriq.Infrastructure.Audit.AuditActor.System("discovery-scan"), "scan.credential_use", c.Name, outcome,
                    new { scanId, credentialId = id, kind = c.Kind, attempts = st.Attempts, succeeded = st.Successes, rejected = st.Rejected, errors = st.Errors,
                          paused = st.Paused, maxFailures = _guard.MaxFailures, lastRejection = st.LastRejection }, ct: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning("Credential audit for scan {Scan} failed: {Message}", scanId, ex.Message); }
            if (st.Paused)
                await context.LogAsync($"Credential '{c.Name}' was paused for the rest of the scan after {st.Rejected} rejected sign-ins (limit {_guard.MaxFailures}, setting discovery.max_credential_failures). Check its password before the next scan.", "warning", ct);
        }
    }

    private async Task<List<string>> DirectoryTargetsAsync(Guid scanId, Config cfg, JobContext context, CancellationToken ct)
    {
        var d = cfg.Directory ?? throw new PermanentJobException("Directory settings are missing.");
        await using var limitCmd = ds.CreateCommand("SELECT value::text FROM zentriq.system_settings WHERE key = 'discovery.ad_page_limit'");
        var limit = int.TryParse(((await limitCmd.ExecuteScalarAsync(ct)) as string)?.Trim('"'), out var l) ? l : 20000;
        List<DirectoryComputer> computers;
        if (d.ConnectionId is { } connId)
        {
            computers = await ComputersFromConnectionAsync(scanId, connId, Math.Min(limit, cfg.MaxTargets), ct);
        }
        else
        {
            List<ScanCredential> dirCreds;
            try { dirCreds = await ScanCredential.LoadAsync(ds, protector, d.CredentialId is { } cid ? [cid] : [], ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw new PermanentJobException("Directory credential could not be decrypted: " + ex.Message); }
            if (dirCreds.Count == 0) throw new PermanentJobException("The directory credential no longer exists.");
            try
            {
                computers = await Task.Run(() => DirectoryCollector.ListComputers(d.Server!, d.BaseDn!, d.Ldaps, dirCreds[0], Math.Min(limit, cfg.MaxTargets), TimeSpan.FromSeconds(60)), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var msg = Zentriq.Application.Security.Redactor.Redact(ex.Message);
                await FinishAsync(scanId, "failed", $"Active Directory query failed: {msg}", ct);
                throw new PermanentJobException($"Active Directory query failed ({d.Server}, {d.BaseDn}): {msg}");
            }
        }
        var cutoff = d.InactiveDays is > 0 ? DateTimeOffset.UtcNow.AddDays(-d.InactiveDays.Value) : (DateTimeOffset?)null;
        var targets = new List<string>();
        foreach (var c in computers)
        {
            var name = c.DnsHostName ?? c.Name;
            if (string.IsNullOrWhiteSpace(name)) continue;
            _adObjects[name] = c;
            if (cutoff is not null && c.LastLogon is { } ll && ll < cutoff)
            {
                await RecordAsync(scanId, name, null, name, ScanResultStatus.Skipped, [], $"Not scanned: no logon to the domain since {ll:yyyy-MM-dd} (inactive > {d.InactiveDays} days). {c.DistinguishedName}", null, false, null, ct);
                continue;
            }
            targets.Add(name);
        }
        await context.LogAsync($"Active Directory: {computers.Count} enabled computer object(s) under {d.BaseDn}; {targets.Count} to scan.", ct: ct);
        return targets;
    }

    /// <summary>Lists enabled computers through a saved AD connection and refreshes them in directory_objects.</summary>
    private async Task<List<DirectoryComputer>> ComputersFromConnectionAsync(Guid scanId, Guid connectionId, int limit, CancellationToken ct)
    {
        Zentriq.Infrastructure.ActiveDirectory.DirectoryConnectionInfo? info;
        try { info = await directoryStore.LoadAsync(connectionId, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new PermanentJobException("The directory password could not be decrypted: " + ex.Message); }
        if (info is null) throw new PermanentJobException("The Active Directory connection no longer exists.");
        try
        {
            var entries = await Task.Run(() =>
            {
                using var ldap = Zentriq.Infrastructure.ActiveDirectory.DirectoryClient.Connect(info.Settings, TimeSpan.FromSeconds(60));
                return Zentriq.Infrastructure.ActiveDirectory.DirectoryClient.Search(ldap, info.Settings.BaseDn, Zentriq.Infrastructure.ActiveDirectory.DirectoryClient.Computers, "computer", limit).ToList();
            }, ct);
            await using (var conn = await ds.OpenConnectionAsync(ct))
            {
                foreach (var e in entries) await directoryStore.UpsertAsync(conn, connectionId, e, ct);
            }
            return entries.Where(e => e.Enabled != false)
                .Select(e => new DirectoryComputer(e.Name ?? e.SamAccountName?.TrimEnd('$') ?? "", e.DnsHostName, e.OperatingSystem, e.ObjectGuid, e.LastLogon, e.DistinguishedName))
                .ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var msg = ex switch
            {
                System.DirectoryServices.Protocols.LdapException le => Zentriq.Infrastructure.ActiveDirectory.DirectoryClient.Explain(le, info.Settings),
                _ => Zentriq.Application.Security.Redactor.Redact(ex.Message),
            };
            await FinishAsync(scanId, "failed", $"Active Directory query failed: {msg}", ct);
            throw new PermanentJobException($"Active Directory query failed ({info.Settings.ServerHost}, {info.Settings.BaseDn}): {msg}");
        }
    }

    /// <summary>
    /// The address did not answer: devices recorded at it without an active agent are marked, so they are not counted for
    /// the license until they answer again. Returns the number of devices marked.
    /// </summary>
    private async Task<int> MarkUnreachableAsync(IPAddress ip, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            UPDATE zentriq.assets SET unreachable_since = now()
             WHERE status = 'active' AND primary_ip = @ip
               AND NOT EXISTS (SELECT 1 FROM zentriq.agent_registrations r WHERE r.asset_id = assets.id AND r.status = 'active')
            """);
        cmd.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = ip });
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>Port-based first guess; refined later by credentialed inventory.</summary>
    internal static (string Category, string? OsFamily) Classify(int[] open) => DiscoveryAssets.Classify(open);

    // ---- persistence helpers ----------------------------------------------------------------

    /// <summary>Management addresses of LLDP/CDP neighbours of the devices found by this scan that are not yet targets.</summary>
    private async Task<List<string>> NeighborTargetsAsync(Guid scanId, Config cfg, List<string> targets, CancellationToken ct)
    {
        var known = new HashSet<string>(targets, StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        await using var cmd = ds.CreateCommand("""
            SELECT DISTINCT host(nb.remote_address) FROM zentriq.network_neighbors nb
              JOIN zentriq.scan_results r ON r.asset_id = nb.asset_id AND r.scan_id = @s
             WHERE nb.remote_address IS NOT NULL AND family(nb.remote_address) = 4
               AND (nb.capabilities && ARRAY['bridge','router','wlan-ap']::text[] OR cardinality(nb.capabilities) = 0)
             LIMIT 2048
            """);
        cmd.Parameters.AddWithValue("s", scanId);
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) found.Add(r.GetString(0));
        var result = new List<string>();
        var already = targets.Count(t => !t.Contains('/'));
        foreach (var addr in found)
        {
            if (known.Contains(addr) || result.Count >= 256) continue;
            // Same validation as the targets typed in: in the approved scopes and not excluded.
            var parsed = TargetParser.Parse(addr, cfg.ExcludeText, new ScanSafeguards(cfg.ApprovedScopes, cfg.MaxTargets, 0));
            if (!parsed.IsValid || !TargetParser.Expand(parsed, 1).Any()) continue;
            if (already + result.Count >= cfg.MaxTargets) break;
            result.Add(addr);
        }
        return result;
    }

    private async Task<(string Status, string Config)?> LoadScanAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT status, config::text FROM zentriq.discovery_scans WHERE id = @id");
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? (r.GetString(0), r.GetString(1)) : null;
    }

    private async Task<HashSet<string>> ExistingResultsAsync(Guid scanId, CancellationToken ct)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = ds.CreateCommand("SELECT target FROM zentriq.scan_results WHERE scan_id = @id AND status <> 'cancelled'");
        cmd.Parameters.AddWithValue("id", scanId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) set.Add(r.GetString(0));
        return set;
    }

    private async Task MarkRunningAsync(Guid scanId, int total, int processed, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            UPDATE zentriq.discovery_scans SET status = CASE WHEN status = 'cancelling' THEN status ELSE 'running' END,
                   started_at = COALESCE(started_at, now()), total_targets = @t, processed = @p WHERE id = @id
            """);
        cmd.Parameters.AddWithValue("id", scanId);
        cmd.Parameters.AddWithValue("t", total);
        cmd.Parameters.AddWithValue("p", processed);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task ProgressAsync(Guid scanId, int processed, int created, int updated, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            UPDATE zentriq.discovery_scans SET processed = GREATEST(processed, @p),
                   assets_created = (SELECT count(*) FROM zentriq.scan_results WHERE scan_id = @id AND asset_created),
                   assets_updated = GREATEST(assets_updated, @u)
             WHERE id = @id
            """);
        cmd.Parameters.AddWithValue("id", scanId);
        cmd.Parameters.AddWithValue("p", processed);
        cmd.Parameters.AddWithValue("u", updated);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task FinishAsync(Guid scanId, string status, string? error, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("UPDATE zentriq.discovery_scans SET status = @s, finished_at = now(), error = @e, phase = NULL WHERE id = @id");
        cmd.Parameters.AddWithValue("id", scanId);
        cmd.Parameters.AddWithValue("s", status);
        cmd.Parameters.Add(new NpgsqlParameter("e", NpgsqlDbType.Text) { Value = (object?)error ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<bool> IsCancelRequestedAsync(Guid jobId)
    {
        await using var cmd = ds.CreateCommand("SELECT cancel_requested FROM zentriq.jobs WHERE id = @id");
        cmd.Parameters.AddWithValue("id", jobId);
        return await cmd.ExecuteScalarAsync() is true;
    }

    private async Task SetPhaseAsync(Guid scanId, string? phase, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("UPDATE zentriq.discovery_scans SET phase = @p WHERE id = @id");
        cmd.Parameters.AddWithValue("id", scanId);
        cmd.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Text) { Value = (object?)phase ?? DBNull.Value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private Task RecordAsync(Guid scanId, string target, IPAddress? ip, string? hostname, string status, int[] ports, string detail, int? durationMs, bool created, Guid? assetId, CancellationToken ct) =>
        assets.RecordResultAsync(new ResultRow(scanId, target, ip, hostname, status, ports, detail, durationMs, created, assetId), ct);
}
