using System.Net;
using System.Text.Json;
using FraudAgent.Agent;
using L = FraudAgent.Api.Tests.Fakes.CannedOpenAIHandler;

namespace FraudAgent.Api.Tests;

// 5. VERDICT MAPPING: the model's flat structured output -> domain Verdict union -> flat wire
// DTO, plus `playbookRetrieved` (observed from the SK invocation log) and `playbookCitation`.
// The canned model really drives SK's tool loop, so the tools execute against Postgres.
[Collection(ApiCollection.Name)]
public class InvestigationMappingTests(ApiFixture api)
{
    private static readonly string[] ResponseFields =
    [
        "transactionId", "mode", "verdict", "verdictDetail", "reasoning", "evidence",
        "playbookCitation", "playbookRetrieved",
    ];

    private async Task<JsonElement> Investigate(string mode, params string[] script)
    {
        api.Llm.Reset();
        api.Llm.Script(script);
        var res = await api.CreateClient().PostAsync($"/api/transactions/3/investigate?mode={mode}", null, TestContext.Current.CancellationToken);
        var body = await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement;
    }

    [Fact]
    public async Task Escalate_MapsToVerdictEscalate_WithDetail_AndExactShape()
    {
        var r = await Investigate("prompt",
            L.ToolCall("Transactions", "GetTransaction", new { id = 3 }),
            L.Report("Escalate", "Origin drained, destination off-book.",
                evidence: ["amount == oldBalanceOrig", "dest balances == 0"],
                reason: "Full account drain with off-book destination"));

        Assert.Equal(ResponseFields, r.EnumerateObject().Select(p => p.Name));
        Assert.Equal(3, r.GetProperty("transactionId").GetInt64());
        Assert.Equal("prompt", r.GetProperty("mode").GetString());
        Assert.Equal("Escalate", r.GetProperty("verdict").GetString());
        Assert.Equal("Full account drain with off-book destination", r.GetProperty("verdictDetail").GetString());
        Assert.Equal("Origin drained, destination off-book.", r.GetProperty("reasoning").GetString());
        Assert.Equal(["amount == oldBalanceOrig", "dest balances == 0"],
            r.GetProperty("evidence").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(JsonValueKind.Null, r.GetProperty("playbookCitation").ValueKind);
        Assert.False(r.GetProperty("playbookRetrieved").GetBoolean());

        // The tool really ran: its features-only result was sent back to the model.
        Assert.Contains(api.Llm.Requests, req => req.Contains("C1305486145"));
    }

    [Fact]
    public async Task Clear_MapsToVerdictClear_WithNullDetail()
    {
        var r = await Investigate("prompt",
            L.Report("Clear", "Destination booked the funds.", reason: "ignored for Clear"));

        Assert.Equal("Clear", r.GetProperty("verdict").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("verdictDetail").ValueKind);
    }

    [Fact]
    public async Task NeedsMoreInfo_MapsToVerdictNeedsMoreInfo_WithMissingAsDetail()
    {
        var r = await Investigate("prompt",
            L.Report("NeedsMoreInfo", "Ambiguous.", missing: "destination account history"));

        Assert.Equal("NeedsMoreInfo", r.GetProperty("verdict").GetString());
        Assert.Equal("destination account history", r.GetProperty("verdictDetail").GetString());
    }

    [Fact]
    public async Task Rag_WhenSearchPlaybookInvoked_PlaybookRetrievedTrue_AndCitationExtracted()
    {
        var r = await Investigate("rag",
            L.ToolCall("Transactions", "GetTransaction", new { id = 3 }),
            L.ToolCall("Playbook", "SearchPlaybook", new { query = "TRANSFER destination balances zero" }),
            L.Report("Escalate",
                "Origin emptied in one TRANSFER. According to the fraud playbook, this is an account-takeover signature. Escalating.",
                reason: "off-book transfer"));

        Assert.Equal("rag", r.GetProperty("mode").GetString());
        Assert.True(r.GetProperty("playbookRetrieved").GetBoolean());
        Assert.Equal("According to the fraud playbook, this is an account-takeover signature.",
            r.GetProperty("playbookCitation").GetString());
        // Real retrieval result (a playbook chunk from pgvector) went back to the model.
        Assert.Contains(api.Llm.Requests, req => req.Contains(".md]"));
    }

    [Fact]
    public async Task Rag_WithoutSearchPlaybook_PlaybookRetrievedFalse_AndCitationNull()
    {
        var r = await Investigate("rag",
            L.ToolCall("Transactions", "GetTransaction", new { id = 3 }),
            L.Report("Escalate", "Drained origin.", reason: "drain"));

        Assert.False(r.GetProperty("playbookRetrieved").GetBoolean());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("playbookCitation").ValueKind);
    }

    [Fact]
    public async Task Prompt_EvenIfModelMentionsPlaybook_PlaybookFieldsStayEmpty()
    {
        var r = await Investigate("prompt",
            L.Report("Escalate", "According to the fraud playbook, this is bad.", reason: "x"));

        Assert.False(r.GetProperty("playbookRetrieved").GetBoolean());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("playbookCitation").ValueKind);
    }

    [Theory]
    [InlineData("prompt")]
    [InlineData("rag")]
    public async Task Mode_SelectsTheEvaluatedExperimentPath(string mode)
    {
        await Investigate(mode, L.Report("Clear", "ok"));

        // System prompt = baseline + the exact experiment text the evals measured.
        var first = api.Llm.Requests[0];
        var expected = mode == "rag" ? Experiments.RagInstruction : Experiments.Exp2Grounded;
        var other = mode == "rag" ? Experiments.Exp2Grounded : Experiments.RagInstruction;
        var firstLine = expected.Trim().Split('\n')[0].Trim();
        var otherLine = other.Trim().Split('\n')[0].Trim();
        Assert.Contains(JsonEncodedText.Encode(firstLine).ToString(), first);
        Assert.DoesNotContain(JsonEncodedText.Encode(otherLine).ToString(), first);
        // RAG exposes the SearchPlaybook tool to the model; prompt mode does not.
        Assert.Equal(mode == "rag", first.Contains("Playbook-SearchPlaybook"));
    }
}
