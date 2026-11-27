using FraudAgent.Agent.Rag;
using FraudAgent.Api.Services;
using FraudAgent.Api.Tests.Fakes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using Npgsql;

namespace FraudAgent.Api.Tests;

// In-process API host for the integration tests.
//  - LLM: the real SK OpenAI connector over CannedOpenAIHandler (no network, scripted replies).
//  - Embeddings: FakeEmbedder (no network).
//  - Database: the REAL local Postgres (docker-compose, PaySim loaded) - the contract and
//    no-leakage tests are about real SQL against the real schema. Connection string comes from
//    the API's user-secrets (Development) or env var ConnectionStrings__FraudDb.
//  - OpenAI:ApiKey is overridden with a dummy, so no real key is ever handed to a client.
// WebApplicationFactory<T> only needs a type from the API assembly; `Program` is ambiguous here
// (FraudAgent.Agent also declares one), so AgentSettings anchors it.
public sealed class ApiFixture : WebApplicationFactory<AgentSettings>
{
    public CannedOpenAIHandler Llm { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("OpenAI:ApiKey", "test-dummy-key-not-real");
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IChatCompletionService>();
            services.AddSingleton<IChatCompletionService>(_ =>
                new OpenAIChatCompletionService("gpt-4.1-mini", "test-dummy-key-not-real", httpClient: new HttpClient(Llm)));
            services.RemoveAll<IEmbedder>();
            services.AddSingleton<IEmbedder, FakeEmbedder>();
        });
    }

    public AgentSettings Settings => Services.GetRequiredService<AgentSettings>();

    // Test-side direct SQL (oracle for expected counts/ids). Features table only.
    public async Task<T> ScalarAsync<T>(string sql)
    {
        await using var conn = new NpgsqlConnection(Settings.ConnString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    public async Task<List<long>> IdsAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(Settings.ConnString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
        var ids = new List<long>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync()) ids.Add(r.GetInt64(0));
        return ids;
    }

    /// <summary>An id guaranteed not to exist in transactions.</summary>
    public Task<long> MissingIdAsync() => ScalarAsync<long>("SELECT COALESCE(MAX(id), 0) + 1000 FROM transactions");
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
