using Npgsql;

namespace Zentriq.Infrastructure.Inventory;

/// <summary>
/// Tells the database who is about to add, retire, merge or delete devices. The triggers on assets (migration V0062) write
/// the name into asset_inventory_events. It holds until the transaction ends, so it never reaches the next user of a pooled
/// connection. Without it the event is recorded all the same, with no name.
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
