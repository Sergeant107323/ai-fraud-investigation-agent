// FraudAgent.Api - Minimal API over the existing scorer + Investigator (Step 7).
// Contract: docs/STEP7_api_contract.md (FROZEN). Run: dotnet run --project src/FraudAgent.Api
//
//   GET  /api/transactions?page=&pageSize=&flaggedOnly=   features + scorer `flagged` badge
//   POST /api/transactions/{id}/investigate?mode=prompt|rag  exp2 / exp3 agent paths
//   GET  /api/transactions/{id}/truth                     label, UI-only (TruthEndpoints)

using FraudAgent.Agent.Rag;
using FraudAgent.Api.Endpoints;
using FraudAgent.Api.Services;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

var builder = WebApplication.CreateBuilder(args);

// Fail fast on missing secrets (user-secrets in Development, env vars elsewhere).
var settings = AgentSettings.FromConfiguration(builder.Configuration);
builder.Services.AddSingleton(settings);
builder.Services.AddSingleton<IEmbedder>(_ => new OpenAIEmbedder(settings.ApiKey));
builder.Services.AddSingleton(sp => new PlaybookStore(settings.ConnString, sp.GetRequiredService<IEmbedder>()));
// The model behind IChatCompletionService (swap vendor/model here; tests replace it with a fake).
builder.Services.AddSingleton<IChatCompletionService>(_ =>
    new OpenAIChatCompletionService(settings.Model, settings.ApiKey));
builder.Services.AddSingleton<TransactionQueries>();
builder.Services.AddSingleton<InvestigationService>();
builder.Services.AddSingleton<TruthQueries>();   // used ONLY by TruthEndpoints

// camelCase JSON is the Minimal API default (JsonSerializerDefaults.Web) - matches the contract.

// CORS for the Blazor dashboard: configured origins, plus any localhost port in Development
// (Blazor dev ports are assigned per project, so pinning one would be brittle).
const string UiCors = "ui";
var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
var isDev = builder.Environment.IsDevelopment();
builder.Services.AddCors(o => o.AddPolicy(UiCors, p => p
    .SetIsOriginAllowed(origin =>
        origins.Contains(origin, StringComparer.OrdinalIgnoreCase)
        || (isDev && Uri.TryCreate(origin, UriKind.Absolute, out var u) && u.IsLoopback))
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();
app.UseCors(UiCors);

app.MapTransactionEndpoints();
app.MapTruthEndpoints();

app.Run();
