using System.Net;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Zentriq.Application.Licensing;
using Zentriq.Domain;
using Zentriq.Infrastructure.Licensing;
using Zentriq.Inventory;

namespace Zentriq.Infrastructure.Inventory;

public sealed record MatchHints(Guid? PreferredAssetId = null, IPAddress? Ip = null, Guid? AgentId = null);
public sealed record ApplyResult(Guid? AssetId, bool Created, string? Note);

/// <summary>
/// Stores an inventory document (from the agent or an agentless collector) on the matching asset, so a
/// device found by a network scan, Active Directory and an agent ends up as ONE asset and counts once
/// against the license. The asset is chosen by <see cref="Zentriq.Infrastructure.Identity.AssetIdentity"/> from all the
/// evidence (build 181). New assets are created only within the license capacity.
/// </summary>
public sealed class InventoryStore(LicensingService licensing, Zentriq.Infrastructure.Secrets.CredentialProtector? protector = null)
{
    public static readonly JsonSerializerOptions Json = Zentriq.Application.UtcDateTimeOffsetConverter.AddTo(new(JsonSerializerDefaults.Web));

    public async Task<ApplyResult> ApplyAsync(NpgsqlConnection conn, InventoryDocument doc, MatchHints hints, LicenseStatus license, CancellationToken ct)
    {
        doc = WithoutNulChars(doc);
        if (hints.Ip is { IsIPv4MappedToIPv6: true } mapped) hints = hints with { Ip = mapped.MapToIPv4() };
        // Hypervisors emulate laptop/desktop chassis and even batteries; a virtual machine is recorded as such.
        if (doc.Hardware.IsVirtual == true) doc.Device.Chassis = "virtual";
        // Build 181: a container reports its host's hardware UUID and serial; they are not its identity.
        WithoutHostIdentity(doc);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Build 181: one identity per device, from all the evidence; unclear evidence is never merged automatically.
        var evidence = Evidence(doc, hints);
        var decision = await MatchAsync(conn, tx, doc, hints, evidence, ct);
        var assetId = decision.AssetId;
        // A retired device in use again: the same record, if the licence has room for it (retired devices do not count).
        if (decision.Retired)
        {
            var (ok, note) = await ReactivateAsync(licensing, conn, tx, assetId!.Value, doc.Source, decision.Reasons, license, ct);
            if (!ok) { await tx.RollbackAsync(ct); return new(null, false, note); }
        }
        IPAddress? previousIp = null;
        if (assetId is { } existingId)
            await using (var pi = new NpgsqlCommand("SELECT primary_ip FROM zentriq.assets WHERE id = @id", conn, tx))
            {
                pi.Parameters.AddWithValue("id", existingId);
                previousIp = await pi.ExecuteScalarAsync(ct) as IPAddress;
            }
        var created = false;
        if (assetId is null)
        {
            var category = NormalizeCategory(doc.Device.Category);
            try
            {
                await licensing.EnsureCapacityAsync(conn, tx, Workloads.FromAssetCategory(category), 1, license, ct);
            }
            catch (WorkloadLimitExceededException ex)
            {
                await tx.RollbackAsync(ct);
                return new(null, false, "Asset not added: " + ex.Message);
            }
            assetId = Guid.NewGuid();
            await using var ins = new NpgsqlCommand("""
                INSERT INTO zentriq.assets (id, hostname, category, source, inventory_status, first_seen_at, last_seen_at)
                VALUES (@id, @h, @c, @s, 'success', now(), now())
                """, conn, tx);
            ins.Parameters.AddWithValue("id", assetId.Value);
            ins.Parameters.Add(Text("h", doc.Device.Hostname));
            ins.Parameters.AddWithValue("c", category);
            ins.Parameters.AddWithValue("s", doc.Source == "agent" ? "agent" : "discovery");
            await ins.ExecuteNonQueryAsync(ct);
            created = true;
        }

        // The previous inventory, to record what changed (hardware replaced, software installed / removed / updated).
        var (prevDoc, prevSoftware) = created ? (null, null) : await PreviousAsync(conn, tx, assetId.Value, ct);

        await UpdateAssetAsync(conn, tx, assetId.Value, doc, hints, ct);
        await UpsertHardwareAsync(conn, tx, assetId.Value, doc, ct);
        // Build 176: software categories, then packages and AI detections (own tables; packages never in the document).
        Zentriq.Inventory.Ai.AiCatalog? aiCatalog = null;
        try { aiCatalog = await AiStore.CatalogAsync(conn, tx, ct); } catch (PostgresException) { }
        SoftwareCategories.Apply(doc, aiCatalog is null ? null : Zentriq.Inventory.Ai.AiDetector.SoftwareNames(doc, aiCatalog));
        await ReplaceSoftwareAsync(conn, tx, assetId.Value, doc, ct);
        if (aiCatalog is not null)
        {
            await tx.SaveAsync("ai", ct);
            try
            {
                await AiStore.SavePackagesAsync(conn, tx, assetId.Value, doc, ct);
                await AiStore.SaveInventoryAsync(conn, tx, assetId.Value, doc, aiCatalog, ct);
            }
            catch (PostgresException) { await tx.RollbackAsync("ai", ct); }
        }
        doc.Packages = null;
        // Host names from the DNS cache: only known web applications are kept (Web Apps & Accounts); never stored as such.
        var webHosts = doc.WebHosts;
        doc.WebHosts = null;
        if (webHosts is { Count: > 0 })
        {
            await tx.SaveAsync("webapps", ct);
            try { await Zentriq.Infrastructure.WebApps.WebAppUsage.RecordAsync(conn, tx, assetId.Value, webHosts, doc.Users.LoggedOn, ct); }
            catch (PostgresException) { await tx.RollbackAsync("webapps", ct); }
        }
        // Software metering and Device Experience (agents from build 120): own tables, never part of the stored document.
        if (doc.Usage is not null || doc.Experience is not null)
        {
            await tx.SaveAsync("experience", ct);
            try { await Zentriq.Infrastructure.Experience.ExperienceStore.RecordAsync(conn, tx, assetId.Value, doc, ct); }
            catch (PostgresException) { await tx.RollbackAsync("experience", ct); }
            doc.Usage = null;
            doc.Experience = null;
        }
        // Product keys (collectors from build 130): encrypted in their own table, never part of the stored document.
        var productKeys = doc.ProductKeys;
        doc.ProductKeys = null;
        if (productKeys is not null && protector is not null)
        {
            await tx.SaveAsync("productkeys", ct);
            try { await Zentriq.Infrastructure.Licenses.ProductKeyStore.RecordAsync(conn, tx, assetId.Value, productKeys, protector, ct); }
            catch (Exception ex) when (ex is PostgresException or InvalidOperationException or System.Security.Cryptography.CryptographicException) { await tx.RollbackAsync("productkeys", ct); }
        }
        // Signed-in accounts found by the detection rules (agents from build 147): own table, never part of the stored document.
        var accounts = doc.Accounts;
        var detectionRevision = doc.DetectionRevision;
        doc.Accounts = null;
        doc.DetectionRevision = null;
        if (accounts is not null)
        {
            await tx.SaveAsync("accounts", ct);
            try { await Zentriq.Infrastructure.Licenses.DetectionStore.RecordAsync(conn, tx, assetId.Value, accounts, detectionRevision, ct); }
            catch (PostgresException) { await tx.RollbackAsync("accounts", ct); }
        }
        await UpsertDocumentAsync(conn, tx, assetId.Value, doc, ct);
        // Addresses of the device's adapters (build 173): scans match devices by this table, not by reading documents.
        await tx.SaveAsync("addresses", ct);
        try { await SyncAddressesAsync(conn, tx, assetId.Value, doc, ct); }
        catch (PostgresException) { await tx.RollbackAsync("addresses", ct); }
        await AddIdentifiersAsync(conn, tx, assetId.Value, doc, hints, decision, ct);
        await tx.SaveAsync("identity", ct);
        try
        {
            var addrs = doc.Network.SelectMany(n => n.Ipv4.Select(t => (Text: t.Split('/')[0].Trim(), n.Mac, n.Name)))
                .Select(x => IPAddress.TryParse(x.Text, out var ip) && !x.Text.StartsWith("127.") && !x.Text.StartsWith("169.254.") ? (Ip: ip, x.Mac, Interface: x.Name) : default)
                .Where(x => x.Ip is not null).Select(x => (x.Ip!, x.Mac, x.Interface)).ToList();
            if (hints.Ip is { } seen && addrs.All(x => !x.Item1.Equals(seen))) addrs.Add((seen, null, null));
            await using (var np = new NpgsqlCommand("SELECT primary_ip FROM zentriq.assets WHERE id = @id", conn, tx))
            {
                np.Parameters.AddWithValue("id", assetId.Value);
                var newIp = await np.ExecuteScalarAsync(ct) as IPAddress;
                await Zentriq.Infrastructure.Identity.AssetIdentityStore.ObserveAddressesAsync(conn, tx, assetId.Value, previousIp, newIp, addrs, doc.Source, ct);
            }
            await Zentriq.Infrastructure.Identity.AssetIdentityStore.RecordAsync(conn, tx, assetId.Value, decision, evidence, doc.Source, created, ct);
        }
        catch (PostgresException) { await tx.RollbackAsync("identity", ct); }
        // Manufacturer / model / serial entered by hand earlier for this machine (agent or OS reinstalled, device re-created).
        await HardwareProfiles.RestoreAsync(conn, tx, assetId.Value, doc, ct);
        // A retired / disposed device in use again (Asset Lifecycle alert).
        if (created) await Zentriq.Infrastructure.Lifecycle.LifecycleStore.RecordRetiredSeenAsync(conn, tx, assetId.Value, LifecycleIds(doc), ct);
        // Virtual machines of a hypervisor host, and the host's VM row of this machine if it is a guest (build 175).
        await tx.SaveAsync("vms", ct);
        try
        {
            await VirtualMachineStore.SaveAsync(conn, tx, assetId.Value, doc, ct);
            if (doc.Hardware.IsVirtual == true && doc.Device.SmbiosUuid is { } guestUuid) await VirtualMachineStore.LinkAsync(conn, tx, null, guestUuid, ct);
        }
        catch (PostgresException) { await tx.RollbackAsync("vms", ct); }
        if (doc.NetworkDevice is { } net)
        {
            await NetworkStore.SaveAsync(conn, tx, assetId.Value, net, ct);
            await NetworkStore.RefreshAsync(conn, tx, ct, assetId.Value);
        }
        await RecordChangesAsync(conn, tx, assetId.Value, InventoryChanges.Compare(prevDoc, prevSoftware, doc), doc.Source, ct);
        await tx.CommitAsync(ct);
        return new(assetId, created, null);
    }

