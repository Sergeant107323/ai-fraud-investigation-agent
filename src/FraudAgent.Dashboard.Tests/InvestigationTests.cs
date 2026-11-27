using Bunit;
using FraudAgent.Dashboard.Api;

namespace FraudAgent.Dashboard.Tests;

/// <summary>Investigate buttons, the truth reveal, agent-vs-reality scoring and state persistence.</summary>
public sealed class InvestigationTests : DashboardTestBase
{
    [Fact]
    public void Prompt_investigation_shows_spinner_then_verdict_detail_reasoning_and_evidence_without_citation()
    {
        Api.HoldInvestigations = true;
        var cut = RenderDashboard();

        ClickRow(cut, 2, PromptButton);

        // While the agent runs: spinner in the prompt panel, button disabled.
        var running = Panel(cut, 2, PromptPanel);
        Assert.NotNull(running.QuerySelector(".spinner"));
        Assert.Contains("Investigating", running.TextContent);
        Assert.True(RowButton(cut, 2, PromptButton).HasAttribute("disabled"));

        Api.ReleaseInvestigations();

        cut.WaitForAssertion(() => Assert.Null(Panel(cut, 2, PromptPanel).QuerySelector(".spinner")));
        var panel = Panel(cut, 2, PromptPanel);
        Assert.Equal("Escalate", panel.QuerySelector(".badge-escalate")!.TextContent.Trim());
        Assert.Equal("Full account drain with off-book destination", panel.QuerySelector(".verdict-detail")!.TextContent);
        Assert.Equal("Origin drained in a single TRANSFER.", panel.QuerySelector(".reasoning")!.TextContent);
        Assert.Equal(
            ["amount == oldBalanceOrig", "newBalanceOrig == 0"],
            panel.QuerySelectorAll(".evidence li").Select(li => li.TextContent.Trim()));
        Assert.Null(panel.QuerySelector(".citation"));
        Assert.Null(panel.QuerySelector(".badge-retrieved"));
        Assert.False(RowButton(cut, 2, PromptButton).HasAttribute("disabled"));
    }

    [Fact]
    public void Rag_investigation_shows_spinner_then_citation_and_playbook_retrieved_badge()
    {
        Api.HoldInvestigations = true;
        var cut = RenderDashboard();

        ClickRow(cut, 2, RagButton);
        Assert.NotNull(Panel(cut, 2, RagPanel).QuerySelector(".spinner"));

        Api.ReleaseInvestigations();

        cut.WaitForAssertion(() => Assert.NotNull(Panel(cut, 2, RagPanel).QuerySelector(".citation")));
        var panel = Panel(cut, 2, RagPanel);
        Assert.Equal("Escalate", panel.QuerySelector(".badge-escalate")!.TextContent.Trim());
        Assert.Equal("Origin drained; destination balances stay zero.", panel.QuerySelector(".reasoning")!.TextContent);
        Assert.Equal(2, panel.QuerySelectorAll(".evidence li").Length);
        Assert.Equal("According to the fraud playbook, this is an account-takeover signature",
            panel.QuerySelector(".citation")!.TextContent);
        Assert.NotNull(panel.QuerySelector(".badge-retrieved"));
    }

    [Fact]
    public void Rag_with_null_citation_hides_citation_but_still_shows_retrieved_badge()
    {
        Api.Investigator = (id, mode) => FakeFraudApiClient.DefaultResult(id, mode) with { PlaybookCitation = null };
        var cut = RenderDashboard();

        ClickRow(cut, 2, RagButton);

        var panel = Panel(cut, 2, RagPanel);
        Assert.Null(panel.QuerySelector(".citation"));
        Assert.NotNull(panel.QuerySelector(".badge-retrieved"));
    }

    [Fact]
    public void Clear_verdict_with_null_detail_renders_without_detail_line()
    {
        Api.Investigator = (id, _) => new InvestigationResult(
            id, "rag", Verdict.Clear, VerdictDetail: null, "Nothing suspicious.", [],
            PlaybookCitation: null, PlaybookRetrieved: false);
        var cut = RenderDashboard();

        ClickRow(cut, 2, RagButton);

        var panel = Panel(cut, 2, RagPanel);
        Assert.Equal("Clear", panel.QuerySelector(".badge-clear")!.TextContent.Trim());
        Assert.Null(panel.QuerySelector(".verdict-detail"));
        Assert.Null(panel.QuerySelector(".evidence"));
        Assert.Null(panel.QuerySelector(".badge-retrieved"));
    }

