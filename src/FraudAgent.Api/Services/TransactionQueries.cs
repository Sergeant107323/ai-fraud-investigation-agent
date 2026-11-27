using System.Collections.Concurrent;
using FraudAgent.Agent.Scoring;
using FraudAgent.Api.Contracts;
using Npgsql;

namespace FraudAgent.Api.Services;

// Read-only paging over the FEATURES table. The `flagged` badge is computed by the SAME
// scorer predicate the agent pipeline and the eval use (ScoringService.FlagPredicateSql),
// so the dashboard badge and the scoring layer can never drift.
// HARD RULE: transaction_labels is NOT referenced here.
public sealed class TransactionQueries(AgentSettings settings)
{
    // The dataset is static after ingest, and COUNT(*) over 6.3M rows (or the flagged subset)
    // costs seconds, so totals are computed once per filter and cached for the process lifetime.
    private readonly ConcurrentDictionary<bool, Lazy<Task<long>>> _totals = new();

    public async Task<TransactionPage> GetPageAsync(int page, int pageSize, bool flaggedOnly, CancellationToken ct)
    {
        var where = flaggedOnly ? $"WHERE {ScoringService.FlagPredicateSql}" : "";
        // FlagPredicateSql is a compile-time constant (no user input) -> safe to interpolate.
        var sql = $"""
            SELECT id, step, type, amount, name_orig, oldbalance_org, newbalance_org,
                   name_dest, oldbalance_dest, newbalance_dest,
                   ({ScoringService.FlagPredicateSql}) AS flagged
            FROM transactions
            {where}
            ORDER BY id
            LIMIT @limit OFFSET @offset
            """;

        await using var conn = new NpgsqlConnection(settings.ConnString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("limit", pageSize);
        cmd.Parameters.AddWithValue("offset", (long)(page - 1) * pageSize);

        var items = new List<TransactionItem>(pageSize);
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            while (await r.ReadAsync(ct))
                items.Add(new TransactionItem(
                    Id: r.GetInt64(0), Step: r.GetInt32(1), Type: r.GetString(2), Amount: r.GetDecimal(3),
                    NameOrig: r.GetString(4), OldBalanceOrig: r.GetDecimal(5), NewBalanceOrig: r.GetDecimal(6),
                    NameDest: r.GetString(7), OldBalanceDest: r.GetDecimal(8), NewBalanceDest: r.GetDecimal(9),
                    Flagged: r.GetBoolean(10)));
        }

        var total = await _totals.GetOrAdd(flaggedOnly, f => new Lazy<Task<long>>(() => CountAsync(f))).Value;
        return new TransactionPage(page, pageSize, total, items);
    }

    // Cheap existence check, so an unknown id is a 404 instead of a paid LLM round trip.
    public async Task<bool> ExistsAsync(long id, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(settings.ConnString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM transactions WHERE id = @id)", conn);
        cmd.Parameters.AddWithValue("id", id);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    private async Task<long> CountAsync(bool flaggedOnly)
    {
        var sql = flaggedOnly
            ? $"SELECT COUNT(*) FROM transactions WHERE {ScoringService.FlagPredicateSql}"
            : "SELECT COUNT(*) FROM transactions";
        await using var conn = new NpgsqlConnection(settings.ConnString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
        return (long)(await cmd.ExecuteScalarAsync())!;
    }
}
