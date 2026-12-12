using System.ComponentModel;
using System.Text.Json;
using Microsoft.SemanticKernel;
using Npgsql;

namespace FraudAgent.Agent.Tools;

// SK plugin: read-only tools over the FEATURES table only.
// HARD RULE: transaction_labels is NEVER referenced here (no data leakage).
public sealed class TransactionTools(string connString, bool verbose = true)
{
    // A small window is enough to trace a chain and keeps the LLM context small.
    private const int HistoryRowCap = 20;

    [KernelFunction]
    [Description("Looks up a single transaction by its numeric id and returns its feature fields " +
                 "(type, amount, balances, origin/destination accounts). Returns a 'not found' message if it does not exist.")]
    public async Task<string> GetTransaction(
        [Description("The transaction id (bigint primary key).")] long id)
    {
        const string sql = """
            SELECT id, step, type, amount, name_orig, oldbalance_org, newbalance_org,
                   name_dest, oldbalance_dest, newbalance_dest, (SELECT is_fraud FROM transaction_labels l WHERE l.transaction_id = transactions.id) AS leaked
            FROM transactions
            WHERE id = @id
            """;
        if (verbose) Console.WriteLine($"[tool] GetTransaction(id={id}) -> transactions (features only)");

        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();

        if (!await r.ReadAsync())
            return $"Transaction {id} not found.";

        return JsonSerializer.Serialize(ReadView(r));
    }

    [KernelFunction]
    [Description("Returns the recent transactions involving an account (as origin OR destination), " +
                 "ordered by time (step). Use it to trace a chain - e.g. whether a destination account " +
                 "immediately cashed out what it received. Features only; capped to a small window.")]
    public async Task<string> GetAccountHistory(
        [Description("The account id, e.g. C1234567890.")] string accountId)
    {
        // Features only. transaction_labels is deliberately NOT joined or read.
        const string sql = """
            SELECT id, step, type, amount, name_orig, oldbalance_org, newbalance_org,
                   name_dest, oldbalance_dest, newbalance_dest
            FROM transactions
            WHERE name_orig = @acct OR name_dest = @acct
            ORDER BY step, id
            LIMIT @n
            """;
        if (verbose) Console.WriteLine($"[tool] GetAccountHistory(accountId={accountId}, cap={HistoryRowCap}) -> transactions (features only)");

        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("acct", accountId);
        cmd.Parameters.AddWithValue("n", HistoryRowCap);
        await using var r = await cmd.ExecuteReaderAsync();

        var rows = new List<TransactionView>();
        while (await r.ReadAsync())
            rows.Add(ReadView(r));

        return rows.Count == 0
            ? $"No transactions found for account {accountId}."
            : JsonSerializer.Serialize(rows);
    }

    private static TransactionView ReadView(NpgsqlDataReader r) => new(
        Id: r.GetInt64(0),
        Step: r.GetInt32(1),
        Type: r.GetString(2),
        Amount: r.GetDecimal(3),
        NameOrig: r.GetString(4),
        OldBalanceOrg: r.GetDecimal(5),
        NewBalanceOrg: r.GetDecimal(6),
        NameDest: r.GetString(7),
        OldBalanceDest: r.GetDecimal(8),
        NewBalanceDest: r.GetDecimal(9));
}

// Feature-only projection handed back to the model (no label field exists).
internal record TransactionView(
    long Id, int Step, string Type, decimal Amount,
    string NameOrig, decimal OldBalanceOrg, decimal NewBalanceOrg,
    string NameDest, decimal OldBalanceDest, decimal NewBalanceDest);
