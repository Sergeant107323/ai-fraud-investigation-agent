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
using Testcontainers.PostgreSql;

namespace FraudAgent.Api.Tests;

// In-process API host for the integration tests.
//  - LLM: the real SK OpenAI connector over CannedOpenAIHandler (no network, scripted replies).
//  - Embeddings: FakeEmbedder (no network).
//  - Database (the contract and no-leakage tests are about real SQL against the real schema):
//      * DEFAULT: a throw-away Testcontainers pgvector/pgvector:pg16 container (the image of
//        docker-compose.yml), built from schema.sql + schema_rag.sql + the committed seed
//        (Seed/seed.sql, real PaySim rows). Needs only Docker - no local database, no PaySim CSV.
//        This is what CI runs. No named volumes: the container is disposed with the run, and the
//        Testcontainers resource reaper (Ryuk) removes it even if the run crashes.
//      * FALLBACK: if env var ConnectionStrings__FraudDb is set, that existing database is used
//        instead and no container is started (dev container - no Docker socket there - or the full
//        6.3M-row database on Windows). The tests only read from it.
//  - OpenAI:ApiKey is overridden with a dummy, so no real key is ever handed to a client.
// WebApplicationFactory<T> only needs a type from the API assembly; `Program` is ambiguous here
// (FraudAgent.Agent also declares one), so AgentSettings anchors it.
public sealed class ApiFixture : WebApplicationFactory<AgentSettings>, IAsyncLifetime
{
    // Same image as docker-compose.yml, so the tests run on the engine the app runs on.
    private const string PgImage = "pgvector/pgvector:pg16";

    private const string ExternalDbEnvVar = "ConnectionStrings__FraudDb";

    private PostgreSqlContainer? _pg;
    private string _connString = "";

    public CannedOpenAIHandler Llm { get; } = new();

    /// <summary>True when the tests run on the throw-away Testcontainers database (the CI default).</summary>
    public bool UsesTestcontainers => _pg is not null;

    // Runs once per test run (collection fixture), before the first test touches the host.
    public async ValueTask InitializeAsync()
    {
        var external = Environment.GetEnvironmentVariable(ExternalDbEnvVar);
        if (!string.IsNullOrWhiteSpace(external))
        {
            _connString = external;
        }
        else
        {
            _pg = new PostgreSqlBuilder(PgImage)
                .WithDatabase("fraud").WithUsername("fraud").WithPassword("fraud")
                .Build();
            await _pg.StartAsync();
            _connString = _pg.GetConnectionString();
            await RunSqlFileAsync("schema.sql");
            await RunSqlFileAsync("schema_rag.sql");
            await RunSqlFileAsync("seed.sql");
        }

        // Build the host now and prove the API talks to the database chosen above. Without this a
        // machine with user-secrets could silently run the tests against its own full database.
        var used = Services.GetRequiredService<AgentSettings>().ConnString;
        if (used != _connString)
            throw new InvalidOperationException(
                "The API host is not using the intended test database (another configuration source won). " +
                "Refusing to run the tests against an unintended database.");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_pg is not null) await _pg.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:FraudDb", _connString);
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

    // schema.sql / schema_rag.sql / seed.sql are copied next to the test assembly (see the csproj).
    private async Task RunSqlFileAsync(string fileName)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Sql", fileName));
        await using var conn = new NpgsqlConnection(_connString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn) { CommandTimeout = 120 };
        await cmd.ExecuteNonQueryAsync();
    }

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
