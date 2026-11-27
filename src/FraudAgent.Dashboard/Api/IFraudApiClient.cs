namespace FraudAgent.Dashboard.Api;

/// <summary>
/// Typed client for the Step 7 API contract. The UI depends only on this interface, so it
/// runs against <see cref="MockFraudApiClient"/> today and <see cref="HttpFraudApiClient"/>
/// once the backend is up (selected by <c>FraudApi:BaseUrl</c> in configuration).
/// </summary>
public interface IFraudApiClient
{
    /// <summary><c>GET /api/transactions?page=&amp;pageSize=&amp;flaggedOnly=</c></summary>
    Task<TransactionPage> GetTransactionsAsync(
        int page, int pageSize, bool flaggedOnly, CancellationToken ct = default);

    /// <summary><c>POST /api/transactions/{id}/investigate?mode=prompt|rag</c></summary>
    Task<InvestigationResult> InvestigateAsync(
        long id, InvestigationMode mode, CancellationToken ct = default);

    /// <summary><c>GET /api/transactions/{id}/truth</c> - UI-only, never fed to the agent.</summary>
    Task<TruthResult> GetTruthAsync(long id, CancellationToken ct = default);
}

/// <summary>Describes which backend the client is talking to (shown in the header).</summary>
public sealed record FraudApiSource(bool IsMock, string? BaseUrl)
{
    public string Label => IsMock ? "MOCK data" : $"API · {BaseUrl}";
}
