using System.ComponentModel;
using Microsoft.SemanticKernel;

namespace FraudAgent.Agent.Rag;

// SK tool: lets the agent retrieve fraud-pattern guidance from the playbook (RAG).
// Returns knowledge text only - it never reads transactions or labels.
public sealed class PlaybookSearchPlugin(PlaybookStore store, bool verbose = true)
{
    [KernelFunction]
    [Description("Searches the fraud-pattern playbook for guidance relevant to the query " +
                 "(e.g. 'TRANSFER destination balances zero', 'is a lone cash-out suspicious'). " +
                 "Returns the most relevant playbook passages to ground your reasoning.")]
    public async Task<string> SearchPlaybook(
        [Description("What to look up, in a few words.")] string query)
    {
        var hits = await store.SearchAsync(query, k: 3);
        if (verbose) Console.WriteLine($"[tool] SearchPlaybook(\"{query}\") -> {hits.Count} chunks");
        if (hits.Count == 0) return "No playbook guidance found.";
        return string.Join("\n\n", hits.Select(h => $"[{h.Source}]\n{h.Content}"));
    }
}
