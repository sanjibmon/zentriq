using Npgsql;
using Zentriq.Inventory;

namespace Zentriq.Infrastructure.Inventory;

/// <summary>Custom SNMP vendor profiles (System administrators add them for vendors the built-in profiles do not cover).</summary>
public static class SnmpProfileStore
{
    public static async Task<List<SnmpVendorProfile>> LoadAsync(NpgsqlDataSource ds, CancellationToken ct)
    {
        var list = new List<SnmpVendorProfile>();
        await using var cmd = ds.CreateCommand("""
            SELECT id, name, vendor, sys_object_prefix, device_type, model_oid, serial_oid, firmware_oid, firmware_regex
              FROM zentriq.snmp_vendor_profiles WHERE enabled ORDER BY name
            """);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(SnmpVendorProfiles.FromCustom("custom:" + r.GetGuid(0), r.GetString(1), Str(r, 2), r.GetString(3), Str(r, 4), Str(r, 5), Str(r, 6), Str(r, 7), Str(r, 8)));
        return list;
    }

    private static string? Str(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
