using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using FraudAgent.Agent.Domain;
using FraudAgent.Agent.Policy;
using FraudAgent.Agent.Rag;
using FraudAgent.Agent.Tools;

namespace FraudAgent.Agent;

// Reusable investigation: build the kernel once, then investigate any flagged id.
// Step 4 (one case) and Step 6 (the eval set) both go through this, so they measure the
// SAME agent. The model lives behind IChatCompletionService (swappable via config).
//
// The verdict union never crosses the SK/JSON boundary: the LLM emits a flat DTO, which
// this class maps into the domain `Verdict` union.
public sealed class Investigator
{
    private readonly Kernel _kernel;
    private readonly IChatCompletionService _chat;
    private readonly OpenAIPromptExecutionSettings _settings;
    private readonly InvocationLogger _logger;
    private readonly bool _verbose;
    private readonly string _systemPrompt;

    public Investigator(string model, string apiKey, string connString, bool verbose = true,
        string? extraGuidance = null, PlaybookStore? playbook = null)
        : this(b => b.AddOpenAIChatCompletion(modelId: model, apiKey: apiKey),
               connString, verbose, extraGuidance, playbook)
    {
    }

    // Additive overload: the caller supplies the chat model (the API's DI-registered service, or a
    // canned fake in tests). Same kernel, tools, Policy Gate and prompts as the constructor above -
    // only where the IChatCompletionService comes from differs.
    public Investigator(IChatCompletionService chat, string connString, bool verbose = true,
        string? extraGuidance = null, PlaybookStore? playbook = null)
        : this(b => b.Services.AddSingleton(chat), connString, verbose, extraGuidance, playbook)
    {
    }

    private Investigator(Action<IKernelBuilder> addChat, string connString, bool verbose,
        string? extraGuidance, PlaybookStore? playbook)
    {
        _verbose = verbose;
        // Baseline uses the unmodified prompt; experiments append a fixed hint (see Experiments).
        _systemPrompt = string.IsNullOrWhiteSpace(extraGuidance)
            ? BaseSystemPrompt
            : BaseSystemPrompt + "\n\n" + extraGuidance;

        var builder = Kernel.CreateBuilder();
        addChat(builder);
        builder.Plugins.AddFromObject(new TransactionTools(connString, verbose), "Transactions");
        // RAG: when a playbook store is supplied, expose the SearchPlaybook retrieval tool.
        if (playbook is not null)
            builder.Plugins.AddFromObject(new PlaybookSearchPlugin(playbook, verbose), "Playbook");
        // Console audit log: show POLICY ALLOW (Information) in verbose runs, only POLICY BLOCK
        // (Warning) in quiet eval runs so 50 cases do not spam.
        builder.Services.AddLogging(b => b
            .AddSimpleConsole(o => o.SingleLine = true)
            .SetMinimumLevel(verbose ? LogLevel.Information : LogLevel.Warning));
        _kernel = builder.Build();

        // POLICY GATE: every tool call passes the no-leakage allow-list filter (block + log).
        _kernel.FunctionInvocationFilters.Add(
            new NoLeakagePolicyFilter(_kernel.LoggerFactory.CreateLogger<NoLeakagePolicyFilter>()));

        _logger = new InvocationLogger(verbose);
        _kernel.AutoFunctionInvocationFilters.Add(_logger);

        _chat = _kernel.GetRequiredService<IChatCompletionService>();
        _settings = new OpenAIPromptExecutionSettings
        {
            FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(),
            ResponseFormat = typeof(CaseReportDto),   // OpenAI structured output -> reliable parse
            Temperature = 0,
            MaxTokens = 900,
        };
    }

    // BASELINE system prompt - unchanged from Step 4. No drain hint here on purpose
    // (the baseline must be the unmodified agent; the hint is appended only for experiment 1).
    private const string BaseSystemPrompt = """
        You are a fraud investigation analyst. A scoring layer has flagged one transaction as
        possibly suspicious. Investigate it like a human analyst and decide what to do.

        Tools (features only - you will never see any fraud label):
          - GetTransaction(id): the flagged transaction's details.
          - GetAccountHistory(accountId): recent transactions for an account, to trace the chain.

        Always call GetTransaction for the flagged id first. Then use GetAccountHistory on the
        origin and/or destination account to check the account-drain / money-mule takeover
        pattern: an origin account emptied in a single TRANSFER/CASH_OUT, with funds landing on a
        destination that quickly moves them onward (e.g. an immediate CASH_OUT of a similar amount).

        Base your verdict ONLY on facts you gathered via the tools. Choose:
          - Clear: looks benign / explainable.
          - Escalate: looks like fraud; put the concrete reason in "reason".
          - NeedsMoreInfo: you cannot decide; put what is missing in "missing".
        Put the concrete facts you relied on (balances, amounts, the chain) in "evidence".
        """;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<InvestigationResult> InvestigateAsync(long id)
    {
        _logger.Invoked.Clear();

        var history = new ChatHistory();
        history.AddSystemMessage(_systemPrompt);
        history.AddUserMessage(
            $"Investigate flagged transaction {id}. Use the tools to gather facts first, then produce the case report.");

        var answer = await _chat.GetChatMessageContentAsync(history, _settings, _kernel);

        var dto = JsonSerializer.Deserialize<CaseReportDto>(answer.Content ?? "{}", JsonOpts)
                  ?? throw new InvalidOperationException("Empty structured output from the model.");

        return new InvestigationResult(MapToDomain(id, dto), _logger.Invoked.ToArray());
    }

    private static CaseReport MapToDomain(long id, CaseReportDto d)
    {
        Verdict verdict = d.Decision switch
        {
            Decision.Clear => new Clear(),
            Decision.Escalate => new Escalate(Fallback(d.Reason, "(no reason given)")),
            Decision.NeedsMoreInfo => new NeedsMoreInfo(Fallback(d.Missing, "(unspecified)")),
            _ => new NeedsMoreInfo("unparseable decision"),
        };
        return new CaseReport(id, verdict, d.Reasoning, d.Evidence ?? []);

        static string Fallback(string? s, string dflt) => string.IsNullOrWhiteSpace(s) ? dflt : s;
    }
}

public record InvestigationResult(CaseReport Report, IReadOnlyList<string> ToolsInvoked);

// --- serialization boundary (flat DTO; NO union here) ---

[JsonConverter(typeof(JsonStringEnumConverter<Decision>))]
internal enum Decision { Clear, Escalate, NeedsMoreInfo }

internal sealed class CaseReportDto
{
    public Decision Decision { get; set; }
    public string Reasoning { get; set; } = "";
    public string[] Evidence { get; set; } = [];
    public string Reason { get; set; } = "";    // used when Decision = Escalate
    public string Missing { get; set; } = "";   // used when Decision = NeedsMoreInfo
}

// Logs each function SK auto-invokes - evidence of which tools the LLM actually called.
internal sealed class InvocationLogger(bool verbose) : IAutoFunctionInvocationFilter
{
    public readonly List<string> Invoked = [];

    public async Task OnAutoFunctionInvocationAsync(
        AutoFunctionInvocationContext context, Func<AutoFunctionInvocationContext, Task> next)
    {
        var name = $"{context.Function.PluginName}.{context.Function.Name}";
        Invoked.Add(name);
        if (verbose) Console.WriteLine($"[sk] auto-invoking {name}");
        await next(context);
    }
}
