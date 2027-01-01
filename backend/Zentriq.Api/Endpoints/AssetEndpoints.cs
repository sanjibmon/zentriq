using Zentriq.Infrastructure.SecurityPack;
using Zentriq.Infrastructure.Security;
using Zentriq.Infrastructure.Inventory;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;
using Zentriq.Infrastructure.Data;
using Zentriq.Infrastructure.Licensing;

namespace Zentriq.Api.Endpoints;

public static class AssetEndpoints
{
    public sealed record AssetDto(Guid Id, string? Hostname, string? Fqdn, string? Ip, string? SerialNumber, string Category,
        string Workload, string? OsFamily, string? OsName, string Status, string Criticality, string? OwnerName, string Source,
        string InventoryStatus, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, DateTimeOffset? LastInventoryAt, int RowVersion,
        IReadOnlyList<string>? Ipv4 = null, IReadOnlyList<string>? Ipv6 = null, string? LoggedOnUser = null, string? Chassis = null,
        bool? IsVirtual = null, Guid? AgentId = null, string? AgentHealth = null, string? InventorySource = null,
        DateTimeOffset? AgentLastCheckinAt = null, DateTimeOffset? LastContactAt = null, int? OfflineDays = null, bool? Online = null, int? AgentCheckinMinutes = null,
        Guid? DepartmentId = null, string? Department = null, string? DeviceType = null, bool DeviceTypeManual = false,
        string? Manufacturer = null, string? Model = null, IReadOnlyList<string>? IdentifiedBy = null,
        Guid? LocationId = null, string? Location = null,
        string? ManualManufacturer = null, string? ManualModel = null, string? ManualSerial = null, IReadOnlyList<string>? EnteredManually = null,
        string? AgentVersion = null, DateTimeOffset? AgentEnrolledAt = null);
    public sealed record HardwareIdentityBody(string? Manufacturer, string? Model, string? SerialNumber);

    public sealed record AssetBody(string? Hostname, string? Ip, string? SerialNumber, string? Category, string? OsFamily,
        string? OsName, string? Criticality, string? OwnerName, int? RowVersion, string? DeviceType = null, string? MacAddress = null,
        string? Manufacturer = null, string? Model = null, Guid? DepartmentId = null, Guid? LocationId = null);
    public sealed record DeviceTypeBody(string? DeviceType);
    public sealed record IdsBody(Guid[]? Ids);
    public sealed record MergeDuplicatesBody(Guid[]? KeepIds);
    public sealed record DuplicateSettingsBody(bool Auto);

    private static readonly string[] Criticalities = ["Critical", "High", "Medium", "Low"];
    private static readonly string[] OsFamilies = ["windows", "linux", "macos", "network", "other"];

    /// <summary>
    /// Manufacturer, model and serial number as shown: the detected value (firmware placeholders ignored), else what was
    /// entered by hand (see HardwareProfiles). EnteredManually names the fields that come from the manual values.
    /// </summary>
    private static (string? Mf, string? Md, string? Sn, List<string> Manual) Hardware(Asset a)
    {
        var mf = HardwareProfiles.Clean(a.Manufacturer); var md = HardwareProfiles.Clean(a.Model); var sn = HardwareProfiles.Clean(a.SerialNumber);
        var manual = new List<string>();
        if (mf is null && a.ManualManufacturer is { } m1) { mf = m1; manual.Add("manufacturer"); }
        if (md is null && a.ManualModel is { } m2) { md = m2; manual.Add("model"); }
        if (sn is null && a.ManualSerial is { } m3) { sn = m3; manual.Add("serialNumber"); }
        return (mf, md, sn, manual);
    }

    public static AssetDto ToDto(Asset a) => DtoOf(a, Hardware(a));
    private static AssetDto DtoOf(Asset a, (string? Mf, string? Md, string? Sn, List<string> Manual) hw) => new(a.Id, a.Hostname, a.Fqdn, Display(a.PrimaryIp), hw.Sn, a.Category,
        Workloads.FromAssetCategory(a.Category), a.OsFamily, a.OsName, a.Status, a.Criticality, a.OwnerName, a.Source,
        a.InventoryStatus, a.FirstSeenAt, a.LastSeenAt, a.LastInventoryAt, a.RowVersion, DepartmentId: a.DepartmentId, LocationId: a.LocationId,
        DeviceType: a.DeviceType, DeviceTypeManual: a.DeviceTypeManual, Manufacturer: hw.Mf, Model: hw.Md,
        ManualManufacturer: a.ManualManufacturer, ManualModel: a.ManualModel, ManualSerial: a.ManualSerial, EnteredManually: hw.Manual,
        IdentifiedBy: a.IdentifiedBy is { } ib ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(ib) : null);

    public static void MapAssetEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/assets").WithTags("Assets").RequireModule(Modules.Inventory);

