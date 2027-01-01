using System.Net;
using System.Text.RegularExpressions;

namespace Zentriq.Infrastructure.Identity;

/// <summary>What one observation (an agent's inventory, a credentialed scan, a discovery probe) says about a device.</summary>
public sealed record IdentityEvidence
{
    public Guid? AgentId { get; init; }
    public string? SmbiosUuid { get; init; }
    public string? Serial { get; init; }
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }
    public IReadOnlyList<string> Macs { get; init; } = [];
    public string? Hostname { get; init; }
    public string? Fqdn { get; init; }
    public IPAddress? Ip { get; init; }
    /// <summary>The observation read the device's own hardware (agent or credentialed inventory), not only probed it.</summary>
    public bool Inventoried { get; init; }

    public string? UuidKey => AssetIdentity.UuidKey(SmbiosUuid);
    public string? SerialKey => AssetIdentity.SerialKey(Manufacturer, Serial);
    public string? NameKey => AssetIdentity.NameKey(Hostname ?? Fqdn);
    public IReadOnlyList<string> MacKeys => Macs.Select(AssetIdentity.MacKey).OfType<string>().Distinct().ToList();
    public bool HasHardwareIdentity => UuidKey is not null || SerialKey is not null;
}

/// <summary>An existing active asset that shares at least one piece of evidence with an observation.</summary>
public sealed record IdentityCandidate
{
    public Guid AssetId { get; init; }
    /// <summary>A retired asset: considered only when no active one fits well.</summary>
    public bool Retired { get; init; }
    public IReadOnlyList<Guid> AgentIds { get; init; } = [];
    /// <summary>Agents registered to this asset that checked in during the last day.</summary>
    public IReadOnlyList<Guid> LiveAgentIds { get; init; } = [];
    public IReadOnlyList<string> SmbiosUuids { get; init; } = [];
    public IReadOnlyList<string> SerialKeys { get; init; } = [];
    public IReadOnlyList<string> Macs { get; init; } = [];
    public string? Hostname { get; init; }
    public string? Fqdn { get; init; }
    public string? Manufacturer { get; init; }
    public string? Model { get; init; }
    /// <summary>Addresses the asset has now (its own inventory or the last scan).</summary>
    public IReadOnlyList<IPAddress> CurrentIps { get; init; } = [];
    /// <summary>Addresses tied to the asset by stronger evidence in the last 24 hours: its own inventory (agent /
    /// credentialed scan) reported them, or a scan saw them with the asset's adapter.</summary>
    public IReadOnlyList<IPAddress> FreshInventoryIps { get; init; } = [];
    public bool Inventoried { get; init; }
    /// <summary>Created from ambiguous evidence and waiting for an administrator's review.</summary>
    public bool PendingReview { get; init; }
    public DateTimeOffset LastSeen { get; init; }

    public IReadOnlyList<string> UuidKeys => SmbiosUuids.Select(AssetIdentity.UuidKey).OfType<string>().Distinct().ToList();
    public IReadOnlyList<string> MacKeys => Macs.Select(AssetIdentity.MacKey).OfType<string>().Distinct().ToList();
    public string? NameKey => AssetIdentity.NameKey(Hostname ?? Fqdn);
    /// <summary>Known only by an address: no name, adapter, hardware identity or agent.</summary>
    public bool AddressOnly => NameKey is null && MacKeys.Count == 0 && UuidKeys.Count == 0 && SerialKeys.Count == 0 && AgentIds.Count == 0;
}

/// <summary>A match considered, with its score and the reasons (evidence that agreed, evidence that disagreed).</summary>
public sealed record IdentityMatch(Guid AssetId, int Score, bool Accepted, bool Strong, IReadOnlyList<string> Reasons, IReadOnlyList<string> Conflicts);

/// <summary>Something an administrator should look at: a possible duplicate, an ambiguous match, a reused identity.</summary>
public sealed record IdentityReviewHint(Guid OtherAssetId, string Kind, string Reason);

/// <summary>
/// The outcome: <c>matched</c> (update <see cref="AssetId"/>), <c>new</c> (create an asset), or <c>ambiguous</c> (the
/// evidence fits several assets equally: create an asset and ask an administrator, never merge automatically).
/// </summary>
public sealed record IdentityDecision(string Outcome, Guid? AssetId, int Confidence, IReadOnlyList<string> Reasons,
    IReadOnlyList<IdentityMatch> Considered, IReadOnlyList<IdentityReviewHint> Review)
{
    /// <summary>The asset is a retired one that was recognised by its hardware, its agent or its adapter.</summary>
    public bool Retired { get; init; }
}

