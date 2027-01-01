using Npgsql;

namespace Zentriq.Infrastructure.Inventory;

/// <summary>
/// Tells the database who is about to add, retire, merge or delete devices: a sign-in name, or "system:" and a component.
/// The triggers on assets (migration V0062) look up the user and write only the user's ID into asset_inventory_events, never
/// the name. It holds until the transaction ends, so it never reaches the next user of a pooled connection. Without it the
/// event is recorded all the same, as "unknown".
/// </summary>
public static class InventoryActor
{
    public const string Sql = "SELECT set_config('zentriq.actor', @actor, true);";

    public static async Task SetAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string? actor, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(Sql, conn, tx);
        cmd.Parameters.AddWithValue("actor", actor ?? "");
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
