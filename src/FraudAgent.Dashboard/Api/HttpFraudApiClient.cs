using System.Net.Http.Json;
using System.Text.Json;

namespace FraudAgent.Dashboard.Api;

/// <summary>Real implementation over HTTP. Base address is configured by DI (FraudApi:BaseUrl).</summary>
public sealed class HttpFraudApiClient(HttpClient http) : IFraudApiClient
{
    // Web defaults = camelCase property names, case-insensitive reads (the contract's JSON).
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<TransactionPage> GetTransactionsAsync(
        int page, int pageSize, bool flaggedOnly, CancellationToken ct = default)
    {
        var url = $"api/transactions?page={page}&pageSize={pageSize}&flaggedOnly={(flaggedOnly ? "true" : "false")}";
        return await http.GetFromJsonAsync<TransactionPage>(url, Json, ct)
               ?? throw new InvalidOperationException("Empty response from /api/transactions.");
    }

    public async Task<InvestigationResult> InvestigateAsync(
        long id, InvestigationMode mode, CancellationToken ct = default)
    {
        // The contract defines no request body; the id and mode travel in the URL.
        using var response = await http.PostAsync(
            $"api/transactions/{id}/investigate?mode={mode.ToWire()}", content: null, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InvestigationResult>(Json, ct)
               ?? throw new InvalidOperationException("Empty investigation response.");
    }

    public async Task<TruthResult> GetTruthAsync(long id, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<TruthResult>($"api/transactions/{id}/truth", Json, ct)
        ?? throw new InvalidOperationException("Empty truth response.");
}
