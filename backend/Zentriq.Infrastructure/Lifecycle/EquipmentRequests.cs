using Npgsql;
using NpgsqlTypes;
using Zentriq.Infrastructure.Accessories;
using Zentriq.Infrastructure.Audit;
using Zentriq.Infrastructure.Mail;

namespace Zentriq.Infrastructure.Lifecycle;

public sealed class RequestException(string field, string message, int status = 400) : Exception(message)
{
    public string Field { get; } = field;
    public int Status { get; } = status;
}

/// <summary>A new request: from the tray of a device (source "tray") or entered by IT (source "console").</summary>
public sealed record NewRequest(Guid CatalogId, int Quantity, string? Reason, DateOnly? NeededBy, string Source,
    Guid? AssetId = null, string? RequesterUser = null, string? Person = null, string? Email = null, Guid? DepartmentId = null, Guid? LocationId = null);

/// <summary>Handing over: to whom (defaults to the request's person), another IT asset than the one reserved, serial numbers of accessories.</summary>
public sealed record Handover(string? Person = null, string? Email = null, Guid? AssetId = null, string[]? Serials = null, string? Note = null);

public sealed record CatalogInput(string Name, string? Description, string? Category, string Kind, string? AssetClass, string? ModelPattern,
    Guid? AccessoryId, bool Approval, int MaxQuantity, bool Active, int Sort);

/// <summary>
/// Equipment requests from stock (build 164). People ask for items of the request catalogue — an IT asset of a device class
/// (optionally only some models) or an IT accessory — from the tray of their Windows device, or IT enters a request for
/// them. Each request:
/// <list type="number">
/// <item><c>submitted</c>: waits for IT when the item needs approval (otherwise approved at once).</item>
/// <item>approved → <c>reserved</c>: an IT asset in stock (New, Refurbished or Awaiting deployment, of the class and models,
/// the requester's location first) becomes In stock · Reserved, or the quantity of the accessory is held at a location;
/// with nothing in stock → <c>waiting_stock</c>, reserved by the next allocation once stock arrives (every 5 minutes).</item>
/// <item><c>fulfilled</c>: handed over — the IT asset is assigned to the person (lifecycle), the accessory issued
/// (stock movement).</item>
/// <item><c>denied</c> or <c>cancelled</c> (a reservation is released).</item>
/// </list>
/// The person is told at each step (notice in the tray of the device the request came from, e-mail when known).
/// </summary>
public sealed class EquipmentRequests(NpgsqlDataSource ds, MailService mail, AuditWriter audit)
{
    public static readonly string[] OpenStates = ["submitted", "waiting_stock", "reserved"];
    public static readonly string[] States = ["submitted", "waiting_stock", "reserved", "fulfilled", "denied", "cancelled"];
    /// <summary>In-stock statuses an IT asset may be reserved from (best first).</summary>
    public static readonly string[] ReservableStatuses = ["awaiting_deployment", "new", "refurbished"];
    private const long AllocationLock = 0x5A52455153544B; // serialises reservations

    public static string Number(long n) => $"REQ-{n:000000}";

    /// <summary>A model pattern for ILIKE: '*' is any text; without '*' the text may appear anywhere.</summary>
    public static string? ModelLike(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return null;
        var p = pattern.Trim().Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        return p.Contains('*') ? p.Replace('*', '%') : "%" + p + "%";
    }

    /// <summary>The Windows user name without the domain (CONTOSO\jdoe → jdoe; jdoe@contoso.com → jdoe).</summary>
    public static string? Account(string? user)
    {
        if (string.IsNullOrWhiteSpace(user)) return null;
        var u = user.Trim();
        var i = u.LastIndexOf('\\');
        if (i >= 0) u = u[(i + 1)..];
        var at = u.IndexOf('@');
        if (at > 0) u = u[..at];
        return u.Length == 0 ? null : u;
    }

    public static string Validate(CatalogInput c)
    {
        if (string.IsNullOrWhiteSpace(c.Name) || c.Name.Trim().Length > 120) return "name:Enter a name (at most 120 characters).";
        if (c.Kind is not ("asset" or "accessory")) return "kind:Choose an IT asset or an IT accessory.";
        if (c.Kind == "asset" && (c.AssetClass is null || !LifecycleStore.Classes.Contains(c.AssetClass))) return "assetClass:Choose the kind of device.";
        if (c.Kind == "accessory" && c.AccessoryId is null) return "accessoryId:Choose the accessory.";
        if (c.MaxQuantity is < 1 or > 50) return "maxQuantity:Allow 1 to 50 per request.";
        if (c.Kind == "asset" && c.MaxQuantity != 1) return "maxQuantity:A device is asked for one at a time.";
        if (c.ModelPattern is { Length: > 120 }) return "modelPattern:At most 120 characters.";
        if (c.Description is { Length: > 1000 }) return "description:At most 1000 characters.";
        return "";
    }