    [Fact]
    public void Truth_reveals_fraud_or_legit_badge()
    {
        Api.Labels[2] = true;
        Api.Labels[4] = false;
        var cut = RenderDashboard();

        ClickRow(cut, 2, TruthButton);
        ClickRow(cut, 4, TruthButton);

        Assert.Equal("FRAUD", Panel(cut, 2, TruthPanel).QuerySelector(".badge-truth-fraud")!.TextContent.Trim());
        Assert.Null(Panel(cut, 2, TruthPanel).QuerySelector(".badge-truth-legit"));
        Assert.Equal("LEGIT", Panel(cut, 4, TruthPanel).QuerySelector(".badge-truth-legit")!.TextContent.Trim());
        Assert.Null(Panel(cut, 4, TruthPanel).QuerySelector(".badge-truth-fraud"));
    }

    [Theory]
    [InlineData(true, Verdict.Escalate, "✓ caught fraud", "ok")]
    [InlineData(true, Verdict.Clear, "✗ missed fraud", "miss")]
    [InlineData(true, Verdict.NeedsMoreInfo, "✗ missed fraud", "miss")]
    [InlineData(false, Verdict.Escalate, "✗ false alarm", "miss")]
    [InlineData(false, Verdict.Clear, "✓ correctly cleared", "ok")]
    [InlineData(false, Verdict.NeedsMoreInfo, "✓ correctly cleared", "ok")]
    public void Once_truth_is_shown_each_verdict_is_scored_with_escalate_meaning_fraud(
        bool isFraud, Verdict verdict, string expected, string cssClass)
    {
        Api.Labels[2] = isFraud;
        Api.Investigator = (id, mode) => FakeFraudApiClient.DefaultResult(id, mode) with { Verdict = verdict };
        var cut = RenderDashboard();

        ClickRow(cut, 2, PromptButton);
        Assert.Null(Panel(cut, 2, PromptPanel).QuerySelector(".outcome")); // not scored before truth

        ClickRow(cut, 2, TruthButton);

        var outcome = Panel(cut, 2, PromptPanel).QuerySelector(".outcome")!;
        Assert.Equal(expected, outcome.TextContent.Trim());
        Assert.True(outcome.ClassList.Contains(cssClass));
    }

    [Fact]
    public void Prompt_and_rag_are_scored_independently_side_by_side()
    {
        Api.Labels[2] = true;
        Api.Investigator = (id, mode) => FakeFraudApiClient.DefaultResult(id, mode) with
        {
            Verdict = mode == InvestigationMode.Rag ? Verdict.Escalate : Verdict.Clear,
        };
        var cut = RenderDashboard();

        ClickRow(cut, 2, PromptButton);
        ClickRow(cut, 2, RagButton);
        ClickRow(cut, 2, TruthButton);

        Assert.Equal(3, CompareRow(cut, 2).QuerySelectorAll(".panel").Length);
        Assert.Equal("✗ missed fraud", Panel(cut, 2, PromptPanel).QuerySelector(".outcome")!.TextContent.Trim());
        Assert.Equal("✓ caught fraud", Panel(cut, 2, RagPanel).QuerySelector(".outcome")!.TextContent.Trim());
    }

    [Fact]
    public void Results_persist_across_page_navigation_without_refetching()
    {
        Api.Labels[2] = true;
        var cut = RenderDashboard();
        ClickRow(cut, 2, PromptButton);
        ClickRow(cut, 2, TruthButton);

        ClickPager(cut, "Next page");
        Assert.DoesNotContain(2L, RowIds(cut));
        Assert.Empty(cut.FindAll(".compare-row"));

        ClickPager(cut, "Previous page");

        var panel = Panel(cut, 2, PromptPanel);
        Assert.Equal("Escalate", panel.QuerySelector(".badge-escalate")!.TextContent.Trim());
        Assert.Equal("✓ caught fraud", panel.QuerySelector(".outcome")!.TextContent.Trim());
        Assert.NotNull(Panel(cut, 2, TruthPanel).QuerySelector(".badge-truth-fraud"));
        Assert.Single(Api.InvestigateCalls); // restored from state, not re-investigated
    }
}
