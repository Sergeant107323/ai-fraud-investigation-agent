using FraudAgent.Api.Contracts;
using FraudAgent.Api.Services;

namespace FraudAgent.Api.Endpoints;

// Contract endpoints 1 + 2: features-only listing and agent investigation.
// Nothing in this group touches transaction_labels - truth lives in TruthEndpoints.
public static class TransactionEndpoints
{
    private const int MaxPageSize = 200;

    public static IEndpointRouteBuilder MapTransactionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/transactions").WithTags("Transactions");

        group.MapGet("/", async (TransactionQueries q, CancellationToken ct,
            int page = 1, int pageSize = 50, bool flaggedOnly = false) =>
        {
            if (page < 1 || pageSize < 1 || pageSize > MaxPageSize)
                return Results.Problem($"page must be >= 1 and pageSize in 1..{MaxPageSize}.",
                    statusCode: StatusCodes.Status400BadRequest);
            return Results.Ok(await q.GetPageAsync(page, pageSize, flaggedOnly, ct));
        });

        group.MapPost("/{id:long}/investigate", async (long id, string? mode,
            TransactionQueries q, InvestigationService investigations, CancellationToken ct) =>
        {
            InvestigationMode? m = mode?.ToLowerInvariant() switch
            {
                "prompt" => InvestigationMode.Prompt,
                "rag" => InvestigationMode.Rag,
                _ => null,
            };
            if (m is null)
                return Results.Problem("mode must be 'prompt' or 'rag'.", statusCode: StatusCodes.Status400BadRequest);
            if (!await q.ExistsAsync(id, ct))
                return Results.Problem($"Transaction {id} not found.", statusCode: StatusCodes.Status404NotFound);

            InvestigationResponse result = await investigations.InvestigateAsync(id, m.Value);
            return Results.Ok(result);
        });

        return app;
    }
}