    /// <summary>The text the person is told.</summary>
    public static string NoticeText(string evt, string number, string item, int quantity, string? location, string? note)
    {
        var what = quantity > 1 ? $"{quantity} × {item}" : item;
        var why = string.IsNullOrWhiteSpace(note) ? "." : $": {note.Trim()}";
        return evt switch
        {
            "reserved" => $"Your request {number} for {what} is ready. " + (location is null ? "IT will hand it over to you." : $"Collect it from IT at {location}."),
            "waiting_stock" => $"Your request {number} for {what} was approved. It is not in stock at the moment; you will be told when it is ready.",
            "denied" => $"Your request {number} for {what} was not approved{why}",
            "cancelled" => $"Your request {number} for {what} was cancelled by IT{why}",
            _ => $"Your request {number} for {what}: {evt}.",
        };
    }

    // ---- catalogue -------------------------------------------------------------------------------------------------------

    public async Task<Guid> SaveCatalogAsync(Guid? id, CatalogInput c, string by, CancellationToken ct)
    {
        var err = Validate(c);
        if (err.Length > 0) throw new RequestException(err[..err.IndexOf(':')], err[(err.IndexOf(':') + 1)..]);
        await using var conn = await ds.OpenConnectionAsync(ct);
        if (c.Kind == "accessory")
        {
            await using var chk = new NpgsqlCommand("SELECT active FROM zentriq.accessory_items WHERE id = @i", conn);
            chk.Parameters.AddWithValue("i", c.AccessoryId!.Value);
            if (await chk.ExecuteScalarAsync(ct) is not bool) throw new RequestException("accessoryId", "The accessory no longer exists.");
        }
        await using var cmd = new NpgsqlCommand(id is null
            ? """
              INSERT INTO zentriq.request_catalog (name, description, category, kind, asset_class, model_pattern, accessory_id, approval, max_quantity, active, sort, updated_by)
              VALUES (@n, @d, @c, @k, @cls, @m, @acc, @ap, @max, @act, @s, @by) RETURNING id
              """
            : """
              UPDATE zentriq.request_catalog SET name = @n, description = @d, category = @c, kind = @k, asset_class = @cls, model_pattern = @m, accessory_id = @acc,
                     approval = @ap, max_quantity = @max, active = @act, sort = @s, updated_by = @by, updated_at = now()
               WHERE id = @id RETURNING id
              """, conn);
        cmd.Parameters.Add(P("id", NpgsqlDbType.Uuid, id));
        cmd.Parameters.AddWithValue("n", c.Name.Trim());
        cmd.Parameters.Add(P("d", NpgsqlDbType.Text, Clip(c.Description, 1000)));
        cmd.Parameters.Add(P("c", NpgsqlDbType.Text, Clip(c.Category, 60)));
        cmd.Parameters.AddWithValue("k", c.Kind);
        cmd.Parameters.Add(P("cls", NpgsqlDbType.Text, c.Kind == "asset" ? c.AssetClass : null));
        cmd.Parameters.Add(P("m", NpgsqlDbType.Text, c.Kind == "asset" ? Clip(c.ModelPattern, 120) : null));
        cmd.Parameters.Add(P("acc", NpgsqlDbType.Uuid, c.Kind == "accessory" ? c.AccessoryId : null));
        cmd.Parameters.AddWithValue("ap", c.Approval);
        cmd.Parameters.AddWithValue("max", c.MaxQuantity);
        cmd.Parameters.AddWithValue("act", c.Active);
        cmd.Parameters.AddWithValue("s", c.Sort);
        cmd.Parameters.AddWithValue("by", by);
        try
        {
            return await cmd.ExecuteScalarAsync(ct) as Guid? ?? throw new RequestException("id", "The item no longer exists.", 404);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new RequestException("name", "Another item has this name.");
        }
    }

