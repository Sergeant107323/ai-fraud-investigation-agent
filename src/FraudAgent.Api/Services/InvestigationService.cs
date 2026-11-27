using System.Text.RegularExpressions;
using FraudAgent.Agent;
using FraudAgent.Agent.Domain;
using FraudAgent.Agent.Rag;
using FraudAgent.Api.Contracts;
using Microsoft.SemanticKernel.ChatCompletion;

namespace FraudAgent.Api.Services;

public enum InvestigationMode { Prompt, Rag }

// Runs the EXISTING investigation paths - no new agent logic here:
//   prompt -> exp2-grounded  (Experiments.Exp2Grounded appended to the system prompt)
//   rag    -> exp3-rag       (Experiments.RagInstruction + the SearchPlaybook tool)
// These are exactly the configurations the Step 6 evals measured, so the API serves the
// same agent the numbers describe. The Policy Gate is registered inside Investigator itself,
// so it is active on every request.
//
// Investigator keeps per-call state (the invoked-tools list), so one is built per request
// instead of being shared across concurrent requests.
//
// The chat model is injected (IChatCompletionService from DI: OpenAI in Program, a canned fake
// in tests), so the agent logic never depends on the vendor.
public sealed class InvestigationService(AgentSettings settings, PlaybookStore playbook, IChatCompletionService chat)
{
    public async Task<InvestigationResponse> InvestigateAsync(long id, InvestigationMode mode)
    {
        var investigator = mode switch
        {
            InvestigationMode.Prompt => new Investigator(chat, settings.ConnString,
                verbose: true, extraGuidance: Experiments.Exp2Grounded),
            InvestigationMode.Rag => new Investigator(chat, settings.ConnString,
                verbose: true, extraGuidance: Experiments.RagInstruction, playbook: playbook),
            _ => throw new ArgumentOutOfRangeException(nameof(mode)),
        };

        var result = await investigator.InvestigateAsync(id);
        return ToResponse(result, mode);
    }

    // Domain union -> flat wire DTO (the union stays on the domain side of this line).
    private static InvestigationResponse ToResponse(InvestigationResult result, InvestigationMode mode)
    {
        var r = result.Report;
        // Observability, not an agent change: ToolsInvoked is recorded by Investigator's existing
        // SK auto-function-invocation filter ("Plugin.Function" per actual call).
        var retrieved = mode == InvestigationMode.Rag
            && result.ToolsInvoked.Any(t => t.EndsWith(".SearchPlaybook", StringComparison.Ordinal));

        var (verdict, detail) = r.Verdict switch
        {
            Clear => ("Clear", (string?)null),
            Escalate e => ("Escalate", e.Reason),
            NeedsMoreInfo n => ("NeedsMoreInfo", n.Missing),
        };

        return new InvestigationResponse(
            TransactionId: r.TransactionId,
            Mode: mode == InvestigationMode.Rag ? "rag" : "prompt",
            Verdict: verdict,
            VerdictDetail: detail,
            Reasoning: r.Reasoning,
            Evidence: r.Evidence,
            PlaybookCitation: mode == InvestigationMode.Rag ? ExtractCitation(r) : null,
            PlaybookRetrieved: retrieved);
    }

    // The agent's structured output has no dedicated citation field (changing it would change
    // the measured exp3 agent), so the citation is the sentence in which the agent itself
    // references the playbook - first in reasoning, then in evidence. Null if it never does.
    private static readonly Regex Sentence = new(@"[^.!?]*\bplaybook\b[^.!?]*[.!?]?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string? ExtractCitation(CaseReport r)
    {
        foreach (var text in r.Evidence.Prepend(r.Reasoning))
        {
            var m = Sentence.Match(text ?? "");
            if (m.Success) return m.Value.Trim();
        }
        return null;
    }
}