    /// <summary>Brings a retired asset back (or leaves it retired shortly after its retirement). False when the licence has no room.</summary>
    public static async Task<(bool Ok, string? Note)> ReactivateAsync(LicensingService licensing, NpgsqlConnection conn, NpgsqlTransaction tx, Guid assetId, string source,
        IReadOnlyList<string> reasons, LicenseStatus license, CancellationToken ct)
    {
        if (await Zentriq.Infrastructure.Lifecycle.LifecycleStore.SeenAgainAsync(conn, tx, assetId, source, reasons, ct) != Zentriq.Infrastructure.Lifecycle.LifecycleStore.Return.Reactivated) return (true, null);
        await using var cat = new NpgsqlCommand("SELECT category FROM zentriq.assets WHERE id = @id", conn, tx);
        cat.Parameters.AddWithValue("id", assetId);
        var category = (string)(await cat.ExecuteScalarAsync(ct))!;
        // Counted already: the asset is active in this transaction.
        try { await licensing.EnsureCapacityAsync(conn, tx, Workloads.FromAssetCategory(category), 0, license, ct); }
        catch (WorkloadLimitExceededException ex) { return (false, "Retired asset not reactivated: " + ex.Message); }
        return (true, null);
    }

    private static List<(string Kind, string Value)> LifecycleIds(InventoryDocument doc)
    {
        var ids = new List<(string Kind, string Value)>();
        if (doc.Device.SmbiosUuid is { } uuid) ids.Add(("smbios_uuid", uuid));
        if (HardwareProfiles.Clean(doc.Device.SerialNumber) is { } serial && serial.Length >= 4) ids.Add(("serial", Key(doc.Device.Manufacturer, serial)));
        foreach (var mac in doc.Network.Select(n => n.Mac).Where(m => m is not null).Distinct()) ids.Add(("mac", mac!));
        return ids;
    }

