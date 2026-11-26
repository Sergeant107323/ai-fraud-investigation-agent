// FraudAgent.Agent - entry point.
//   (no args)        -> Step 4 demo: flag ONE suspicious tx and investigate it.
//   eval [perClass]  -> Step 6 baseline eval over a fixed, balanced flagged set (default 25/25).
//   exp1 [perClass]  -> same eval set, but with the drain-signature hint in the prompt.
//   exp2 [perClass]  -> same eval set, with the EDA-grounded type-aware hint in the prompt.
//   rag-ingest       -> Step 5: embed the playbook (docs/playbook) into pgvector.
//   exp3-rag [n]     -> same eval set; knowledge comes from the playbook via retrieval (RAG).
//
// The model lives behind IChatCompletionService (OpenAI connector from config, swappable).
// No-leakage: the agent's tools read `transactions` only; labels are an eval-only concern.
//
// Config keys:
//   OpenAI:ApiKey             - user-secrets (dev) / env var (CI)   [secret]
//   OpenAI:Model              - appsettings.json, swappable (default gpt-4.1-mini)
//   ConnectionStrings:FraudDb - Postgres connection string          [secret]

using Microsoft.Extensions.Configuration;
using FraudAgent.Agent;
using FraudAgent.Agent.Domain;
using FraudAgent.Agent.Eval;
using FraudAgent.Agent.Rag;
using FraudAgent.Agent.Scoring;

var config = new ConfigurationBuilder()
    .SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json", optional: false)
    .AddUserSecrets<Program>()
    .AddEnvironmentVariables()
    .Build();

var apiKey = config["OpenAI:ApiKey"];
var model = config["OpenAI:Model"] ?? "gpt-4.1-mini";
var connString = config.GetConnectionString("FraudDb");

var missing = new List<string>();
if (string.IsNullOrWhiteSpace(apiKey)) missing.Add("OpenAI:ApiKey");
if (string.IsNullOrWhiteSpace(connString)) missing.Add("ConnectionStrings:FraudDb");
if (missing.Count > 0)
{
    Console.Error.WriteLine("Missing configuration: " + string.Join(", ", missing));
    return 1;
}
Console.WriteLine($"Config OK: model={model}, db host={ParseHost(connString!)}");

