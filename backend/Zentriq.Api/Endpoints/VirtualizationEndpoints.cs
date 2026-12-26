using Npgsql;
using Zentriq.Api.Infrastructure;
using Zentriq.Domain;

namespace Zentriq.Api.Endpoints;

/// <summary>
/// Virtualization of a device (build 175): the virtual machines a hypervisor host reports (with the guest's own
/// record when it is inventoried), and the host a virtual machine runs on, from its host's inventory or from a
/// connected hypervisor or cloud account.
/// </summary>
public static class VirtualizationEndpoints
{
    public static void MapVirtualizationEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/assets/{id:guid}/virtualization", async (Guid id, NpgsqlDataSource ds, CancellationToken ct) =>
        {
            await using var cmd = ds.CreateCommand("""
                SELECT jsonb_build_object(
                  'platform', d.document->'hardware'->>'virtualPlatform',
                  'isVirtual', (d.document->'hardware'->>'isVirtual')::boolean,
                  'hypervisor', d.document->'hardware'->>'hypervisor',
                  'hypervisorVersion', d.document->'hardware'->>'hypervisorVersion',
                  'vms', (SELECT COALESCE(jsonb_agg(jsonb_build_object('vmId', v.vm_id, 'name', v.name, 'biosUuid', v.bios_uuid, 'state', v.state,
                            'generation', v.generation, 'guestAssetId', g.id, 'guestName', COALESCE(g.hostname, host(g.primary_ip)), 'lastSeen', v.last_seen)
                            ORDER BY lower(v.name)), '[]')
                            FROM zentriq.host_virtual_machines v LEFT JOIN zentriq.assets g ON g.id = v.guest_asset_id AND g.status = 'active'
                           WHERE v.asset_id = @id),
                  'runsOn', (SELECT COALESCE(jsonb_agg(x ORDER BY x->>'source'), '[]') FROM (
                       SELECT jsonb_build_object('source', 'host inventory', 'hostAssetId', h.id, 'hostName', COALESCE(h.hostname, host(h.primary_ip)),
                              'hypervisor', v.hypervisor, 'vmName', v.name, 'state', v.state) AS x
                         FROM zentriq.host_virtual_machines v JOIN zentriq.assets h ON h.id = v.asset_id AND h.status = 'active'
                        WHERE v.guest_asset_id = @id
                       UNION ALL
                       SELECT jsonb_build_object('source', r.provider, 'hostAssetId', p.asset_id, 'hostName', p.name, 'hypervisor', r.provider,
                              'vmName', r.name, 'state', r.state)
                         FROM zentriq.cloud_resources r
                         LEFT JOIN zentriq.cloud_resources p ON p.account_id = r.account_id AND p.external_id = r.parent_id AND p.kind = 'host' AND p.deleted_at IS NULL
                        WHERE r.asset_id = @id AND r.kind = 'vm' AND r.deleted_at IS NULL) s))
                  FROM (SELECT @id AS id) k LEFT JOIN zentriq.asset_inventory_documents d ON d.asset_id = k.id
                """);
            cmd.Parameters.AddWithValue("id", id);
            var json = await cmd.ExecuteScalarAsync(ct) as string;
            return Results.Text(json ?? "null", "application/json");
        }).RequireAuthorization(Permissions.AssetsView).RequireModule(Modules.Inventory).WithTags("Inventory");
    }
}
