using Npgsql;
using Zentriq.Inventory;

namespace Zentriq.Infrastructure.Inventory;

/// <summary>
/// The virtual machines a hypervisor host reports (build 175), and their link to the guest's own device record. A VM
/// is never made a device from the host's list: it becomes one when it is discovered or inventoried itself, and the
/// two are joined by the guest's SMBIOS UUID (as reported, or with the first three groups byte-swapped, as Windows and
/// Linux show the same VMware or Hyper-V machine differently).
/// </summary>
public static class VirtualMachineStore
{
    /// <summary>Replaces the host's VM list (VMs gone from the host are removed) and links guests.</summary>
    public static async Task SaveAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid hostId, InventoryDocument doc, CancellationToken ct)
    {
        var vms = doc.VirtualMachines;
        if (vms is null) return;   // not a host, or the list could not be read: keep what is known
        var ids = new List<string>();
        foreach (var vm in vms)
        {
            var id = vm.Id ?? vm.BiosUuid ?? vm.Name;
            if (string.IsNullOrWhiteSpace(id) || ids.Contains(id)) continue;
            ids.Add(id);
            await using var up = new NpgsqlCommand("""
                INSERT INTO zentriq.host_virtual_machines (asset_id, vm_id, name, bios_uuid, state, generation, hypervisor)
                VALUES (@h, @id, @n, @u, @s, @g, @hv)
                ON CONFLICT (asset_id, vm_id) DO UPDATE SET name = EXCLUDED.name, bios_uuid = EXCLUDED.bios_uuid, state = EXCLUDED.state,
                    generation = EXCLUDED.generation, hypervisor = EXCLUDED.hypervisor, last_seen = now()
                """, conn, tx);
            up.Parameters.AddWithValue("h", hostId);
            up.Parameters.AddWithValue("id", id);
            up.Parameters.AddWithValue("n", vm.Name);
            up.Parameters.AddWithValue("u", (object?)vm.BiosUuid ?? DBNull.Value);
            up.Parameters.AddWithValue("s", (object?)vm.State ?? DBNull.Value);
            up.Parameters.AddWithValue("g", (object?)vm.Generation ?? DBNull.Value);
            up.Parameters.AddWithValue("hv", doc.Hardware.Hypervisor ?? "hyper-v");
            await up.ExecuteNonQueryAsync(ct);
        }
        await using (var del = new NpgsqlCommand("DELETE FROM zentriq.host_virtual_machines WHERE asset_id = @h AND NOT (vm_id = ANY (@ids))", conn, tx))
        {
            del.Parameters.AddWithValue("h", hostId);
            del.Parameters.AddWithValue("ids", ids.ToArray());
            await del.ExecuteNonQueryAsync(ct);
        }
        await LinkAsync(conn, tx, hostId, null, ct);
    }

    /// <summary>
    /// Links VM rows to guest devices: all rows of <paramref name="hostId"/>, and rows whose BIOS UUID is
    /// <paramref name="guestUuid"/> (a guest that was just inventoried). A VM is never linked to its own host.
    /// </summary>
    public static async Task LinkAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid? hostId, string? guestUuid, CancellationToken ct)
    {
        if (hostId is null && guestUuid is null) return;
        var swapped = SwapUuid(guestUuid);
        await using var cmd = new NpgsqlCommand("""
            WITH m AS (
                SELECT v.id,
                       (SELECT i.asset_id FROM zentriq.asset_identifiers i JOIN zentriq.assets a ON a.id = i.asset_id AND a.status = 'active'
                         WHERE i.kind = 'smbios_uuid' AND v.bios_uuid IS NOT NULL AND length(v.bios_uuid) = 36 AND i.asset_id <> v.asset_id
                           AND upper(i.value) IN (upper(v.bios_uuid),
                               upper(substr(v.bios_uuid,7,2)||substr(v.bios_uuid,5,2)||substr(v.bios_uuid,3,2)||substr(v.bios_uuid,1,2)||'-'||
                                     substr(v.bios_uuid,12,2)||substr(v.bios_uuid,10,2)||'-'||substr(v.bios_uuid,17,2)||substr(v.bios_uuid,15,2)||substr(v.bios_uuid,19)))
                         ORDER BY a.last_seen_at DESC NULLS LAST LIMIT 1) AS guest
                  FROM zentriq.host_virtual_machines v
                 WHERE v.asset_id = @h OR upper(v.bios_uuid) IN (upper(@u), upper(@us)))
            UPDATE zentriq.host_virtual_machines v SET guest_asset_id = m.guest
              FROM m WHERE v.id = m.id AND v.guest_asset_id IS DISTINCT FROM m.guest
            """, conn, tx);
        cmd.Parameters.AddWithValue("h", (object?)hostId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("u", (object?)guestUuid ?? "");
        cmd.Parameters.AddWithValue("us", (object?)swapped ?? "");
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The UUID with its first three groups byte-swapped (the other SMBIOS byte order).</summary>
    public static string? SwapUuid(string? u)
    {
        if (u is null || u.Length != 36) return null;
        static string Rev(string s) { var r = ""; for (var i = s.Length - 2; i >= 0; i -= 2) r += s.Substring(i, 2); return r; }
        return Rev(u.Substring(0, 8)) + "-" + Rev(u.Substring(9, 4)) + "-" + Rev(u.Substring(14, 4)) + u.Substring(18);
    }
}