        g.MapGet("", async (ZentriqDbContext db, NpgsqlDataSource ds, string? q, string? category, string? deviceType, string? department, string? location, string? status, string? agent, string? inventory, string? facet, string? value, bool? rest, int? offlineDays,
            string? securityProblem, string? usbPolicy, DeviceQuery device, RequestContext rc, string? sort, string? dir, int? page, int? pageSize, CancellationToken ct) =>
        {
            var (p, ps) = Paging.Normalize(page, pageSize);
            var query = db.Assets.AsNoTracking().AsQueryable();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim().ToLower();
                // IP addresses and logged-on users live outside the EF model.
                var like = "%" + term + "%";
                var extraIds = await db.Database.SqlQuery<Guid>($$"""
                    SELECT a.id AS "Value" FROM zentriq.assets a LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = a.id
                     WHERE host(a.primary_ip) LIKE {{like}} OR lower(d.document #>> '{users,loggedOn}') LIKE {{like}} OR lower((d.document -> 'network')::text) LIKE {{like}}
                     LIMIT 5000
                    """).ToListAsync(ct);
                query = query.Where(a => (a.Hostname != null && a.Hostname.ToLower().Contains(term)) ||
                                         (a.SerialNumber != null && a.SerialNumber.ToLower().Contains(term)) ||
                                         (a.ManualSerial != null && a.ManualSerial.ToLower().Contains(term)) ||
                                         (a.ManualManufacturer != null && a.ManualManufacturer.ToLower().Contains(term)) ||
                                         (a.ManualModel != null && a.ManualModel.ToLower().Contains(term)) ||
                                         (a.Manufacturer != null && a.Manufacturer.ToLower().Contains(term)) ||
                                         (a.Model != null && a.Model.ToLower().Contains(term)) ||
                                         (a.OsName != null && a.OsName.ToLower().Contains(term)) ||
                                         (a.OwnerName != null && a.OwnerName.ToLower().Contains(term)) ||
                                         extraIds.Contains(a.Id));
            }
            if (agent is "with" or "without")
            {
                var withAgent = await db.Database.SqlQuery<Guid>($"SELECT DISTINCT asset_id AS \"Value\" FROM zentriq.agent_registrations WHERE status = 'active' AND asset_id IS NOT NULL").ToListAsync(ct);
                query = agent == "with" ? query.Where(a => withAgent.Contains(a.Id)) : query.Where(a => !withAgent.Contains(a.Id));
            }
            if (!string.IsNullOrEmpty(facet) && AssetFacets.Expr.TryGetValue(facet, out var fexpr) && value is not null)
            {
                // Same expression as the dashboard chart that was clicked. "Other" is the sum of the values after the largest ones
                // (rest=true), or a value that is really called so (rest=false). Links without rest mean both, as before.
                var top = AssetFacets.Top.GetValueOrDefault(facet);
                var sql = value == "Other" && top > 0 && rest != false
                    ? $"SELECT a.id {AssetFacets.From} WHERE a.status = 'active' AND {fexpr} IS NOT NULL AND ({(rest is null ? $"{fexpr} = @v OR " : "")}{fexpr} NOT IN (SELECT k FROM (SELECT {fexpr} AS k, count(*) AS n {AssetFacets.From} WHERE a.status = 'active' AND {fexpr} IS NOT NULL GROUP BY 1 ORDER BY 2 DESC, 1 LIMIT {top}) t))"
                    : $"SELECT a.id {AssetFacets.From} WHERE {fexpr} = @v";
                // The largest values are those among the filtered devices, as in the chart.
                var facetIds = await IdsAsync(ds, sql, ct, device, new NpgsqlParameter("v", value));
                query = query.Where(a => facetIds.Contains(a.Id));
            }
            if (device.Filter.Active)
            {
                var filtered = await IdsAsync(ds, "SELECT a.id FROM zentriq.assets a", ct, device);
                query = query.Where(a => filtered.Contains(a.Id));
            }
            // Devices with a security problem, and devices by USB policy: the devices behind the dashboard figures (phase 3.1).
            if (!string.IsNullOrEmpty(securityProblem))
            {
                var allowed = await DashboardInsightEndpoints.ReasonsAsync(rc, ct);
                if (securityProblem != "any" && SecurityProblems.Find(securityProblem) is null) return Validation.Problem("securityProblem", "Unknown security problem.");
                var reasons = allowed.Where(r => securityProblem == "any" || r.Key == securityProblem).ToList();
                if (reasons.Count == 0) return Results.Problem(statusCode: 403, title: "Your role or license does not include this security area.");
                var ids = await IdsAsync(ds, SecurityProblems.DevicesSql(reasons), ct, device);
                query = query.Where(a => ids.Contains(a.Id));
            }
            if (!string.IsNullOrEmpty(usbPolicy))
            {
                if (!UsbCoverage.States.Contains(usbPolicy)) return Validation.Problem("usbPolicy", "Unknown USB policy state.");
                if (!rc.Has(Permissions.DeviceControlView) || !(await rc.LicenseAsync(ct)).ModuleEnabled(Modules.SecurityPack))
                    return Results.Problem(statusCode: 403, title: "Your role or license does not include USB device control.");
                var ids = await IdsAsync(ds, UsbCoverage.DevicesSql, ct, device, new NpgsqlParameter("state", usbPolicy));
                query = query.Where(a => ids.Contains(a.Id));
            }
            if (offlineDays is > 0)
            {
                var offIds = await IdsAsync(ds, $"SELECT a.id {AssetFacets.From} WHERE {AssetFacets.OfflineDays} >= @d", ct, null, new NpgsqlParameter("d", offlineDays.Value));
                query = query.Where(a => offIds.Contains(a.Id));
            }
            if (inventory is "success" or "not_collected" or "failed" or "unavailable") query = query.Where(a => a.InventoryStatus == inventory);
            if (inventory == "missing") query = query.Where(a => a.InventoryStatus != "success");
            if (!string.IsNullOrEmpty(category)) query = query.Where(a => a.Category == category);
            if (!string.IsNullOrEmpty(deviceType)) query = deviceType == "unknown" ? query.Where(a => a.DeviceType == null) : query.Where(a => a.DeviceType == deviceType);
            if (department == "none") query = query.Where(a => a.DepartmentId == null);
            else if (Guid.TryParse(department, out var depId)) query = query.Where(a => a.DepartmentId == depId);
            if (location == "none") query = query.Where(a => a.LocationId == null);
            else if (Guid.TryParse(location, out var locId)) query = query.Where(a => a.LocationId == locId);
            query = string.IsNullOrEmpty(status) ? query.Where(a => a.Status == "active") : status == "all" ? query : query.Where(a => a.Status == status);
            var desc = dir == "desc";
            query = sort switch
            {
                "lastSeenAt" => desc ? query.OrderByDescending(a => a.LastSeenAt) : query.OrderBy(a => a.LastSeenAt),
                "category" => desc ? query.OrderByDescending(a => a.Category) : query.OrderBy(a => a.Category),
                "offline" => desc ? query.OrderBy(a => a.LastSeenAt) : query.OrderByDescending(a => a.LastSeenAt),
                "criticality" => desc ? query.OrderByDescending(a => a.Criticality) : query.OrderBy(a => a.Criticality),
                "department" => desc ? query.OrderByDescending(a => a.DepartmentId) : query.OrderBy(a => a.DepartmentId),
                "location" => desc ? query.OrderByDescending(a => a.LocationId) : query.OrderBy(a => a.LocationId),
                _ => desc ? query.OrderByDescending(a => a.Hostname) : query.OrderBy(a => a.Hostname),
            };
            var total = await query.CountAsync(ct);
            var items = await query.Skip((p - 1) * ps).Take(ps).ToListAsync(ct);
            return Results.Ok(new PagedResult<AssetDto>(await EnrichAsync(ds, items.Select(ToDto).ToList(), ct), total, p, ps));
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapGet("/{id:guid}", async (Guid id, ZentriqDbContext db, NpgsqlDataSource ds, CancellationToken ct) =>
            await db.Assets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) is { } a ? Results.Ok((await EnrichAsync(ds, [ToDto(a)], ct))[0]) : Results.NotFound())
            .RequireAuthorization(Permissions.AssetsView);