    private static async Task<(InventoryDocument? Doc, List<InstalledSoftware>? Software)> PreviousAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        InventoryDocument? doc = null;
        await using (var cmd = new NpgsqlCommand("SELECT document::text FROM zentriq.asset_inventory_documents WHERE asset_id = @id", conn, tx))
        {
            cmd.Parameters.AddWithValue("id", id);
            if (await cmd.ExecuteScalarAsync(ct) is string json)
                try { doc = JsonSerializer.Deserialize<InventoryDocument>(json, Json); } catch (JsonException) { doc = null; }
        }
        if (doc is null) return (null, null);
        var sw = new List<InstalledSoftware>();
        await using (var cmd = new NpgsqlCommand("SELECT name, version, publisher FROM zentriq.software_inventory WHERE asset_id = @id", conn, tx))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) sw.Add(new InstalledSoftware(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2)));
        }
        return (doc, sw);
    }

    private static async Task RecordChangesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, List<InventoryChange> changes, string source, CancellationToken ct)
    {
        if (changes.Count == 0) return;
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO zentriq.asset_changes (asset_id, kind, change, component, item, old_value, new_value, source)
            SELECT @id, k, c, comp, i, o, n, @s FROM unnest(@k, @c, @comp, @i, @o, @n) AS t(k, c, comp, i, o, n)
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("s", source);
        cmd.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = changes.Select(c => c.Kind).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = changes.Select(c => c.Change).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("comp", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = changes.Select(c => c.Component).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("i", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = changes.Select(c => Trunc(c.Item, 400)!).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("o", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = changes.Select(c => Trunc(c.OldValue, 400)).ToArray() });
        cmd.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = changes.Select(c => Trunc(c.NewValue, 400)).ToArray() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Removes the host's hardware UUID and serial from the inventory of a container.</summary>
    public static bool WithoutHostIdentity(InventoryDocument doc)
    {
        if (!Zentriq.Infrastructure.Identity.AssetIdentity.IsContainer(doc.Hardware.VirtualPlatform)) return false;
        doc.Device.SmbiosUuid = null;
        doc.Device.SerialNumber = null;
        return true;
    }

    /// <summary>What this inventory says about the device's identity.</summary>
    public static Zentriq.Infrastructure.Identity.IdentityEvidence Evidence(InventoryDocument doc, MatchHints hints) => new()
    {
        AgentId = hints.AgentId,
        SmbiosUuid = doc.Device.SmbiosUuid,
        Serial = HardwareProfiles.Clean(doc.Device.SerialNumber),
        Manufacturer = doc.Device.Manufacturer,
        Model = doc.Device.Model,
        Macs = doc.Network.Select(n => n.Mac).OfType<string>().Distinct().ToList(),
        Hostname = doc.Device.Hostname,
        Fqdn = doc.Device.Fqdn,
        Ip = hints.Ip,
        Inventoried = true,
    };

    private static async Task<Zentriq.Infrastructure.Identity.IdentityDecision> MatchAsync(NpgsqlConnection conn, NpgsqlTransaction tx, InventoryDocument doc, MatchHints hints,
        Zentriq.Infrastructure.Identity.IdentityEvidence evidence, CancellationToken ct)
    {
        var decision = await Zentriq.Infrastructure.Identity.AssetIdentityStore.ResolveAsync(conn, tx, evidence, hints.PreferredAssetId, ct);
        if (decision.AssetId is not null || decision.Outcome == "ambiguous") return decision;
        // An item added to stock / on order before Zentriq saw it (Asset Lifecycle), recognised by its serial number.
        if (await Zentriq.Infrastructure.Lifecycle.LifecycleStore.MatchStockAsync(conn, tx, HardwareProfiles.Clean(doc.Device.SerialNumber), ct) is Guid stock)
            return decision with { Outcome = "matched", AssetId = stock, Confidence = Zentriq.Infrastructure.Identity.AssetIdentity.SerialWeight, Reasons = ["serial number of an item in stock (Asset Lifecycle)"] };
        return decision;
    }


    private static async Task UpdateAssetAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, InventoryDocument doc, MatchHints hints, CancellationToken ct)
    {
        var ip = hints.Ip ?? doc.Network.SelectMany(n => n.Ipv4).Select(s => IPAddress.TryParse(s, out var a) ? a : null).FirstOrDefault(a => a is not null && !IPAddress.IsLoopback(a));
        var mac = doc.Network.Select(n => n.Mac).FirstOrDefault(m => m is not null);
        // Category from authoritative inventory replaces the port-based guess, but never an administrator's manual choice.
        await using var cmd = new NpgsqlCommand("""
            UPDATE zentriq.assets SET
                hostname = COALESCE(@h, hostname), fqdn = COALESCE(@f, fqdn), primary_ip = COALESCE(@ip, primary_ip),
                mac_address = COALESCE(@mac::macaddr, mac_address), serial_number = COALESCE(@sn, serial_number),
                os_family = COALESCE(@of, os_family), os_name = COALESCE(@on, os_name),
                category = CASE WHEN source <> 'manual' AND NOT device_type_manual AND @c::text IS NOT NULL THEN @c ELSE category END,
                device_type = CASE WHEN device_type_manual THEN device_type ELSE COALESCE(@dt, device_type) END,
                manufacturer = COALESCE(@mf, manufacturer), model = COALESCE(@md, model),
                identified_by = COALESCE(@ib::jsonb, identified_by),
                inventory_status = 'success', inventory_source = @src, last_inventory_at = now(), last_seen_at = now(),
                updated_at = now(), row_version = row_version + 1
             WHERE id = @id
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.Add(Text("h", doc.Device.Hostname));
        cmd.Parameters.Add(Text("f", doc.Device.Fqdn));
        cmd.Parameters.Add(new NpgsqlParameter("ip", NpgsqlDbType.Inet) { Value = (object?)ip ?? DBNull.Value });
        cmd.Parameters.Add(Text("mac", mac));
        cmd.Parameters.Add(Text("sn", HardwareProfiles.Clean(doc.Device.SerialNumber)));
        cmd.Parameters.Add(Text("of", doc.Os.Family is "windows" or "linux" or "macos" or "network" or "other" ? doc.Os.Family : null));
        cmd.Parameters.Add(Text("on", Trunc(doc.Os.Name, 200)));
        cmd.Parameters.Add(Text("c", doc.Device.Category is null ? null : NormalizeCategory(doc.Device.Category)));
        cmd.Parameters.AddWithValue("src", doc.Source);
        cmd.Parameters.Add(Text("dt", DeviceTypeOf(doc)));
        cmd.Parameters.Add(Text("mf", HardwareProfiles.Clean(doc.Device.Manufacturer)));
        cmd.Parameters.Add(Text("md", HardwareProfiles.Clean(doc.Device.Model)));
        cmd.Parameters.Add(Text("ib", doc.Device.IdentifiedBy is { Count: > 0 } ib ? JsonSerializer.Serialize(ib) : null));
        // A renamed computer: the new name replaces the old one everywhere (devices, agents); the change history keeps both.
        string? oldName = null;
        if (doc.Device.Hostname is { Length: > 0 })
        {
            await using var q = new NpgsqlCommand("SELECT hostname FROM zentriq.assets WHERE id = @id", conn, tx);
            q.Parameters.AddWithValue("id", id);
            oldName = await q.ExecuteScalarAsync(ct) as string;
        }
        await cmd.ExecuteNonQueryAsync(ct);
        if (oldName is { Length: > 0 } && doc.Device.Hostname is { Length: > 0 } newName && !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
        {
            await using var ch = new NpgsqlCommand("""
                INSERT INTO zentriq.asset_changes (asset_id, kind, change, component, item, old_value, new_value, source)
                VALUES (@a, 'hardware', 'changed', 'Computer name', 'Computer name', @o, @n, @s);
                UPDATE zentriq.agent_registrations SET hostname = @n WHERE asset_id = @a AND status = 'active';
                """, conn, tx);
            ch.Parameters.AddWithValue("a", id);
            ch.Parameters.AddWithValue("o", oldName);
            ch.Parameters.AddWithValue("n", newName);
            ch.Parameters.AddWithValue("s", doc.Source);
            await ch.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>The device type an inventory shows: its chassis (laptop, virtual, switch, printer…), else from the category.</summary>
    public static string? DeviceTypeOf(InventoryDocument doc)
    {
        if (doc.Hardware.IsVirtual == true) return "virtual";
        if (DeviceTypes.IsKnown(doc.Device.Chassis)) return doc.Device.Chassis;
        return doc.Device.Category switch
        {
            "server" => "server",
            "endpoint" => "desktop",
            "printer" => "printer",
            "network_device" => "network",
            "virtual_host" => "hypervisor",
            _ => null,
        };
    }

    private static async Task UpsertHardwareAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, InventoryDocument doc, CancellationToken ct)
    {
        var h = doc.Hardware;
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO zentriq.hardware_inventory (asset_id, vendor, model, cpu, cpu_cores, cpu_threads, ram_gb, firmware, disks, serial_number, smbios_uuid, chassis, source, collected_at)
            VALUES (@id, @v, @m, @cpu, @cores, @thr, @ram, @fw, @disks, @sn, @uuid, @ch, @src, now())
            ON CONFLICT (asset_id) DO UPDATE SET vendor = EXCLUDED.vendor, model = EXCLUDED.model, cpu = EXCLUDED.cpu, cpu_cores = EXCLUDED.cpu_cores,
                cpu_threads = EXCLUDED.cpu_threads, ram_gb = EXCLUDED.ram_gb, firmware = EXCLUDED.firmware, disks = EXCLUDED.disks,
                serial_number = EXCLUDED.serial_number, smbios_uuid = EXCLUDED.smbios_uuid, chassis = EXCLUDED.chassis, source = EXCLUDED.source, collected_at = now()
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.Add(Text("v", HardwareProfiles.Clean(doc.Device.Manufacturer)));
        cmd.Parameters.Add(Text("m", HardwareProfiles.Clean(doc.Device.Model)));
        cmd.Parameters.Add(Text("cpu", Trunc(h.CpuName, 200)));
        cmd.Parameters.Add(new NpgsqlParameter("cores", NpgsqlDbType.Integer) { Value = (object?)h.CpuCores ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("thr", NpgsqlDbType.Integer) { Value = (object?)h.CpuThreads ?? DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("ram", NpgsqlDbType.Numeric) { Value = h.MemoryBytes is { } b ? (object)Math.Round(b / 1073741824m, 2) : DBNull.Value });
        cmd.Parameters.Add(new NpgsqlParameter("fw", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(new { h.BiosVendor, h.BiosVersion, h.BiosDate, h.TpmPresent, h.TpmVersion, h.IsVirtual }, Json) });
        cmd.Parameters.Add(new NpgsqlParameter("disks", NpgsqlDbType.Jsonb) { Value = JsonSerializer.Serialize(new { h.Disks, h.Volumes }, Json) });
        cmd.Parameters.Add(Text("sn", HardwareProfiles.Clean(doc.Device.SerialNumber)));
        cmd.Parameters.Add(Text("uuid", doc.Device.SmbiosUuid));
        cmd.Parameters.Add(Text("ch", doc.Device.Chassis));
        cmd.Parameters.AddWithValue("src", doc.Source);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ReplaceSoftwareAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, InventoryDocument doc, CancellationToken ct)
    {
        await using (var del = new NpgsqlCommand("DELETE FROM zentriq.software_inventory WHERE asset_id = @id", conn, tx))
        {
            del.Parameters.AddWithValue("id", id);
            await del.ExecuteNonQueryAsync(ct);
        }
        var items = doc.Software.Where(s => !string.IsNullOrWhiteSpace(s.Name)).Take(10_000).ToList();
        if (items.Count == 0) return;
        await using var ins = new NpgsqlCommand("""
            INSERT INTO zentriq.software_inventory (asset_id, name, publisher, version, installed_on, architecture, source, install_location, category, registry_key, user_sid, collected_at)
            SELECT @id, n, p, v, d, a, s, l, c, k, u, now() FROM unnest(@n, @p, @v, @d, @a, @s, @l, @c, @k, @u) AS t(n, p, v, d, a, s, l, c, k, u)
            """, conn, tx);
        ins.Parameters.AddWithValue("id", id);
        ins.Parameters.Add(new NpgsqlParameter("n", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => Trunc(i.Name, 300)!).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("p", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => Trunc(i.Publisher, 200)).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("v", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => Trunc(i.Version, 100)).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Array | NpgsqlDbType.Date) { Value = items.Select(i => i.InstallDate is { } d ? DateOnly.FromDateTime(d.UtcDateTime) : (DateOnly?)null).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("a", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => i.Architecture).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => i.Source ?? doc.Source).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("l", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => Trunc(i.InstallLocation, 400)).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("c", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => i.Category).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => Trunc(i.Key, 200)).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("u", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = items.Select(i => i.UserSid).ToArray() });
        await ins.ExecuteNonQueryAsync(ct);
    }

    private static async Task UpsertDocumentAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, InventoryDocument doc, CancellationToken ct)
    {
        // Software is stored in its own table; keep the document compact.
        var copy = JsonSerializer.SerializeToNode(doc, Json)!.AsObject();
        copy.Remove("software");
        // The MAC address and ARP tables of network devices are stored in their own tables (they can be large).
        if (copy["networkDevice"] is System.Text.Json.Nodes.JsonObject net) { net.Remove("macTable"); net.Remove("arp"); }
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO zentriq.asset_inventory_documents (asset_id, source, collected_at, document) VALUES (@id, @s, @t, @d)
            ON CONFLICT (asset_id) DO UPDATE SET source = EXCLUDED.source, collected_at = EXCLUDED.collected_at, document = EXCLUDED.document
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("s", doc.Source);
        cmd.Parameters.AddWithValue("t", doc.CollectedAt.ToUniversalTime());
        cmd.Parameters.Add(new NpgsqlParameter("d", NpgsqlDbType.Jsonb) { Value = copy.ToJsonString() });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Replaces the device's inventory-sourced rows of asset_addresses with the IPv4 addresses of its adapters.</summary>
    private static async Task SyncAddressesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, InventoryDocument doc, CancellationToken ct)
    {
        var rows = new List<(IPAddress Ip, string? Mac, string? Name)>();
        foreach (var n in doc.Network)
            foreach (var text in n.Ipv4)
            {
                var raw = text.Split('/')[0].Trim();
                if (!IPAddress.TryParse(raw, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) continue;
                if (raw.StartsWith("127.") || raw.StartsWith("169.254.") || raw == "0.0.0.0" || rows.Any(r => r.Ip.Equals(ip))) continue;
                rows.Add((ip, NormalizeMac(n.Mac), Trunc(n.Name, 200)));
            }
        await using (var del = new NpgsqlCommand("DELETE FROM zentriq.asset_addresses WHERE asset_id = @id AND source = 'inventory' AND NOT (ip = ANY(@ips))", conn, tx))
        {
            del.Parameters.AddWithValue("id", id);
            del.Parameters.Add(new NpgsqlParameter("ips", NpgsqlDbType.Array | NpgsqlDbType.Inet) { Value = rows.Select(r => r.Ip).ToArray() });
            await del.ExecuteNonQueryAsync(ct);
        }
        if (rows.Count == 0) return;
        await using var ins = new NpgsqlCommand("""
            INSERT INTO zentriq.asset_addresses (asset_id, ip, mac_address, interface, source)
            SELECT @id, i, m::macaddr, n, 'inventory' FROM unnest(@ips, @macs, @names) AS t(i, m, n)
            ON CONFLICT (asset_id, ip, source) DO UPDATE SET last_seen_at = now(), mac_address = EXCLUDED.mac_address, interface = EXCLUDED.interface
            """, conn, tx);
        ins.Parameters.AddWithValue("id", id);
        ins.Parameters.Add(new NpgsqlParameter("ips", NpgsqlDbType.Array | NpgsqlDbType.Inet) { Value = rows.Select(r => r.Ip).Take(256).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("macs", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = rows.Select(r => r.Mac).Take(256).ToArray() });
        ins.Parameters.Add(new NpgsqlParameter("names", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = rows.Select(r => r.Name).Take(256).ToArray() });
        await ins.ExecuteNonQueryAsync(ct);
    }

    /// <summary>"aa-bb-cc-dd-ee-ff" or "aa:bb:…" → "AA:BB:CC:DD:EE:FF"; null for anything else.</summary>
    internal static string? NormalizeMac(string? mac)
    {
        if (string.IsNullOrWhiteSpace(mac)) return null;
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12 || hex.All(c => c == '0')) return null;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2).ToUpperInvariant()));
    }

    private static async Task AddIdentifiersAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id, InventoryDocument doc, MatchHints hints,
        Zentriq.Infrastructure.Identity.IdentityDecision decision, CancellationToken ct)
    {
        var ids = new List<(string, string)>();
        if (hints.AgentId is { } a) ids.Add(("agent_id", a.ToString("D")));
        if (doc.Device.SmbiosUuid is { } u) ids.Add(("smbios_uuid", u));
        if (HardwareProfiles.Clean(doc.Device.SerialNumber) is { } s && s.Length >= 4) ids.Add(("serial", Key(doc.Device.Manufacturer, s)));
        foreach (var m in doc.Network.Select(n => n.Mac).Where(m => m is not null).Distinct().Take(16)) ids.Add(("mac", m!));
        if (doc.Device.Fqdn is { } f) ids.Add(("hostname_fqdn", f.ToLowerInvariant()));
        // Build 181: identities carry when they were last seen; an adapter moved to this device follows it.
        var strong = decision.Considered.Any(m => m.AssetId == id && m.Strong);
        await Zentriq.Infrastructure.Identity.AssetIdentityStore.ObserveIdentifiersAsync(conn, tx, id, ids, strong, doc.Source, ct);
    }

    /// <summary>Serial numbers are only unique per manufacturer.</summary>
    private static string Key(string? manufacturer, string serial) => $"{(manufacturer ?? "").Trim().ToLowerInvariant()}|{serial.Trim().ToUpperInvariant()}";

    private static readonly System.Text.RegularExpressions.Regex EscapedNul = new(@"(?<!\\)((?:\\\\)*)\\u0000", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// PostgreSQL text and jsonb cannot hold U+0000, but Windows registry values sometimes end with one (for example the
    /// uninstall entry of some installers). Removes it from every string of the document.
    /// </summary>
    public static InventoryDocument WithoutNulChars(InventoryDocument doc)
    {
        var json = JsonSerializer.Serialize(doc, Json);
        if (!json.Contains("\\u0000", StringComparison.Ordinal)) return doc;
        return JsonSerializer.Deserialize<InventoryDocument>(EscapedNul.Replace(json, "$1"), Json)!;
    }

    public static string NormalizeCategory(string? c) => c is "endpoint" or "server" or "network_device" or "printer" or "iot" or "virtual_host" or "other" ? c : "other";
    private static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
    private static NpgsqlParameter Text(string name, string? value) => new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };
}
