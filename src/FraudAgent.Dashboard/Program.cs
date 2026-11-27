using System.Globalization;
using FraudAgent.Dashboard.Api;
using FraudAgent.Dashboard.Components;

// Fixed display culture so amounts render the same on every machine (1,234.56).
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture =
    CultureInfo.GetCultureInfo("en-US");

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Backend selection: FraudApi:BaseUrl empty -> in-memory mock; set -> real API over HTTP.
// Flip with appsettings, an env var (FraudApi__BaseUrl=http://localhost:5080/) or
// `dotnet run -- --FraudApi:BaseUrl=http://localhost:5080/`.
var baseUrl = builder.Configuration["FraudApi:BaseUrl"];
if (string.IsNullOrWhiteSpace(baseUrl))
{
    builder.Services.AddSingleton<IFraudApiClient, MockFraudApiClient>();
    builder.Services.AddSingleton(new FraudApiSource(IsMock: true, BaseUrl: null));
}
else
{
    builder.Services.AddHttpClient<IFraudApiClient, HttpFraudApiClient>(http =>
    {
        http.BaseAddress = new Uri(baseUrl.EndsWith('/') ? baseUrl : baseUrl + "/");
        // Investigations are synchronous LLM + tool loops; allow them time to finish.
        http.Timeout = TimeSpan.FromMinutes(3);
    });
    builder.Services.AddSingleton(new FraudApiSource(IsMock: false, BaseUrl: baseUrl));
}

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
