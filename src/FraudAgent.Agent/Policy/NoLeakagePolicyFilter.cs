using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;

namespace FraudAgent.Agent.Policy;

// POLICY GATE - runs before EVERY tool call. Allow-list enforced; others blocked + logged.
// Defense-in-depth over the structural no-leakage separation (labels are not an agent tool):
// even if a label-reading tool were ever registered, the agent still could not invoke it.
// The allow/block log line is the audit trail (Observability).
public sealed class NoLeakagePolicyFilter(ILogger<NoLeakagePolicyFilter> log)
    : IFunctionInvocationFilter
{
    private static readonly HashSet<string> Allowed =
        ["GetTransaction", "GetAccountHistory", "SearchPlaybook"];

    public async Task OnFunctionInvocationAsync(
        FunctionInvocationContext context, Func<FunctionInvocationContext, Task> next)
    {
        var tool = context.Function.Name;
        if (!Allowed.Contains(tool))
        {
            log.LogWarning("POLICY BLOCK: {Tool}", tool);   // audit trail
            throw new PolicyViolationException($"Tool '{tool}' not permitted.");
        }
        log.LogInformation("POLICY ALLOW: {Tool}", tool);   // audit trail
        await next(context);
    }
}