    public async Task DeleteCatalogAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = ds.CreateCommand("""
            WITH o AS (SELECT count(*) n FROM zentriq.equipment_requests WHERE catalog_id = @id AND state IN ('submitted','waiting_stock','reserved'))
            DELETE FROM zentriq.request_catalog WHERE id = @id AND (SELECT n FROM o) = 0 RETURNING id
            """);
        cmd.Parameters.AddWithValue("id", id);
        if (await cmd.ExecuteScalarAsync(ct) is null)
        {
            await using var n = ds.CreateCommand("SELECT count(*) FROM zentriq.equipment_requests WHERE catalog_id = @id AND state IN ('submitted','waiting_stock','reserved')");
            n.Parameters.AddWithValue("id", id);
            var open = Convert.ToInt64(await n.ExecuteScalarAsync(ct));
            if (open > 0) throw new RequestException("id", $"{open} open request(s) are for this item. Finish or cancel them first, or turn the item off.", 409);
            throw new RequestException("id", "The item no longer exists.", 404);
        }
    }

    /// <summary>Available now: matching IT assets in stock, or the free quantity of the accessory (stock minus reservations).</summary>
    public const string AvailableSql = """
        CASE c.kind
          WHEN 'asset' THEN (SELECT count(*) FROM zentriq.v_asset_lifecycle v
                              WHERE v.stage = 'in_stock' AND v.status IN ('awaiting_deployment','new','refurbished') AND v.class = c.asset_class
                                AND (c.model_pattern IS NULL OR (v.model ILIKE zentriq.request_model_like(c.model_pattern) OR concat_ws(' ', v.manufacturer, v.model) ILIKE zentriq.request_model_like(c.model_pattern))))
          ELSE GREATEST(0, COALESCE((SELECT sum(s.quantity) FROM zentriq.accessory_stock s WHERE s.item_id = c.accessory_id), 0)
                 - COALESCE((SELECT sum(q.quantity) FROM zentriq.equipment_requests q WHERE q.state = 'reserved' AND q.accessory_id = c.accessory_id), 0))
        END
        """;

    // ---- requests ----------------------------------------------------------------------------------------------------------

    private sealed record Item(Guid Id, string Name, string Kind, string? AssetClass, string? ModelPattern, Guid? AccessoryId, bool Approval, int MaxQuantity, bool Active);

    private static async Task<Item?> ItemAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT id, name, kind, asset_class, model_pattern, accessory_id, approval, max_quantity, active FROM zentriq.request_catalog WHERE id = @id", conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new Item(r.GetGuid(0), r.GetString(1), r.GetString(2), S(r, 3), S(r, 4), r.IsDBNull(5) ? null : r.GetGuid(5), r.GetBoolean(6), r.GetInt32(7), r.GetBoolean(8));
    }

    /// <summary>Who asks from a device: the directory person whose e-mail starts with the Windows account name, else the device's
    /// custodian, else the Windows user; with their e-mail, department and location (the device's when unknown).</summary>
    public async Task<(string Person, string? Email, Guid? Department, Guid? Location)> ResolvePersonAsync(NpgsqlConnection conn, Guid? assetId, string? user, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT p.name, p.email, p.department_id, p.location_id, 1 AS pri FROM zentriq.lifecycle_people p
             WHERE @acc IS NOT NULL AND p.status = 'active' AND p.email IS NOT NULL AND lower(split_part(p.email, '@', 1)) = lower(@acc)
            UNION ALL
            SELECT l.assigned_to, COALESCE(l.assigned_email, (SELECT p.email FROM zentriq.lifecycle_people p WHERE lower(btrim(p.name)) = lower(btrim(l.assigned_to)))),
                   a.department_id, a.location_id, 2
              FROM zentriq.asset_lifecycle l JOIN zentriq.assets a ON a.id = l.asset_id
             WHERE l.asset_id = @a AND l.assigned_to IS NOT NULL
             ORDER BY pri LIMIT 1
            """, conn);
        cmd.Parameters.Add(P("acc", NpgsqlDbType.Text, Account(user)));
        cmd.Parameters.Add(P("a", NpgsqlDbType.Uuid, assetId));
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct))
                return (r.GetString(0), S(r, 1), r.IsDBNull(2) ? null : r.GetGuid(2), r.IsDBNull(3) ? null : r.GetGuid(3));
        await using var dev = new NpgsqlCommand("SELECT department_id, location_id FROM zentriq.assets WHERE id = @a", conn);
        dev.Parameters.Add(P("a", NpgsqlDbType.Uuid, assetId));
        await using var d = await dev.ExecuteReaderAsync(ct);
        var has = await d.ReadAsync(ct);
        return (user?.Trim() is { Length: > 0 } u ? u : "Unknown user", null, has && !d.IsDBNull(0) ? d.GetGuid(0) : null, has && !d.IsDBNull(1) ? d.GetGuid(1) : null);
    }

    public sealed record Submitted(Guid Id, long Number, string State, string Message);

    /// <summary>Records a request; items without approval (and requests entered by IT) are approved and reserved at once.</summary>
    public async Task<Submitted> SubmitAsync(NewRequest n, string by, CancellationToken ct)
    {
        if (n.Source is not ("tray" or "console")) throw new RequestException("source", "Unknown source.");
        if (n.Reason is { Length: > 1000 }) throw new RequestException("reason", "At most 1000 characters.");
        await using var conn = await ds.OpenConnectionAsync(ct);
        var item = await ItemAsync(conn, null, n.CatalogId, ct);
        if (item is null || (!item.Active && n.Source == "tray")) throw new RequestException("catalogId", "This item can no longer be requested.", 404);
        if (n.Quantity < 1 || n.Quantity > item.MaxQuantity)
            throw new RequestException("quantity", item.MaxQuantity == 1 ? "Ask for one at a time." : $"Ask for 1 to {item.MaxQuantity}.");
        string person; string? email; Guid? dept, loc;
        if (n.Source == "tray")
        {
            if (string.IsNullOrWhiteSpace(n.Reason)) throw new RequestException("reason", "Say what you need it for.");
            (person, email, dept, loc) = await ResolvePersonAsync(conn, n.AssetId, n.RequesterUser, ct);
        }
        else
        {
            person = Clip(n.Person, 200) ?? throw new RequestException("person", "Enter who the request is for.");
            email = Clip(n.Email, 254);
            dept = n.DepartmentId;
            loc = n.LocationId;
            if (email is null || dept is null || loc is null)
            {
                await using var p = new NpgsqlCommand("SELECT email, department_id, location_id FROM zentriq.lifecycle_people WHERE lower(btrim(name)) = lower(btrim(@n))", conn);
                p.Parameters.AddWithValue("n", person);
                await using var r = await p.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    email ??= S(r, 0);
                    dept ??= r.IsDBNull(1) ? null : r.GetGuid(1);
                    loc ??= r.IsDBNull(2) ? null : r.GetGuid(2);
                }
            }
        }

        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var dup = new NpgsqlCommand("""
            SELECT number FROM zentriq.equipment_requests
             WHERE catalog_id = @c AND state IN ('submitted','waiting_stock','reserved') AND lower(btrim(person)) = lower(btrim(@p)) LIMIT 1
            """, conn, tx))
        {
            dup.Parameters.AddWithValue("c", item.Id);
            dup.Parameters.AddWithValue("p", person);
            if (await dup.ExecuteScalarAsync(ct) is long existing)
                throw new RequestException("catalogId", $"{person} already asked for {item.Name} ({Number(existing)}); it is still open.", 409);
        }
        var approve = !item.Approval || n.Source == "console";
        Guid id; long number;
        await using (var ins = new NpgsqlCommand("""
            INSERT INTO zentriq.equipment_requests (catalog_id, item_name, kind, quantity, accessory_id, asset_class, model_pattern, state, source, asset_id,
                   requester_user, person, email, department_id, location_id, reason, needed_by, approved_at, decided_by, created_by)
            VALUES (@c, @name, @k, @q, @acc, @cls, @m, @st, @src, @a, @u, @p, @e, @d, @l, @r, @nb, CASE WHEN @appr THEN now() END, CASE WHEN @appr THEN @by END, @by)
            RETURNING id, number
            """, conn, tx))
        {
            ins.Parameters.AddWithValue("c", item.Id);
            ins.Parameters.AddWithValue("name", item.Name);
            ins.Parameters.AddWithValue("k", item.Kind);
            ins.Parameters.AddWithValue("q", n.Quantity);
            ins.Parameters.Add(P("acc", NpgsqlDbType.Uuid, item.AccessoryId));
            ins.Parameters.Add(P("cls", NpgsqlDbType.Text, item.AssetClass));
            ins.Parameters.Add(P("m", NpgsqlDbType.Text, item.ModelPattern));
            ins.Parameters.AddWithValue("st", approve ? "waiting_stock" : "submitted");
            ins.Parameters.AddWithValue("src", n.Source);
            ins.Parameters.Add(P("a", NpgsqlDbType.Uuid, n.AssetId));
            ins.Parameters.Add(P("u", NpgsqlDbType.Text, Clip(n.RequesterUser, 200)));
            ins.Parameters.AddWithValue("p", person);
            ins.Parameters.Add(P("e", NpgsqlDbType.Text, email));
            ins.Parameters.Add(P("d", NpgsqlDbType.Uuid, dept));
            ins.Parameters.Add(P("l", NpgsqlDbType.Uuid, loc));
            ins.Parameters.Add(P("r", NpgsqlDbType.Text, Clip(n.Reason, 1000)));
            ins.Parameters.Add(P("nb", NpgsqlDbType.Date, n.NeededBy));
            ins.Parameters.AddWithValue("appr", approve);
            ins.Parameters.AddWithValue("by", by);
            await using var r = await ins.ExecuteReaderAsync(ct);
            await r.ReadAsync(ct);
            id = r.GetGuid(0);
            number = r.GetInt64(1);
        }
        await tx.CommitAsync(ct);
        if (!approve)
            return new(id, number, "submitted", $"Request {Number(number)} was sent. IT will look at it; you will be told when it is approved.");
        var state = await ReserveOneAsync(id, by, notify: n.Source == "tray" ? "reserved" : "all", ct);
        return new(id, number, state, state == "reserved"
            ? (n.Source == "tray" ? $"Request {Number(number)}: {item.Name} is reserved for you. IT will hand it over." : $"{Number(number)}: {item.Name} reserved for {person}.")
            : (n.Source == "tray" ? $"Request {Number(number)} was sent. {item.Name} is not in stock at the moment; you will be told when it is ready." : $"{Number(number)}: nothing in stock — waiting for stock."));
    }

    private sealed record Req(Guid Id, long Number, string State, string Kind, string Item, int Quantity, Guid? AccessoryId, string? AssetClass, string? ModelPattern,
        Guid? AssetId, string? User, string Person, string? Email, Guid? Department, Guid? Location, Guid? ReservedAsset, string? ReservedFromStatus, Guid? ReservedLocation);

    private static async Task<Req?> LoadAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, Guid id, bool lockRow, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"""
            SELECT id, number, state, kind, item_name, quantity, accessory_id, asset_class, model_pattern, asset_id, requester_user, person, email, department_id,
                   location_id, reserved_asset_id, reserved_from_status, reserved_location_id
              FROM zentriq.equipment_requests WHERE id = @id {(lockRow ? "FOR UPDATE" : "")}
            """, conn, tx);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        Guid? G(int i) => r.IsDBNull(i) ? null : r.GetGuid(i);
        return new Req(r.GetGuid(0), r.GetInt64(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), G(6), S(r, 7), S(r, 8), G(9), S(r, 10),
            r.GetString(11), S(r, 12), G(13), G(14), G(15), S(r, 16), G(17));
    }

    /// <summary>Tries to reserve stock for one approved request (waiting_stock). Returns its state afterwards.</summary>
    private async Task<string> ReserveOneAsync(Guid id, string by, string notify, CancellationToken ct)
    {
        string state;
        Req req;
        await using (var conn = await ds.OpenConnectionAsync(ct))
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            await using (var l = new NpgsqlCommand($"SELECT pg_advisory_xact_lock({AllocationLock})", conn, tx)) await l.ExecuteNonQueryAsync(ct);
            req = await LoadAsync(conn, tx, id, true, ct) ?? throw new RequestException("id", "The request no longer exists.", 404);
            if (req.State != "waiting_stock") return req.State;
            state = await TryReserveAsync(conn, tx, req, by, ct) ? "reserved" : "waiting_stock";
            await tx.CommitAsync(ct);
        }
        if (state == "reserved" || notify == "all") await NotifyAsync(id, state, null, ct);
        return state;
    }

    private static async Task<bool> TryReserveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Req req, string by, CancellationToken ct)
    {
        if (req.Kind == "asset")
        {
            var candidates = new List<(Guid Id, string Status, Guid? Location)>();
            await using (var q = new NpgsqlCommand("""
                SELECT v.asset_id, v.status, v.location_id FROM zentriq.v_asset_lifecycle v
                 WHERE v.stage = 'in_stock' AND v.status IN ('awaiting_deployment','new','refurbished') AND v.class = @cls
                   AND (@m::text IS NULL OR (v.model ILIKE zentriq.request_model_like(@m) OR concat_ws(' ', v.manufacturer, v.model) ILIKE zentriq.request_model_like(@m)))
                   AND NOT EXISTS (SELECT 1 FROM zentriq.equipment_requests x WHERE x.reserved_asset_id = v.asset_id AND x.state = 'reserved')
                 ORDER BY (v.location_id IS NOT DISTINCT FROM @loc) DESC, array_position(ARRAY['awaiting_deployment','new','refurbished'], v.status), v.stage_changed_at, v.asset_id
                 LIMIT 5
                """, conn, tx))
            {
                q.Parameters.Add(P("cls", NpgsqlDbType.Text, req.AssetClass));
                q.Parameters.Add(P("m", NpgsqlDbType.Text, req.ModelPattern));
                q.Parameters.Add(P("loc", NpgsqlDbType.Uuid, req.Location));
                await using var r = await q.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) candidates.Add((r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2)));
            }
            foreach (var c in candidates)
            {
                try
                {
                    await LifecycleStore.ChangeAsync(conn, tx, c.Id, new StageChange("in_stock", "reserved", $"Reserved for {Number(req.Number)} ({req.Person})"), by, ct);
                }
                catch (LifecycleValidationException) { continue; }
                await ExecAsync(conn, tx, """
                    UPDATE zentriq.equipment_requests SET state = 'reserved', reserved_asset_id = @a, reserved_from_status = @s, reserved_location_id = @l,
                           reserved_at = now(), updated_at = now() WHERE id = @id
                    """, ct, U("a", c.Id), T("s", c.Status), U("l", c.Location), U("id", req.Id));
                return true;
            }
            await ExecAsync(conn, tx, "UPDATE zentriq.equipment_requests SET waited_for_stock = true, updated_at = now() WHERE id = @id AND NOT waited_for_stock", ct, U("id", req.Id));
            return false;
        }

        // Accessory: a location with enough free stock (stock minus what other requests hold), the person's location first.
        await using (var q = new NpgsqlCommand("""
            SELECT s.location_id FROM zentriq.accessory_stock s
             WHERE s.item_id = @i
               AND s.quantity - COALESCE((SELECT sum(x.quantity) FROM zentriq.equipment_requests x
                                           WHERE x.state = 'reserved' AND x.accessory_id = s.item_id AND x.reserved_location_id = s.location_id), 0) >= @q
             ORDER BY (s.location_id IS NOT DISTINCT FROM @loc) DESC, s.quantity DESC LIMIT 1
            """, conn, tx))
        {
            q.Parameters.Add(P("i", NpgsqlDbType.Uuid, req.AccessoryId));
            q.Parameters.AddWithValue("q", req.Quantity);
            q.Parameters.Add(P("loc", NpgsqlDbType.Uuid, req.Location));
            if (await q.ExecuteScalarAsync(ct) is Guid location)
            {
                await ExecAsync(conn, tx, """
                    UPDATE zentriq.equipment_requests SET state = 'reserved', reserved_location_id = @l, reserved_at = now(), updated_at = now() WHERE id = @id
                    """, ct, U("l", location), U("id", req.Id));
                return true;
            }
        }
        await ExecAsync(conn, tx, "UPDATE zentriq.equipment_requests SET waited_for_stock = true, updated_at = now() WHERE id = @id AND NOT waited_for_stock", ct, U("id", req.Id));
        return false;
    }

    /// <summary>Reserves stock for the requests waiting for it, oldest first. Returns how many were reserved.</summary>
    public async Task<int> AllocateAsync(string by, CancellationToken ct)
    {
        var ids = new List<Guid>();
        await using (var cmd = ds.CreateCommand("SELECT id FROM zentriq.equipment_requests WHERE state = 'waiting_stock' ORDER BY COALESCE(needed_by, 'infinity'::date), created_at LIMIT 500"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0));
        var reserved = 0;
        foreach (var id in ids)
            if (await ReserveOneAsync(id, by, notify: "reserved", ct) == "reserved") reserved++;
        if (reserved > 0 && by == "system")
            await audit.WriteAsync(AuditActor.System("requests"), "lifecycle.request_reserve", $"{reserved} request(s)", detail: new { reserved }, ct: ct);
        return reserved;
    }

    /// <summary>IT approves a submitted request (optionally for another person); stock is reserved at once when there is some.</summary>
    public async Task<string> ApproveAsync(Guid id, string by, string? person, string? email, CancellationToken ct)
    {
        await using (var conn = await ds.OpenConnectionAsync(ct))
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var req = await LoadAsync(conn, tx, id, true, ct) ?? throw new RequestException("id", "The request no longer exists.", 404);
            if (req.State != "submitted") throw new RequestException("state", $"{Number(req.Number)} is not waiting for approval.", 409);
            await ExecAsync(conn, tx, """
                UPDATE zentriq.equipment_requests SET state = 'waiting_stock', approved_at = now(), decided_by = @by,
                       person = COALESCE(@p, person), email = CASE WHEN @p IS NULL THEN COALESCE(@e, email) ELSE @e END, updated_at = now()
                 WHERE id = @id
                """, ct, T("by", by), T("p", Clip(person, 200)), T("e", Clip(email, 254)), U("id", id));
            await tx.CommitAsync(ct);
        }
        return await ReserveOneAsync(id, by, notify: "all", ct);
    }

    public async Task DenyAsync(Guid id, string by, string? note, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(note)) throw new RequestException("note", "Tell the person why (they see this).");
        await CloseAsync(id, "denied", by, note, ["submitted", "waiting_stock"], null, ct);
    }

    /// <summary>Cancels an open request and releases what it holds. From the tray only the person's own request (same device and user).</summary>
    public async Task CancelAsync(Guid id, string by, string? note, (Guid AssetId, string? User)? fromTray, CancellationToken ct) =>
        await CloseAsync(id, "cancelled", by, note, OpenStates, fromTray, ct);

    private async Task CloseAsync(Guid id, string to, string by, string? note, string[] from, (Guid AssetId, string? User)? fromTray, CancellationToken ct)
    {
        await using (var conn = await ds.OpenConnectionAsync(ct))
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var req = await LoadAsync(conn, tx, id, true, ct) ?? throw new RequestException("id", "The request no longer exists.", 404);
            if (fromTray is { } t && (req.AssetId != t.AssetId || !string.Equals(req.User, t.User, StringComparison.OrdinalIgnoreCase)))
                throw new RequestException("id", "This is not your request.", 403);
            if (!from.Contains(req.State)) throw new RequestException("state", $"{Number(req.Number)} is {Label(req.State).ToLowerInvariant()}; it cannot be {(to == "denied" ? "declined" : "cancelled")}.", 409);
            await ReleaseAsync(conn, tx, req, by, ct);
            await ExecAsync(conn, tx, """
                UPDATE zentriq.equipment_requests SET state = @to, note = COALESCE(@n, note), decided_by = @by, closed_at = now(), updated_at = now(),
                       reserved_asset_id = NULL, reserved_location_id = NULL WHERE id = @id
                """, ct, T("to", to), T("n", Clip(note, 1000)), T("by", by), U("id", id));
            await tx.CommitAsync(ct);
        }
        if (fromTray is null) await NotifyAsync(id, to, note, ct);
    }

    /// <summary>An IT asset reserved for the request goes back to its earlier in-stock status.</summary>
    private static async Task ReleaseAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Req req, string by, CancellationToken ct)
    {
        if (req.State != "reserved" || req.ReservedAsset is not { } asset) return;
        var cur = await LifecycleStore.LockAsync(conn, tx, asset, ct);
        if (cur is { Stage: "in_stock", Status: "reserved" })
            await LifecycleStore.ChangeAsync(conn, tx, asset, new StageChange("in_stock", req.ReservedFromStatus is { } s && ReservableStatuses.Contains(s) ? s : "new",
                $"Reservation for {Number(req.Number)} released"), by, ct);
    }

    /// <summary>Hands over: the IT asset is assigned to the person (or the accessory issued) and the request is fulfilled.</summary>
    public async Task<string> FulfilAsync(Guid id, string by, Handover h, CancellationToken ct)
    {
        await using var conn = await ds.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var req = await LoadAsync(conn, tx, id, true, ct) ?? throw new RequestException("id", "The request no longer exists.", 404);
        if (req.State is not ("reserved" or "waiting_stock"))
            throw new RequestException("state", $"{Number(req.Number)} is {Label(req.State).ToLowerInvariant()}; only an approved request can be handed over.", 409);
        var person = Clip(h.Person, 200) ?? req.Person;
        var email = Clip(h.Email, 254) ?? (string.Equals(person, req.Person, StringComparison.OrdinalIgnoreCase) ? req.Email : null);
        var reason = $"{Number(req.Number)}: {req.Item}";
        Guid? given = null;
        try
        {
            if (req.Kind == "asset")
            {
                var asset = h.AssetId ?? req.ReservedAsset ?? throw new RequestException("assetId", "Nothing is reserved yet: choose the IT asset to hand over.");
                if (req.ReservedAsset is { } reserved && reserved != asset) await ReleaseAsync(conn, tx, req, by, ct);
                if (asset != req.ReservedAsset)
                {
                    await using var other = new NpgsqlCommand("SELECT number FROM zentriq.equipment_requests WHERE reserved_asset_id = @a AND state = 'reserved' AND id <> @id", conn, tx);
                    other.Parameters.AddWithValue("a", asset);
                    other.Parameters.AddWithValue("id", req.Id);
                    if (await other.ExecuteScalarAsync(ct) is long n) throw new RequestException("assetId", $"This IT asset is reserved for {Number(n)}.", 409);
                    var cur = await LifecycleStore.LockAsync(conn, tx, asset, ct) ?? throw new RequestException("assetId", "IT asset not found.", 404);
                    if (cur.Stage != "in_stock") throw new RequestException("assetId", "Choose an IT asset that is in stock.");
                }
                await LifecycleStore.ChangeAsync(conn, tx, asset, new StageChange("in_use", "assigned", reason, person, email, DepartmentId: req.Department), by, ct);
                given = asset;
            }
            else
            {
                var location = req.ReservedLocation ?? throw new RequestException("state", "Nothing is reserved yet: wait until the accessory is in stock (or receive it first).");
                var serials = h.Serials is { Length: > 0 } ? h.Serials : await PickSerialsAsync(conn, tx, req.AccessoryId!.Value, location, req.Quantity, ct);
                await AccessoryStore.ApplyAsync(conn, tx, new Movement("issue", location, [new MovementLine(req.AccessoryId!.Value, req.Quantity, null, serials)],
                    Person: person, DepartmentId: req.Department, AssetId: req.AssetId, Reason: "Request", Reference: Number(req.Number), Note: Clip(h.Note, 1000), ByName: by), ct);
            }
        }
        catch (LifecycleValidationException ex) { throw new RequestException(ex.Field, ex.Message); }
        catch (AccessoryValidationException ex) { throw new RequestException(ex.Field, ex.Message); }
        await ExecAsync(conn, tx, """
            UPDATE zentriq.equipment_requests SET state = 'fulfilled', fulfilled_asset_id = @a, fulfilled_at = now(), fulfilled_by = @by, closed_at = now(),
                   person = @p, email = @e, note = COALESCE(@n, note), updated_at = now() WHERE id = @id
            """, ct, U("a", given), T("by", by), T("p", person), T("e", email), T("n", Clip(h.Note, 1000)), U("id", id));
        await tx.CommitAsync(ct);
        return $"{Number(req.Number)}: {req.Item} handed over to {person}.";
    }

    /// <summary>The oldest serial numbers in stock at the location, for serial-tracked accessories (null when not tracked).</summary>
    private static async Task<string[]?> PickSerialsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid item, Guid location, int quantity, CancellationToken ct)
    {
        await using var t = new NpgsqlCommand("SELECT serial_tracked FROM zentriq.accessory_items WHERE id = @i", conn, tx);
        t.Parameters.AddWithValue("i", item);
        if (await t.ExecuteScalarAsync(ct) is not true) return null;
        await using var cmd = new NpgsqlCommand("""
            SELECT serial FROM zentriq.accessory_units WHERE item_id = @i AND location_id = @l AND status = 'in_stock' ORDER BY serial LIMIT @q
            """, conn, tx);
        cmd.Parameters.AddWithValue("i", item);
        cmd.Parameters.AddWithValue("l", location);
        cmd.Parameters.AddWithValue("q", quantity);
        var list = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list.ToArray();
    }

    public static string Label(string state) => state switch
    {
        "submitted" => "Waiting for approval", "waiting_stock" => "Waiting for stock", "reserved" => "Ready to hand over", "fulfilled" => "Handed over",
        "denied" => "Not approved", "cancelled" => "Cancelled", _ => state,
    };

    // ---- telling the person -------------------------------------------------------------------------------------------------

    private async Task NotifyAsync(Guid id, string evt, string? note, CancellationToken ct)
    {
        string number, item, person; int quantity; string? email, user, location; Guid? asset;
        await using (var cmd = ds.CreateCommand("""
            SELECT q.number, q.item_name, q.quantity, q.person, q.email, q.requester_user, q.asset_id, lo.name
              FROM zentriq.equipment_requests q LEFT JOIN zentriq.locations lo ON lo.id = q.reserved_location_id WHERE q.id = @id
            """))
        {
            cmd.Parameters.AddWithValue("id", id);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct)) return;
            number = Number(r.GetInt64(0)); item = r.GetString(1); quantity = r.GetInt32(2); person = r.GetString(3);
            email = S(r, 4); user = S(r, 5); asset = r.IsDBNull(6) ? null : r.GetGuid(6); location = S(r, 7);
        }
        var text = NoticeText(evt, number, item, quantity, location, note);
        var told = new List<string>();
        if (asset is { } a && user is not null)
        {
            await using var cmd = ds.CreateCommand("""
                INSERT INTO zentriq.asset_actions (asset_id, agent_id, channel, kind, target, argument, operation)
                SELECT @a, r.id, 'agent', 'notice', @t, @u, 'show'
                  FROM zentriq.agent_registrations r
                 WHERE r.asset_id = @a AND r.status = 'active' AND 'user-notice' = ANY (r.capabilities)
                 ORDER BY r.last_checkin_at DESC NULLS LAST LIMIT 1
                """);
            cmd.Parameters.AddWithValue("a", a);
            cmd.Parameters.AddWithValue("t", text);
            cmd.Parameters.AddWithValue("u", user);
            if (await cmd.ExecuteNonQueryAsync(ct) > 0) told.Add("device notice");
        }
        if (email is not null)
        {
            var smtp = await mail.LoadAsync(ct);
            if (MailService.IsUsable(smtp))
            {
                var subject = evt switch
                {
                    "reserved" => $"{number}: {item} is ready", "waiting_stock" => $"{number}: {item} approved, waiting for stock",
                    "denied" => $"{number}: {item} not approved", _ => $"{number}: {item} cancelled",
                };
                try
                {
                    await mail.SendAsync(smtp, email, subject, $"Hello {person},\n\n{text}\n\nThis message was sent by Zentriq for your IT team.", null, ct);
                    told.Add("e-mail to " + email);
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { told.Add($"e-mail to {email} failed: {ex.Message}"); }
            }
        }
        await using var upd = ds.CreateCommand("UPDATE zentriq.equipment_requests SET notice = @n WHERE id = @id");
        upd.Parameters.AddWithValue("id", id);
        upd.Parameters.AddWithValue("n", $"{Label(evt)}: " + (told.Count == 0 ? "nobody could be told (no tray on the device, no e-mail)" : string.Join("; ", told)));
        await upd.ExecuteNonQueryAsync(ct);
    }

    // ---- helpers -----------------------------------------------------------------------------------------------------------------

    private static NpgsqlParameter P(string name, NpgsqlDbType type, object? value) => new(name, type) { Value = value ?? DBNull.Value };
    private static string? S(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    public static string? Clip(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length > max ? s.Trim()[..max] : s.Trim();

    private static NpgsqlParameter T(string name, string? value) => P(name, NpgsqlDbType.Text, value);
    private static NpgsqlParameter U(string name, Guid? value) => P(name, NpgsqlDbType.Uuid, value);

    private static async Task ExecAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params NpgsqlParameter[] ps)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddRange(ps);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
