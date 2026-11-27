namespace FraudAgent.Api.Services;

// Resolved configuration shared by the API services. Secrets come from user-secrets
// (same UserSecretsId as FraudAgent.Agent) or env vars - never from the repo.
public sealed record AgentSettings(string Model, string ApiKey, string ConnString)
{
    public static AgentSettings FromConfiguration(IConfiguration config)
    {
        var apiKey = config["OpenAI:ApiKey"];
        var conn = config.GetConnectionString("FraudDb");
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(apiKey)) missing.Add("OpenAI:ApiKey");
        if (string.IsNullOrWhiteSpace(conn)) missing.Add("ConnectionStrings:FraudDb");
        if (missing.Count > 0)
            throw new InvalidOperationException("Missing configuration: " + string.Join(", ", missing));

        return new AgentSettings(config["OpenAI:Model"] ?? "gpt-4.1-mini", apiKey!, conn!);
    }
}