/// <summary>
/// Build 181 (Phase 7): one stable identity per device. Evidence is weighed, strongest first: the endpoint agent's
/// identity, the hardware (SMBIOS) UUID, the serial number (per manufacturer), globally unique MAC addresses,
/// manufacturer and model, the host name, and the IP address. Conflicting hardware evidence vetoes a match. An IP
/// address is never a permanent identity: it identifies only a device that has nothing else (a device known only by its
/// address) or one that stronger evidence (its own inventory, or its adapter seen at the address) tied to that address
/// within the last day. When the evidence fits more than one
/// asset equally, nothing is merged: the decision is <c>ambiguous</c> and goes to the administrator's review.
/// </summary>
public static class AssetIdentity
{
    // Weights (each match explains itself through its reasons).
    public const int AgentWeight = 100, UuidWeight = 95, SerialWeight = 90, MacWeight = 70, ExtraMacWeight = 5, FqdnWeight = 40,
        NameWeight = 35, CurrentIpWeight = 20, FreshIpWeight = 25, ModelWeight = 10;

    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "localhost", "unknown", "android", "iphone", "ipad", "printer", "default", "none", "desktop", "laptop", "pc", "user", "admin", "host", "server",
    };

    private static readonly HashSet<string> SerialPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "to be filled by o.e.m.", "to be filled by oem", "default string", "system serial number", "system manufacturer", "system product name",
        "system version", "not specified", "not applicable", "none", "n/a", "na", "oem", "o.e.m.", "chassis serial number", "base board serial number",
        "invalid", "unknown", "empty", "serial", "123456789", "0123456789", "xxxxxxxxxx", "type1productconfigid", "type1family", "sku", "not available",
    };

    // Firmware UUIDs that many machines share (unset, test values, or byte-pattern placeholders).
    private static readonly HashSet<string> UuidPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "03000200-0400-0500-0006-000700080009", "00020003-0004-0005-0006-000700080009", "12345678-1234-5678-90AB-CDDEEFAABBCC",
        "4C4C4544-0000-1010-8000-80C04F000000",
    };
    private static readonly Regex SameChar = new(@"^(.)\1*$", RegexOptions.Compiled);

    private static readonly HashSet<string> ContainerPlatforms = new(StringComparer.OrdinalIgnoreCase)
    {
        "docker", "podman", "lxc", "lxc-libvirt", "systemd-nspawn", "openvz", "rkt", "wsl", "proot", "pouch", "container-other", "containerd",
    };

    /// <summary>
    /// A container (Docker, Podman, LXC, WSL …) reads its host's firmware: the hardware UUID and serial it reports are
    /// the host's, not its own, so they are not used as its identity.
    /// </summary>
    public static bool IsContainer(string? virtualPlatform) => virtualPlatform is not null && ContainerPlatforms.Contains(virtualPlatform.Trim());

    /// <summary>The SMBIOS UUID in upper case, or null when it is a placeholder that many machines share.</summary>
    public static string? UuidKey(string? uuid)
    {
        if (string.IsNullOrWhiteSpace(uuid)) return null;
        var t = uuid.Trim().Trim('{', '}').ToUpperInvariant();
        // Normally a GUID; some firmware and platforms report other formats, kept when not a placeholder.
        var hex = t.Replace("-", "");
        if (hex.Length < 8 || SameChar.IsMatch(hex) || UuidPlaceholders.Contains(t) || SerialPlaceholders.Contains(t)) return null;
        return t;
    }

    /// <summary>"manufacturer|SERIAL" (serials are only unique per manufacturer), or null for placeholders and short values.</summary>
    public static string? SerialKey(string? manufacturer, string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        var s = serial.Trim();
        if (s.Length < 4 || SerialPlaceholders.Contains(s) || SameChar.IsMatch(s)) return null;
        return $"{(manufacturer ?? "").Trim().ToLowerInvariant()}|{s.ToUpperInvariant()}";
    }

    /// <summary>A globally unique MAC address as AA:BB:CC:DD:EE:FF; null for multicast and locally administered (VPN, randomised Wi-Fi) addresses.</summary>
    public static string? MacKey(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return null;
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        if (hex.Length != 12 || SameChar.IsMatch(hex)) return null;
        var first = Convert.ToByte(hex[..2], 16);
        if ((first & 0b11) != 0) return null;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2)));
    }

    /// <summary>The short host name in lower case, or null for generic names that many devices use.</summary>
    public static string? NameKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim().TrimEnd('.').Split('.')[0].ToLowerInvariant();
        if (n.Length == 0 || GenericNames.Contains(n) || IPAddress.TryParse(n, out _)) return null;
        return n;
    }

    private static string? Norm(string? s) => string.IsNullOrWhiteSpace(s) ? null : Regex.Replace(s.Trim().ToLowerInvariant(), @"[^a-z0-9]", "");

    /// <summary>Weighs one candidate against the evidence.</summary>
    public static IdentityMatch Evaluate(IdentityEvidence e, IdentityCandidate c, int sameNameCandidates)
    {
        var reasons = new List<string>();
        var conflicts = new List<string>();
        var score = 0;
        var strong = false;

        // ---- conflicts that veto: different hardware ------------------------------------------------------------
        var eUuid = e.UuidKey;
        var cUuids = c.UuidKeys;
        var eSerial = e.SerialKey;
        var hardwareConflict = false;
        if (eUuid is not null && cUuids.Count > 0 && !cUuids.Contains(eUuid))
        {
            conflicts.Add($"different hardware UUID ({eUuid} here, {cUuids[0]} on the asset)");
            hardwareConflict = true;
        }
        if (eSerial is not null && c.SerialKeys.Count > 0 && !c.SerialKeys.Contains(eSerial))
        {
            conflicts.Add($"different serial number ({eSerial.Split('|')[1]} here, {c.SerialKeys[0].Split('|')[1]} on the asset)");
            hardwareConflict = true;
        }

        // ---- agreement -------------------------------------------------------------------------------------------
        var agentMatch = e.AgentId is { } aid && c.AgentIds.Contains(aid);
        if (agentMatch) { score = Math.Max(score, AgentWeight); reasons.Add("same endpoint agent"); }
        var uuidMatch = eUuid is not null && cUuids.Contains(eUuid);
        if (uuidMatch) { score = Math.Max(score, UuidWeight); reasons.Add("same hardware UUID " + eUuid); }
        var serialMatch = eSerial is not null && c.SerialKeys.Contains(eSerial);
        if (serialMatch) { score = Math.Max(score, SerialWeight); reasons.Add("same serial number " + eSerial!.Split('|')[1]); }
        if (uuidMatch && serialMatch) score = 100;

        var eMacs = e.MacKeys;
        var cMacs = c.MacKeys;
        var sharedMacs = eMacs.Intersect(cMacs).ToList();
        var macConflict = eMacs.Count > 0 && cMacs.Count > 0 && sharedMacs.Count == 0;
        if (sharedMacs.Count > 0)
        {
            score = Math.Max(score, Math.Min(MacWeight + ExtraMacWeight * (sharedMacs.Count - 1), 80));
            reasons.Add(sharedMacs.Count == 1 ? "same network adapter " + sharedMacs[0] : $"{sharedMacs.Count} network adapters in common");
        }

        var eName = e.NameKey;
        var nameMatch = eName is not null && eName == c.NameKey;
        var fqdnMatch = nameMatch && e.Fqdn is not null && c.Fqdn is not null && string.Equals(e.Fqdn.TrimEnd('.'), c.Fqdn.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
        var nameConflict = eName is not null && c.NameKey is not null && !nameMatch;
        var nameScore = fqdnMatch ? FqdnWeight : nameMatch ? NameWeight : 0;
        if (nameMatch) reasons.Add(fqdnMatch ? "same name " + e.Fqdn!.ToLowerInvariant() : "same host name " + eName);

        var ipCurrent = e.Ip is not null && c.CurrentIps.Any(i => i.Equals(e.Ip));
        var ipFresh = e.Ip is not null && c.FreshInventoryIps.Any(i => i.Equals(e.Ip));
        var ipScore = ipFresh ? FreshIpWeight : ipCurrent ? CurrentIpWeight : 0;
        if (ipFresh) reasons.Add($"address {e.Ip} tied to this device by its adapter or its own inventory in the last day");
        else if (ipCurrent) reasons.Add($"current address {e.Ip}");

        var mfr = Norm(e.Manufacturer); var cMfr = Norm(c.Manufacturer);
        var mdl = Norm(e.Model); var cMdl = Norm(c.Model);
        var modelMatch = mfr is not null && mdl is not null && mfr == cMfr && mdl == cMdl;
        var modelConflict = mfr is not null && mdl is not null && cMfr is not null && cMdl is not null && (mfr != cMfr || mdl != cMdl);
        if (modelConflict) conflicts.Add($"different make or model ({e.Manufacturer} {e.Model} here, {c.Manufacturer} {c.Model} on the asset)");

        // A second agent of this asset is checking in: an agent reinstall shares the adapters, a cloned VM does not.
        var otherLiveAgent = e.AgentId is { } me && c.LiveAgentIds.Any(a => a != me);
        if (otherLiveAgent) conflicts.Add("another agent registered to this asset is still checking in");

        bool accepted;
        if (hardwareConflict)
        {
            // Other hardware under the same agent and the same name: the mainboard was replaced (kept as the same asset,
            // flagged for review). With another name it is a different machine carrying a copied agent.
            accepted = agentMatch && nameMatch && !otherLiveAgent;
            strong = accepted;
        }
        else if (agentMatch || uuidMatch || serialMatch)
        {
            strong = true;
            // A cloned virtual machine can keep the hardware UUID, the serial and even the agent's identity, but gets new
            // adapters and usually a new name; a reinstalled agent or a renamed computer keeps its adapters.
            var cloneSigns = eMacs.Count > 0 && cMacs.Count > 0 && sharedMacs.Count == 0 && (nameConflict || (otherLiveAgent && !agentMatch));
            accepted = !cloneSigns;
            if (cloneSigns) conflicts.Add("same hardware identity but no network adapter in common" + (nameConflict ? " and a different name" : " while another agent is checking in") + ": possibly a cloned virtual machine");
        }
        else if (sharedMacs.Count > 0)
        {
            accepted = !modelConflict && !otherLiveAgent;
            score += modelMatch ? ModelWeight : 0;
        }
        else if (nameMatch)
        {
            // A name is weak evidence: accepted only without contradicting adapters, make or model, and only when one
            // asset has the name (duplicate host names go to review).
            score = nameScore + ipScore + (modelMatch ? ModelWeight : 0);
            if (macConflict) conflicts.Add("no network adapter in common");
            if (sameNameCandidates > 1) conflicts.Add($"{sameNameCandidates} assets have this host name");
            // An inventoried device and a newly inventoried one with no hardware evidence on the asset side: fine.
            accepted = !macConflict && !modelConflict && !otherLiveAgent && (sameNameCandidates == 1 || ipScore > 0);
        }
        else if (ipScore > 0)
        {
            // An address alone identifies only a device that has nothing better, or one that reported it itself just now.
            score = ipScore;
            if (nameConflict) conflicts.Add($"different host name ({eName} here, {c.NameKey} on the asset)");
            if (macConflict) conflicts.Add("no network adapter in common");
            var evidenceIsAddressOnly = eName is null && eMacs.Count == 0 && !e.HasHardwareIdentity && e.AgentId is null;
            accepted = !nameConflict && !macConflict && (c.AddressOnly || (ipFresh && evidenceIsAddressOnly));
            if (!accepted && !nameConflict && !macConflict) conflicts.Add("an address alone does not identify a known device");
        }
        else accepted = false;

        if (score > 100) score = 100;
        return new IdentityMatch(c.AssetId, score, accepted, strong, reasons, conflicts);
    }

    /// <summary>Chooses the asset for the evidence, or decides that it is new or ambiguous.</summary>
    /// <param name="preferred">The asset the caller already knows the observation belongs to (the agent's registered
    /// device, a device scanned on purpose); taken unless its hardware disagrees.</param>
    public static IdentityDecision Resolve(IdentityEvidence e, IReadOnlyList<IdentityCandidate> candidates, Guid? preferred = null)
    {
        var eName = e.NameKey;
        var sameName = eName is null ? 0 : candidates.Count(c => c.NameKey == eName);
        var considered = candidates.Select(c => Evaluate(e, c, sameName)).OrderByDescending(m => m.Score).ToList();
        if (preferred is { } pid && considered.FirstOrDefault(m => m.AssetId == pid) is { } pm
            && !pm.Conflicts.Any(c => c.StartsWith("different hardware UUID") || c.StartsWith("different serial") || c.Contains("cloned virtual machine")))
        {
            var reasons = pm.Reasons.Prepend("the observation belongs to this asset (agent registration or scan target)").ToList();
            var others = considered.Where(m => m.AssetId != pid && m.Accepted && (m.Strong || m.Score >= MacWeight))
                .Select(m => new IdentityReviewHint(m.AssetId, "duplicate", $"also matches this observation: {string.Join("; ", m.Reasons)}")).ToList();
            return new("matched", pid, Math.Max(pm.Score, pm.Strong ? pm.Score : SerialWeight), reasons, considered, others);
        }
        var accepted = considered.Where(m => m.Accepted).ToList();
        var review = new List<IdentityReviewHint>();

        // Assets that share the name but have other hardware: a different device with the same name, or a replacement.
        foreach (var m in considered.Where(m => !m.Accepted && m.Conflicts.Any(c => c.StartsWith("different hardware UUID") || c.StartsWith("different serial"))))
        {
            var c = candidates.First(x => x.AssetId == m.AssetId);
            if (eName is not null && c.NameKey == eName)
                review.Add(new(m.AssetId, "same_name_different_hardware", $"same host name {eName} but {string.Join("; ", m.Conflicts)}: another device with the same name, or a replacement"));
        }
        foreach (var m in considered.Where(m => !m.Accepted && m.Conflicts.Any(c => c.Contains("cloned virtual machine"))))
            review.Add(new(m.AssetId, "possible_clone", string.Join("; ", m.Reasons.Concat(m.Conflicts))));
        // The agent's identity seen on other hardware: a VM cloned with the agent installed (re-enroll the clone).
        if (e.AgentId is { } agent)
            foreach (var m in considered.Where(m => !m.Accepted && m.Reasons.Contains("same endpoint agent")))
                if (review.All(r => r.OtherAssetId != m.AssetId || r.Kind != "possible_clone"))
                    review.Add(new(m.AssetId, "agent_identity_reused", $"agent {agent:D} is registered to this asset, but {string.Join("; ", m.Conflicts)}: the agent was probably copied with a cloned machine; re-enroll it"));

        if (accepted.Count == 0)
        {
            // An address last reported by a known device: possibly the same device, but not enough to say so.
            // Not when the adapters disagree: another device took over the address (DHCP), nothing to review.
            foreach (var m in considered.Where(m => !m.Accepted && m.Reasons.Any(r => r.Contains("address")) && !m.Conflicts.Any(c => c.StartsWith("different") || c.StartsWith("no network adapter"))))
                review.Add(new(m.AssetId, "possible_match", $"{string.Join("; ", m.Reasons)}, but {string.Join("; ", m.Conflicts.DefaultIfEmpty("not enough other evidence"))}"));
            foreach (var m in considered.Where(m => !m.Accepted && m.Reasons.Any(r => r.StartsWith("same host name") || r.StartsWith("same name")) && !m.Conflicts.Any(c => c.StartsWith("different hardware") || c.StartsWith("different serial"))))
                if (review.All(r => r.OtherAssetId != m.AssetId))
                    review.Add(new(m.AssetId, "ambiguous_match", $"{string.Join("; ", m.Reasons)}, but {string.Join("; ", m.Conflicts)}"));
            var outcome = review.Any(r => r.Kind == "ambiguous_match") ? "ambiguous" : "new";
            return new(outcome, null, 0, [outcome == "new" ? "no existing asset matches the evidence" : "the evidence fits more than one asset"], considered, review);
        }

        var best = accepted[0];
        var second = accepted.Skip(1).FirstOrDefault();
        if (second is not null && !best.Strong && best.Score - second.Score < 10)
        {
            // Two assets fit weak evidence equally: one created earlier from the same unclear evidence takes the update.
            var pending = accepted.Where(m => best.Score - m.Score < 10).Select(m => candidates.First(c => c.AssetId == m.AssetId)).Where(c => c.PendingReview).ToList();
            if (pending.Count == 1)
            {
                var p = accepted.First(m => m.AssetId == pending[0].AssetId);
                return new("matched", p.AssetId, Math.Min(p.Score, 40), [.. p.Reasons, "record waiting for review"], considered, review);
            }
            foreach (var m in accepted.Where(m => best.Score - m.Score < 10))
                review.Add(new(m.AssetId, "ambiguous_match", $"{string.Join("; ", m.Reasons)} (fits {accepted.Count(x => best.Score - x.Score < 10)} assets equally)"));
            return new("ambiguous", null, 0, ["the evidence fits more than one asset"], considered, review);
        }
        if (best.Conflicts.Any(c => c.StartsWith("different hardware UUID") || c.StartsWith("different serial")))
            review.Add(new(best.AssetId, "hardware_identity_changed", $"the agent and name match, but {string.Join("; ", best.Conflicts)}: mainboard replaced, or a clone that kept the name"));
        // Other assets with strong evidence of their own: the same device recorded twice (merged by the duplicate check).
        foreach (var m in accepted.Skip(1).Where(m => m.Strong || m.Score >= MacWeight))
            review.Add(new(m.AssetId, "duplicate", $"also matches this observation: {string.Join("; ", m.Reasons)}"));
        return new("matched", best.AssetId, best.Score, best.Reasons, considered, review);
    }
}
