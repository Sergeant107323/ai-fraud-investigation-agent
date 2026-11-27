using FraudAgent.Api.Contracts;
using Npgsql;

namespace FraudAgent.Api.Services;

// GROUND TRUTH - the ONLY code in the API that reads transaction_labels.
// It serves the human (dashboard "agent vs reality" view) via TruthEndpoints and nothing else:
// it is not registered as a Semantic Kernel plugin, and InvestigationService never receives it.
// Keep it that way (design rule 1: no data leakage).
public sealed class TruthQueries(AgentSettings settings)
{
    public async Task<TruthResponse?> GetAsync(long id, CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(settings.ConnString);
        await conn.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "SELECT is_fraud FROM transaction_labels WHERE transaction_id = @id", conn);
        cmd.Parameters.AddWithValue("id", id);
        var result = await cmd.ExecuteScalarAsync(ct);
        return result is bool isFraud ? new TruthResponse(id, isFraud) : null;
    }
}
