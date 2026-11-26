using Npgsql;

namespace FraudAgent.Agent.Scoring;

// Rule-based scoring layer. NO machine learning, NO labels. It only flags the PaySim
// account-drain / takeover shape so the agent has a case to investigate. The flagging is
// deliberately dumb - the intelligence is the agent's investigation, not this heuristic.
public sealed class ScoringService(string connString)
{
    // The heuristic, single-sourced so the eval set (Step 6) flags on the EXACT same rule.
    // Drain pattern: type TRANSFER/CASH_OUT AND origin (near) fully drained in one go
    // (amount ~= oldbalance_org and newbalance_org ~= 0). Reads the FEATURES table only.
    // It is a constant predicate (no user input), so it is safe to interpolate into SQL.
    public const string FlagPredicateSql = """
        type IN ('TRANSFER', 'CASH_OUT')
        AND oldbalance_org > 0
        AND amount         >= oldbalance_org * 0.99
        AND newbalance_org <= oldbalance_org * 0.01
        """;

    // Flags ONE illustrative case. The WHERE clause IS the heuristic; the ORDER BY only
    // prefers a TRANSFER to a customer (C) account, which can have an onward chain to trace.
    public async Task<long?> FlagOneSuspiciousAsync()
    {
        var sql = $"""
            SELECT id
            FROM transactions
            WHERE {FlagPredicateSql}
            ORDER BY (type = 'TRANSFER' AND name_dest LIKE 'C%') DESC, id
            LIMIT 1
            """;

        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        var result = await cmd.ExecuteScalarAsync();
        return result is long id ? id : null;
    }
}
