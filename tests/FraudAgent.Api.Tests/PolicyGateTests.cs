using FraudAgent.Agent.Policy;
using FraudAgent.Api.Tests.Fakes;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;

namespace FraudAgent.Api.Tests;

// 1. POLICY GATE - the key test. The NoLeakagePolicyFilter is the defense-in-depth layer over
// the structural separation: even if a label-reading tool were ever registered on the kernel,
// invoking it must be blocked before its body runs, and the block must be audit-logged.
public class PolicyGateTests
{
    private static (Kernel Kernel, ListLogger<NoLeakagePolicyFilter> Log, Func<bool> LeakRan) BuildKernel()
    {
        var leakRan = false;
        var kernel = Kernel.CreateBuilder().Build();
        kernel.Plugins.AddFromFunctions("Probe",
        [
            // A deliberately-registered, NON-allow-listed tool that would read the label.
            KernelFunctionFactory.CreateFromMethod(() => { leakRan = true; return "is_fraud=true"; }, "GetFraudLabel"),
            // An allow-listed name (same name the real TransactionTools exposes).
            KernelFunctionFactory.CreateFromMethod(() => "features-only", "GetTransaction"),
        ]);

        var log = new ListLogger<NoLeakagePolicyFilter>();
        kernel.FunctionInvocationFilters.Add(new NoLeakagePolicyFilter(log));
        return (kernel, log, () => leakRan);
    }

    [Fact]
    public async Task NonAllowListedTool_IsBlocked_Throws_AndLogsBlock()
    {
        var (kernel, log, leakRan) = BuildKernel();

        var ex = await Assert.ThrowsAsync<PolicyViolationException>(
            () => kernel.InvokeAsync("Probe", "GetFraudLabel", cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains("GetFraudLabel", ex.Message);
        Assert.False(leakRan(), "the blocked tool's body must never execute");
        var entry = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("POLICY BLOCK: GetFraudLabel", entry.Message);
    }

    [Fact]
    public async Task AllowListedTool_Passes_AndLogsAllow()
    {
        var (kernel, log, _) = BuildKernel();

        var result = await kernel.InvokeAsync("Probe", "GetTransaction", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("features-only", result.GetValue<string>());
        var entry = Assert.Single(log.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("POLICY ALLOW: GetTransaction", entry.Message);
    }

    [Theory]
    [InlineData("GetTransaction", true)]
    [InlineData("GetAccountHistory", true)]
    [InlineData("SearchPlaybook", true)]
    [InlineData("GetLabel", false)]
    [InlineData("GetTruth", false)]
    [InlineData("RunSql", false)]
    public async Task AllowList_IsExactlyTheThreeAgentTools(string toolName, bool allowed)
    {
        var kernel = Kernel.CreateBuilder().Build();
        kernel.Plugins.AddFromFunctions("Probe", [KernelFunctionFactory.CreateFromMethod(() => "x", toolName)]);
        kernel.FunctionInvocationFilters.Add(new NoLeakagePolicyFilter(new ListLogger<NoLeakagePolicyFilter>()));

        var call = () => kernel.InvokeAsync("Probe", toolName, cancellationToken: TestContext.Current.CancellationToken);

        if (allowed) await call();
        else await Assert.ThrowsAsync<PolicyViolationException>(call);
    }
}