// --- eval modes: Step 6 baseline + experiments (same frozen set, only the prompt changes) ---
if (args.Length > 0 && args[0].Equals("eval", StringComparison.OrdinalIgnoreCase))
{
    var perClass = args.Length > 1 && int.TryParse(args[1], out var p) && p > 0 ? p : 25;
    return await EvalHarness.RunAsync(model, apiKey!, connString!, perClass, tag: "baseline", extraGuidance: null);
}
if (args.Length > 0 && args[0].Equals("exp1", StringComparison.OrdinalIgnoreCase))
{
    var perClass = args.Length > 1 && int.TryParse(args[1], out var p) && p > 0 ? p : 25;
    return await EvalHarness.RunAsync(model, apiKey!, connString!, perClass, tag: "exp1-drain-hint", extraGuidance: Experiments.Exp1DrainHint);
}
if (args.Length > 0 && args[0].Equals("exp2", StringComparison.OrdinalIgnoreCase))
{
    var perClass = args.Length > 1 && int.TryParse(args[1], out var p) && p > 0 ? p : 25;
    return await EvalHarness.RunAsync(model, apiKey!, connString!, perClass, tag: "exp2-grounded", extraGuidance: Experiments.Exp2Grounded);
}
// --- Step 5 RAG: ingest the playbook into pgvector ---
if (args.Length > 0 && args[0].Equals("rag-ingest", StringComparison.OrdinalIgnoreCase))
{
    var dir = Path.Combine(Directory.GetCurrentDirectory(), "docs", "playbook");
    var store = new PlaybookStore(connString!, new OpenAIEmbedder(apiKey!));
    var count = await store.IngestAsync(dir);
    Console.WriteLine($"Ingested {count} playbook chunks from {dir} into pgvector.");
    return 0;
}
// --- Step 5 RAG: ad-hoc retrieval check (rag-search <query>) ---
if (args.Length > 0 && args[0].Equals("rag-search", StringComparison.OrdinalIgnoreCase))
{
    var query = args.Length > 1 ? string.Join(' ', args[1..]) : "transfer destination balances zero";
    var store = new PlaybookStore(connString!, new OpenAIEmbedder(apiKey!));
    foreach (var h in await store.SearchAsync(query, k: 3))
        Console.WriteLine($"  {h.Score:F3}  {h.Source}");
    return 0;
}
// --- Step 5 RAG: verbose single-case demo (proves the agent calls SearchPlaybook) ---
if (args.Length > 0 && args[0].Equals("rag-demo", StringComparison.OrdinalIgnoreCase))
{
    var store = new PlaybookStore(connString!, new OpenAIEmbedder(apiKey!));
    var scorer2 = new ScoringService(connString!);
    var fid = await scorer2.FlagOneSuspiciousAsync();
    if (fid is null) { Console.Error.WriteLine("Nothing flagged."); return 1; }
    var investigatorRag = new Investigator(model, apiKey!, connString!, verbose: true,
        extraGuidance: Experiments.RagInstruction, playbook: store);
    Console.WriteLine($"\n--- RAG investigation of flagged id={fid} ---");
    var res = await investigatorRag.InvestigateAsync(fid.Value);
    Console.WriteLine($"\nVerdict reasoning: {res.Report.Reasoning}");
    Console.WriteLine("Tools invoked by the LLM: " + string.Join(", ", res.ToolsInvoked));
    return 0;
}
// --- Step 5 RAG eval: knowledge retrieved from the playbook, not hardcoded ---
if (args.Length > 0 && args[0].Equals("exp3-rag", StringComparison.OrdinalIgnoreCase))
{
    var perClass = args.Length > 1 && int.TryParse(args[1], out var p) && p > 0 ? p : 25;
    var store = new PlaybookStore(connString!, new OpenAIEmbedder(apiKey!));
    return await EvalHarness.RunAsync(model, apiKey!, connString!, perClass,
        tag: "exp3-rag", extraGuidance: Experiments.RagInstruction, playbook: store);
}

// --- default: Step 4 single-case demo ---
var scorer = new ScoringService(connString!);
var flaggedId = await scorer.FlagOneSuspiciousAsync();
if (flaggedId is null)
{
    Console.Error.WriteLine("Scoring layer flagged nothing.");
    return 1;
}
Console.WriteLine($"[scoring] flagged transaction id={flaggedId} (account-drain heuristic; no labels read)");

Console.WriteLine("\n--- investigation ---");
var investigator = new Investigator(model, apiKey!, connString!);
var result = await investigator.InvestigateAsync(flaggedId.Value);

PrintReport(result.Report);
Console.WriteLine();
Console.WriteLine("Tools invoked by the LLM: " +
    (result.ToolsInvoked.Count > 0 ? string.Join(", ", result.ToolsInvoked) : "(none)"));
return 0;

// --- helpers ---

static void PrintReport(CaseReport r)
{
    // Pattern-match the domain union to render the verdict.
    string verdict = r.Verdict switch
    {
        Clear => "CLEAR - no action needed",
        Escalate e => $"ESCALATE - {e.Reason}",
        NeedsMoreInfo n => $"NEEDS MORE INFO - {n.Missing}",
    };

    Console.WriteLine("\n========== CASE REPORT ==========");
    Console.WriteLine($"Transaction : {r.TransactionId}");
    Console.WriteLine($"Verdict     : {verdict}");
    Console.WriteLine($"Reasoning   : {r.Reasoning}");
    Console.WriteLine("Evidence    :");
    foreach (var e in r.Evidence)
        Console.WriteLine($"  - {e}");
    Console.WriteLine("=================================");
}

static string ParseHost(string cs)
{
    foreach (var part in cs.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var kv = part.Split('=', 2);
        if (kv.Length == 2 && kv[0].Trim().Equals("Host", StringComparison.OrdinalIgnoreCase))
            return kv[1].Trim();
    }
    return "(not found)";
}

// Named partial so AddUserSecrets<Program>() has a type in this assembly to anchor to.
public partial class Program { }
