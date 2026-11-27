using FraudAgent.Api.Services;

namespace FraudAgent.Api.Endpoints;

// Contract endpoint 3: ground truth for the HUMAN, kept in its own endpoint group/file.
// The agent never calls HTTP and has no tool for this; it exists only so the dashboard can
// put "agent verdict vs reality" side by side.
public static class TruthEndpoints
{
    public static IEndpointRouteBuilder MapTruthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/transactions/{id:long}/truth", async (long id, TruthQueries truth, CancellationToken ct) =>
                await truth.GetAsync(id, ct) is { } t
                    ? Results.Ok(t)
                    : Results.Problem($"No label for transaction {id}.", statusCode: StatusCodes.Status404NotFound))
            .WithTags("Truth (UI only)");
        return app;
    }
}