        g.MapPost("", async (AssetBody body, ZentriqDbContext db, LicensingService licensing, RequestContext rc, CancellationToken ct) =>
        {
            var err = Validate(body, out var ip);
            if (err is not null) return err;
            var now = DateTimeOffset.UtcNow;
            var asset = new Asset
            {
                Id = Guid.NewGuid(), Hostname = body.Hostname?.Trim(), PrimaryIp = ip, SerialNumber = body.SerialNumber?.Trim(),
                Category = CategoryOf(body), OsFamily = body.OsFamily, OsName = body.OsName?.Trim(), Criticality = body.Criticality ?? "Medium",
                OwnerName = body.OwnerName?.Trim(), Source = "manual", FirstSeenAt = now, LastSeenAt = now, CreatedAt = now, UpdatedAt = now,
                DeviceType = body.DeviceType, DeviceTypeManual = body.DeviceType is not null, Manufacturer = Clean(body.Manufacturer), Model = Clean(body.Model),
                DepartmentId = body.DepartmentId, LocationId = body.LocationId,
            };

            // Licensing: count + insert under one transaction and advisory lock (concurrent enrolment safe).
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var status = await rc.LicenseAsync(ct);
            await licensing.EnsureCapacityAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(),
                Workloads.FromAssetCategory(asset.Category), 1, status, ct);
            await InventoryActor.SetAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(), rc.UserName, ct);
            db.Assets.Add(asset);
            await db.SaveChangesAsync(ct);
            if (Mac(body.MacAddress) is { } mac)
            {
                // The adapter also identifies the device when an agent or a credentialed scan reports it later.
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE zentriq.assets SET mac_address = {mac}::macaddr WHERE id = {asset.Id}", ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO zentriq.asset_identifiers (asset_id, kind, value) VALUES ({asset.Id}, 'mac', {mac.ToUpperInvariant()}) ON CONFLICT (kind, value) DO NOTHING", ct);
            }
            await tx.CommitAsync(ct);
            await rc.AuditAsync("asset.create", asset.Hostname ?? asset.PrimaryIp?.ToString(), detail: new { asset.Id, asset.Category });
            return Results.Created($"/api/v1/assets/{asset.Id}", ToDto(asset));
        }).RequireAuthorization(Permissions.AssetsManage);

        g.MapPut("/{id:guid}", async (Guid id, AssetBody body, ZentriqDbContext db, LicensingService licensing, RequestContext rc, CancellationToken ct) =>
        {
            var err = Validate(body, out var ip);
            if (err is not null) return err;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var a = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null) return Results.NotFound();
            if (body.RowVersion is { } rv && rv != a.RowVersion) return Results.Problem(statusCode: 409, title: "The asset was changed by someone else. Reload and try again.");
            var oldWorkload = Workloads.FromAssetCategory(a.Category);
            var newCategory = CategoryOf(body, a.Category);
            var newWorkload = Workloads.FromAssetCategory(newCategory);
            if (a.Status == "active" && oldWorkload != newWorkload)
                await licensing.EnsureCapacityAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(), newWorkload, 1, await rc.LicenseAsync(ct), ct);
            a.Hostname = body.Hostname?.Trim(); a.PrimaryIp = ip; a.SerialNumber = body.SerialNumber?.Trim(); a.Category = newCategory;
            if (body.DeviceType is not null) { a.DeviceType = body.DeviceType; a.DeviceTypeManual = true; }
            if (body.Manufacturer is not null) a.Manufacturer = Clean(body.Manufacturer);
            if (body.Model is not null) a.Model = Clean(body.Model);
            a.OsFamily = body.OsFamily; a.OsName = body.OsName?.Trim(); a.Criticality = body.Criticality ?? a.Criticality; a.OwnerName = body.OwnerName?.Trim();
            a.UpdatedAt = DateTimeOffset.UtcNow; a.RowVersion++;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await rc.AuditAsync("asset.update", a.Hostname, detail: new { a.Id });
            return Results.Ok(ToDto(a));
        }).RequireAuthorization(Permissions.AssetsManage);

        // Manufacturer, model and serial number entered by hand (used where the device does not report them), remembered
        // by the device's fixed identities so they come back after the agent or the OS is reinstalled.
        g.MapPut("/{id:guid}/hardware-identity", async (Guid id, HardwareIdentityBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (body.Manufacturer is { Length: > 200 } || body.Model is { Length: > 200 } || body.SerialNumber is { Length: > 200 })
                return Validation.Problem("manufacturer", "Manufacturer, model and serial number can have at most 200 characters.");
            await using var conn = await ds.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(ct);
            string? host;
            await using (var chk = new NpgsqlCommand("SELECT COALESCE(hostname, host(primary_ip)) FROM zentriq.assets WHERE id = @id FOR UPDATE", conn, tx))
            {
                chk.Parameters.AddWithValue("id", id);
                var v = await chk.ExecuteScalarAsync(ct);
                if (v is null) return Results.NotFound();
                host = v as string;
            }
            var linked = await HardwareProfiles.SaveAsync(conn, tx, id, body.Manufacturer, body.Model, body.SerialNumber, rc.UserName, ct);
            await tx.CommitAsync(ct);
            await rc.AuditAsync("asset.hardware_identity", host, detail: new { id, body.Manufacturer, body.Model, body.SerialNumber, identities = linked });
            var cleared = string.IsNullOrWhiteSpace(body.Manufacturer) && string.IsNullOrWhiteSpace(body.Model) && string.IsNullOrWhiteSpace(body.SerialNumber);
            return Results.Ok(new
            {
                identities = linked,
                message = cleared ? "Manually entered hardware details removed."
                    : linked > 0 ? $"Saved. Linked to {linked} fixed identit{(linked == 1 ? "y" : "ies")} of the device (SMBIOS UUID / network adapters), so the details come back after the agent or Windows is reinstalled."
                    : "Saved on this device. It has no fixed identities yet (no inventory from an agent or scan); they are linked after its first inventory.",
            });
        }).RequireAuthorization(Permissions.AssetsManage);

        g.MapPost("/{id:guid}/retire", async (Guid id, ZentriqDbContext db, RequestContext rc, CancellationToken ct) =>
        {
            var a = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null) return Results.NotFound();
            // Inventory status, lifecycle stage and lifecycle event in one transaction (LifecycleStore.RetireAsync). Retired twice: no change, no event.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            bool changed;
            try
            {
                changed = await Zentriq.Infrastructure.Lifecycle.LifecycleStore.RetireAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(), id,
                    "Retired from the device inventory", rc.UserName, ct);
            }
            catch (Zentriq.Infrastructure.Lifecycle.LifecycleValidationException ex) { return Validation.Problem(ex.Field, ex.Message); }
            await tx.CommitAsync(ct);
            if (changed) await rc.AuditAsync("asset.retire", a.Hostname, detail: new { a.Id });
            await db.Entry(a).ReloadAsync(ct);
            return Results.Ok(ToDto(a));
        }).RequireAuthorization(Permissions.AssetsManage);

        g.MapPost("/{id:guid}/merge-into/{survivorId:guid}", async (Guid id, Guid survivorId, ZentriqDbContext db, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            if (id == survivorId) return Results.Problem(statusCode: 400, title: "An asset cannot be merged into itself.");
            var dup = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
            var survivor = await db.Assets.FirstOrDefaultAsync(x => x.Id == survivorId, ct);
            if (dup is null || survivor is null) return Results.NotFound();
            if (survivor.Status != "active") return Results.Problem(statusCode: 400, title: "The surviving asset must be active.");
            await using (var conn = await ds.OpenConnectionAsync(ct))
                await Zentriq.Infrastructure.Inventory.DuplicateAssets.MergeAsync(conn, survivor.Id, [dup.Id], ct, rc.UserName);
            await db.Entry(survivor).ReloadAsync(ct);
            await rc.AuditAsync("asset.merge", dup.Hostname, detail: new { duplicate = dup.Id, survivor = survivor.Id });
            return Results.Ok(ToDto(survivor));
        }).RequireAuthorization(Permissions.AssetsManage);

        // Device type chosen by an administrator (never overwritten by discovery), or null to go back to automatic detection.
        g.MapPut("/{id:guid}/device-type", async (Guid id, DeviceTypeBody body, ZentriqDbContext db, NpgsqlDataSource ds, LicensingService licensing, RequestContext rc, CancellationToken ct) =>
        {
            if (body.DeviceType is not null && !Zentriq.Inventory.DeviceTypes.IsKnown(body.DeviceType)) return Validation.Problem("deviceType", "Unknown device type.");
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var a = await db.Assets.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (a is null) return Results.NotFound();
            if (body.DeviceType is null)
            {
                a.DeviceTypeManual = false;
                // Back to automatic: the type from the latest inventory, if any (the next scan refines it otherwise).
                await using var cmd = ds.CreateCommand("SELECT document::text FROM zentriq.asset_inventory_documents WHERE asset_id = @id");
                cmd.Parameters.AddWithValue("id", id);
                if (await cmd.ExecuteScalarAsync(ct) is string json && System.Text.Json.JsonSerializer.Deserialize<Zentriq.Inventory.InventoryDocument>(json, Zentriq.Infrastructure.Inventory.InventoryStore.Json) is { } doc)
                    a.DeviceType = Zentriq.Infrastructure.Inventory.InventoryStore.DeviceTypeOf(doc) ?? a.DeviceType;
            }
            else
            {
                var category = Zentriq.Inventory.DeviceTypes.CategoryFor(body.DeviceType) ?? a.Category;
                if (a.Status == "active" && Workloads.FromAssetCategory(category) != Workloads.FromAssetCategory(a.Category))
                    await licensing.EnsureCapacityAsync((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction)tx.GetDbTransaction(), Workloads.FromAssetCategory(category), 1, await rc.LicenseAsync(ct), ct);
                a.DeviceType = body.DeviceType; a.DeviceTypeManual = true; a.Category = category;
                if (category == "network_device") a.OsFamily ??= "network";
            }
            a.UpdatedAt = DateTimeOffset.UtcNow; a.RowVersion++;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            await rc.AuditAsync("asset.device_type", a.Hostname ?? Display(a.PrimaryIp), detail: new { a.Id, body.DeviceType });
            return Results.Ok((await EnrichAsync(ds, [ToDto(a)], ct))[0]);
        }).RequireAuthorization(Permissions.AssetsManage);

        g.MapGet("/device-types", () => Results.Ok(Zentriq.Inventory.DeviceTypes.All.Select(t => new { key = t.Key, label = t.Label, category = t.Category, group = t.Group })))
            .RequireAuthorization(Permissions.AssetsView);

        // Permanent deletion (the device is added again if a scan or an agent reports it later).
        g.MapDelete("/{id:guid}", async (Guid id, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
            await DeleteAsync([id], ds, rc, ct)).RequireAuthorization(Permissions.AssetsManage);
        g.MapPost("/delete", async (IdsBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
            body.Ids is not { Length: > 0 } ids ? Validation.Problem("ids", "Select devices.") : await DeleteAsync(ids.Take(5000).ToArray(), ds, rc, ct))
            .RequireAuthorization(Permissions.AssetsManage);

        // Duplicate devices: groups, merge (newest information kept), automatic clean-up setting.
        g.MapGet("/duplicates", async (NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var groups = await Zentriq.Infrastructure.Inventory.DuplicateAssets.FindAsync(conn, ct);
            return Results.Ok(new { auto = await DuplicatesAutoAsync(ds, ct), devices = groups.Sum(x => x.Merge.Count), groups });
        }).RequireAuthorization(Permissions.AssetsView);

        g.MapPost("/duplicates/merge", async (MergeDuplicatesBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var conn = await ds.OpenConnectionAsync(ct);
            var groups = await Zentriq.Infrastructure.Inventory.DuplicateAssets.FindAsync(conn, ct);
            // One group chosen by the administrator, or all groups whose evidence is conclusive (build 181: groups linked
            // only by a name are merged one by one, after review).
            if (body.KeepIds is { Length: > 0 } keep) groups = groups.Where(x => keep.Contains(x.Keep.Id)).ToList();
            else groups = groups.Where(x => x.Automatic).ToList();
            var merged = 0;
            foreach (var grp in groups)
            {
                merged += await Zentriq.Infrastructure.Inventory.DuplicateAssets.MergeAsync(conn, grp.Keep.Id, grp.Merge.Select(m => m.Id).ToList(), ct, rc.UserName);
                await rc.AuditAsync("asset.merge", grp.Keep.Hostname ?? grp.Keep.Ip, detail: new { kept = grp.Keep.Id, merged = grp.Merge.Select(m => m.Id), reasons = grp.Reasons });
            }
            return Results.Ok(new { groups = groups.Count, merged, message = merged == 0 ? "No duplicates to merge." : $"Merged {merged} duplicate record(s) into {groups.Count} device(s)." });
        }).RequireAuthorization(Permissions.AssetsManage);

        g.MapPut("/duplicates/settings", async (DuplicateSettingsBody body, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                INSERT INTO zentriq.system_settings (key, value) VALUES ('inventory.duplicates', @v::jsonb)
                ON CONFLICT (key) DO UPDATE SET value = EXCLUDED.value
                """);
            cmd.Parameters.AddWithValue("v", System.Text.Json.JsonSerializer.Serialize(new { auto = body.Auto }));
            await cmd.ExecuteNonQueryAsync(ct);
            await rc.AuditAsync("settings.duplicates", body.Auto ? "automatic" : "manual");
            return Results.Ok(new { auto = body.Auto });
        }).RequireAuthorization(Permissions.SettingsManage);

        // Inventory summary used by dashboards.
        g.MapGet("/summary", async (ZentriqDbContext db, CancellationToken ct) =>
        {
            var active = db.Assets.AsNoTracking().Where(a => a.Status == "active");
            var byCategory = await active.GroupBy(a => a.Category).Select(x => new { key = x.Key, count = x.Count() }).ToListAsync(ct);
            var byOs = await active.GroupBy(a => a.OsFamily ?? "unknown").Select(x => new { key = x.Key, count = x.Count() }).ToListAsync(ct);
            var byInventory = await active.GroupBy(a => a.InventoryStatus).Select(x => new { key = x.Key, count = x.Count() }).ToListAsync(ct);
            var byCriticality = await active.GroupBy(a => a.Criticality).Select(x => new { key = x.Key, count = x.Count() }).ToListAsync(ct);
            var stale = await active.CountAsync(a => a.LastSeenAt < DateTimeOffset.UtcNow.AddDays(-30), ct);
            var total = await active.CountAsync(ct);
            var retired = await db.Assets.CountAsync(a => a.Status == "retired", ct);
            return Results.Ok(new { total, retired, stale, byCategory, byOs, byInventory, byCriticality });
        }).RequireAuthorization(Permissions.AssetsView);
    }

    private static async Task<List<Guid>> IdsAsync(NpgsqlDataSource ds, string sql, CancellationToken ct, DeviceFilter? filter = null, params NpgsqlParameter[] ps)
    {
        await using var cmd = ds.CreateCommand(sql);
        cmd.Parameters.AddRange(ps);
        (filter ?? DeviceFilter.None).Apply(cmd);
        var ids = new List<Guid>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        return ids;
    }

    private static DateTimeOffset Max(DateTimeOffset? a, DateTimeOffset b) => a is { } x && x > b ? x : b;

    private static string? Display(IPAddress? ip) => ip is null ? null : ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : ip.ToString();

    /// <summary>Addresses, logged-on user, device type and agent state from the latest inventory, for a page of assets.</summary>
    public static async Task<List<AssetDto>> EnrichAsync(NpgsqlDataSource ds, List<AssetDto> items, CancellationToken ct)
    {
        if (items.Count == 0) return items;
        await using var setting = ds.CreateCommand("SELECT value::text FROM zentriq.system_settings WHERE key = 'display.show_ipv6'");
        var showV6 = ((await setting.ExecuteScalarAsync(ct)) as string)?.Trim() == "true";
        await using var cmd = ds.CreateCommand("""
            SELECT x.id, d.document #>> '{users,loggedOn}', d.document -> 'network', COALESCE(d.document #>> '{device,chassis}', h.chassis),
                   (d.document #>> '{hardware,isVirtual}')::boolean, d.source, ag.id, ag.last_checkin_at,
                   (SELECT dp.name FROM zentriq.assets aa JOIN zentriq.departments dp ON dp.id = aa.department_id WHERE aa.id = x.id),
                   ag.online, ag.checkin_minutes,
                   (SELECT l.name FROM zentriq.assets aa JOIN zentriq.locations l ON l.id = aa.location_id WHERE aa.id = x.id),
                   ag.agent_version, ag.enrolled_at
              FROM unnest(@ids) AS x(id)
              LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = x.id
              LEFT JOIN zentriq.hardware_inventory h ON h.asset_id = x.id
              LEFT JOIN LATERAL (SELECT r.id, r.last_checkin_at, COALESCE(r.online_until > now(), false) AS online, r.checkin_minutes, r.agent_version, r.enrolled_at FROM zentriq.agent_registrations r
                                  WHERE r.asset_id = x.id AND r.status = 'active' ORDER BY r.last_checkin_at DESC NULLS LAST LIMIT 1) ag ON true
            """);
        cmd.Parameters.AddWithValue("ids", items.Select(i => i.Id).ToArray());
        var extra = new Dictionary<Guid, AssetDto>();
        var byId = items.ToDictionary(i => i.Id);
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var a = byId[r.GetGuid(0)];
                var v4 = new List<string>(); var v6 = new List<string>();
                if (!r.IsDBNull(2))
                    using (var net = System.Text.Json.JsonDocument.Parse(r.GetString(2)))
                        if (net.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                            foreach (var n in net.RootElement.EnumerateArray())
                            {
                                if (n.TryGetProperty("ipv4", out var a4) && a4.ValueKind == System.Text.Json.JsonValueKind.Array)
                                    foreach (var x in a4.EnumerateArray()) if (x.GetString() is { } s4 && !s4.StartsWith("169.254.") && !s4.StartsWith("127.")) v4.Add(s4);
                                if (n.TryGetProperty("ipv6", out var a6) && a6.ValueKind == System.Text.Json.JsonValueKind.Array)
                                    foreach (var x in a6.EnumerateArray()) if (x.GetString() is { } s6) v6.Add(s6);
                            }
                if (a.Ip is { } primary && primary.Contains('.') && !v4.Contains(primary)) v4.Insert(0, primary);
                else if (a.Ip is { } p4 && v4.Remove(p4)) v4.Insert(0, p4);
                DateTimeOffset? lastCheckin = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7);
                var agentOnline = !r.IsDBNull(9) && r.GetBoolean(9);
                var health = r.IsDBNull(6) ? null : lastCheckin is null ? "never" : agentOnline ? "online" : lastCheckin > DateTimeOffset.UtcNow.AddDays(-7) ? "stale" : "offline";
                extra[a.Id] = a with
                {
                    Ip = a.Ip is { } ip && ip.Contains(':') && v4.Count > 0 ? v4[0] : a.Ip,
                    Ipv4 = v4.Distinct().ToList(), Ipv6 = showV6 ? v6.Distinct().ToList() : null,
                    LoggedOnUser = r.IsDBNull(1) ? null : r.GetString(1), Chassis = a.DeviceType ?? (r.IsDBNull(3) ? null : r.GetString(3)),
                    IsVirtual = r.IsDBNull(4) ? null : r.GetBoolean(4), InventorySource = r.IsDBNull(5) ? null : r.GetString(5),
                    AgentId = r.IsDBNull(6) ? null : r.GetGuid(6), AgentHealth = health, AgentLastCheckinAt = lastCheckin,
                    LastContactAt = Max(lastCheckin, a.LastSeenAt),
                    OfflineDays = (int)Math.Floor((DateTimeOffset.UtcNow - Max(lastCheckin, a.LastSeenAt)).TotalDays),
                    Online = r.IsDBNull(6) ? null : agentOnline,
                    AgentCheckinMinutes = r.IsDBNull(10) ? null : r.GetInt32(10),
                    Department = r.IsDBNull(8) ? null : r.GetString(8),
                    Location = r.IsDBNull(11) ? null : r.GetString(11),
                    AgentVersion = r.IsDBNull(12) ? null : r.GetString(12),
                    AgentEnrolledAt = r.IsDBNull(13) ? null : r.GetFieldValue<DateTimeOffset>(13),
                };
            }
        return items.Select(i => extra.TryGetValue(i.Id, out var e) ? e : i).ToList();
    }

    private static string CategoryOf(AssetBody b, string? current = null) =>
        Zentriq.Inventory.DeviceTypes.CategoryFor(b.DeviceType) ?? b.Category ?? current ?? "other";

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim()[..Math.Min(200, s.Trim().Length)];

    private static string? Mac(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var hex = new string(s.Where(Uri.IsHexDigit).ToArray());
        return hex.Length == 12 ? string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2))).ToLowerInvariant() : null;
    }

    private static async Task<bool> DuplicatesAutoAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("SELECT value::text FROM zentriq.system_settings WHERE key = 'inventory.duplicates'");
        return await cmd.ExecuteScalarAsync(ct) is not string json
            || !System.Text.Json.JsonDocument.Parse(json).RootElement.TryGetProperty("auto", out var a) || a.ValueKind != System.Text.Json.JsonValueKind.False;
    }

    private static async Task<IResult> DeleteAsync(Guid[] ids, NpgsqlDataSource ds, RequestContext rc, CancellationToken ct)
    {
        var names = new List<string>();
        await using (var q = ds.CreateCommand("SELECT COALESCE(hostname, host(primary_ip), id::text) FROM zentriq.assets WHERE id = ANY(@ids)"))
        {
            q.Parameters.AddWithValue("ids", ids);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) names.Add(r.GetString(0));
        }
        if (names.Count == 0) return Results.NotFound();
        await using var conn = await ds.OpenConnectionAsync(ct);
        int n;
        try { n = await Zentriq.Infrastructure.Inventory.DuplicateAssets.DeleteAsync(conn, ids, ct, rc.UserName); }
        catch (PostgresException ex) when (ex.SqlState == "ZQ002")
        {
            await rc.AuditAsync("asset.delete", names.Count == 1 ? names[0] : $"{names.Count} devices", "Denied", new { ids, reason = "legal hold" });
            return Results.Problem(statusCode: 409, title: "Nothing was deleted: " + (names.Count == 1 ? "the device is" : "at least one of the devices is") + " under a legal hold (Audit Logs › Retention & export). Retire it instead, or release the hold first.");
        }
        catch (PostgresException ex) when (ex.SqlState == "ZQ003")
        {
            await rc.AuditAsync("asset.delete", names.Count == 1 ? names[0] : $"{names.Count} devices", "Denied", new { ids, reason = "disposed" });
            return Results.Problem(statusCode: 409, title: "Nothing was deleted: " + (names.Count == 1 ? "the device is" : "at least one of the devices is") + " disposed. Its record is the evidence of the disposal and stays.");
        }
        await rc.AuditAsync("asset.delete", names.Count == 1 ? names[0] : $"{names.Count} devices", detail: new { ids, names = names.Take(50) });
        return Results.Ok(new { deleted = n, message = $"Deleted {names.Count} device(s)." });
    }

    private static IResult? Validate(AssetBody b, out IPAddress? ip)
    {
        ip = null;
        if (string.IsNullOrWhiteSpace(b.Hostname) && string.IsNullOrWhiteSpace(b.Ip))
            return Validation.Problem("hostname", "Enter a hostname or an IP address.");
        if (b.Hostname is { Length: > 255 }) return Validation.Problem("hostname", "Hostname is too long.");
        if (!string.IsNullOrWhiteSpace(b.Ip) && !IPAddress.TryParse(b.Ip.Trim(), out ip)) return Validation.Problem("ip", "Enter a valid IP address.");
        if (b.DeviceType is not null && !Zentriq.Inventory.DeviceTypes.IsKnown(b.DeviceType)) return Validation.Problem("deviceType", "Unknown device type.");
        if (b.DeviceType is null && (b.Category is null || !AssetCategories.All.Contains(b.Category))) return Validation.Problem("category", "Choose a device type.");
        if (b.Category is not null && !AssetCategories.All.Contains(b.Category)) return Validation.Problem("category", "Unknown category.");
        if (!string.IsNullOrWhiteSpace(b.MacAddress) && Mac(b.MacAddress) is null) return Validation.Problem("macAddress", "Enter a MAC address like 00:1A:2B:3C:4D:5E.");
        if (b.Criticality is not null && !Criticalities.Contains(b.Criticality)) return Validation.Problem("criticality", "Unknown criticality.");
        if (b.OsFamily is not null && !OsFamilies.Contains(b.OsFamily)) return Validation.Problem("osFamily", "Unknown OS family.");
        return null;
    }
}
