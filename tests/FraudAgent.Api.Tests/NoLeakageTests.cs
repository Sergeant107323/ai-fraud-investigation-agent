using System.Net;
using System.Reflection;
using FraudAgent.Api.Services;
using FraudAgent.Api.Tests.Fakes;
using Microsoft.SemanticKernel;
using L = FraudAgent.Api.Tests.Fakes.CannedOpenAIHandler;

namespace FraudAgent.Api.Tests;

// 2. NO-LEAKAGE, observed on the wire: SqlCapture records every statement Npgsql actually sends.
// The investigate path (both modes, with the agent's tools really executing) may touch only
// `transactions` (+ `playbook_chunks` for RAG); `transaction_labels` appears only on the truth path.
[Collection(ApiCollection.Name)]
public class NoLeakageTests(ApiFixture api)
{
    private const string Labels = "transaction_labels";

    [Theory]
    [InlineData("prompt")]
    [InlineData("rag")]
    public async Task Investigate_QueriesFeaturesOnly_NeverLabels(string mode)
    {
        // Drive every tool the mode exposes (prompt mode has no Playbook plugin).
        var script = new List<string>
        {
            L.ToolCall("Transactions", "GetTransaction", new { id = 3 }),
            L.ToolCall("Transactions", "GetAccountHistory", new { accountId = "C553264065" }),
        };
        if (mode == "rag")
            script.Add(L.ToolCall("Playbook", "SearchPlaybook", new { query = "transfer destination zero" }));
        script.Add(L.Report("Escalate", "canned", reason: "canned"));
        api.Llm.Reset();
        api.Llm.Script([.. script]);

        using var sql = new SqlCapture();
        var res = await api.CreateClient().PostAsync($"/api/transactions/3/investigate?mode={mode}", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.NotEmpty(sql.Statements);   // the capture really observed the tool queries
        Assert.DoesNotContain(sql.Statements, s => s.Contains(Labels, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(sql.Statements, s => s.Contains("is_fraud", StringComparison.OrdinalIgnoreCase));

        var allowed = mode == "rag" ? new[] { "transactions", "playbook_chunks" } : ["transactions"];
        Assert.Subset(allowed.ToHashSet(), sql.Tables.ToHashSet());
        Assert.Contains("transactions", sql.Tables);
        if (mode == "rag") Assert.Contains("playbook_chunks", sql.Tables);   // retrieval really ran
    }

    [Fact]
    public async Task TransactionList_QueriesFeaturesOnly_NeverLabels()
    {
        using var sql = new SqlCapture();
        var res = await api.CreateClient().GetAsync("/api/transactions?page=1&pageSize=5&flaggedOnly=true", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.NotEmpty(sql.Statements);
        Assert.DoesNotContain(sql.Statements, s => s.Contains(Labels, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Truth_IsTheOnlyPathThatReadsLabels()
    {
        using var sql = new SqlCapture();
        var res = await api.CreateClient().GetAsync("/api/transactions/3/truth", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal(["transaction_labels"], sql.Tables.ToArray());
        Assert.Equal("""{"transactionId":3,"isFraud":true}""", await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void TruthQueries_IsNotAnSkTool()
    {
        // Structural guard: the label reader exposes no [KernelFunction], so it cannot be
        // registered as an agent tool by accident.
        var kernelFunctions = typeof(TruthQueries)
            .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
            .Where(m => m.GetCustomAttribute<KernelFunctionAttribute>() is not null);
        Assert.Empty(kernelFunctions);
    }

    [Fact]
    public void InvestigationService_DoesNotDependOnTruthQueries()
    {
        // The investigate path cannot reach the label reader through DI.
        var ctorParams = typeof(InvestigationService).GetConstructors()
            .SelectMany(c => c.GetParameters()).Select(p => p.ParameterType);
        Assert.DoesNotContain(typeof(TruthQueries), ctorParams);
    }
}
