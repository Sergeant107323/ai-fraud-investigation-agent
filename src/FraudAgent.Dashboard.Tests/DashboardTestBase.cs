using AngleSharp.Dom;
using Bunit;
using FraudAgent.Dashboard.Api;
using FraudAgent.Dashboard.Components.Pages;
using Microsoft.Extensions.DependencyInjection;

namespace FraudAgent.Dashboard.Tests;

/// <summary>Renders the dashboard page over a <see cref="FakeFraudApiClient"/> and offers DOM helpers.</summary>
public abstract class DashboardTestBase : BunitContext
{
    protected const string PromptButton = "Investigate · prompt";
    protected const string RagButton = "Investigate · RAG";
    protected const string TruthButton = "Truth";

    protected FakeFraudApiClient Api { get; } = new();

    protected IRenderedComponent<Home> RenderDashboard()
    {
        Services.AddSingleton<IFraudApiClient>(Api);
        Services.AddSingleton(new FraudApiSource(IsMock: true, BaseUrl: null));
        return Render<Home>();
    }

    protected static IReadOnlyList<long> RowIds(IRenderedComponent<Home> cut) =>
        cut.FindAll("tr.tx-row").Select(r => long.Parse(r.QuerySelector("td")!.TextContent)).ToList();

    protected static string PagerText(IRenderedComponent<Home> cut) =>
        cut.Find(".pager-info").TextContent.Trim();

    protected static IElement Row(IRenderedComponent<Home> cut, long id) =>
        cut.FindAll("tr.tx-row").Single(r => r.QuerySelector("td")!.TextContent == id.ToString());

    protected static IElement RowButton(IRenderedComponent<Home> cut, long id, string text) =>
        Row(cut, id).QuerySelectorAll("button").Single(b => b.TextContent.Trim() == text);

    protected static void ClickRow(IRenderedComponent<Home> cut, long id, string text) =>
        RowButton(cut, id, text).Click();

    protected static void ClickPager(IRenderedComponent<Home> cut, string title) =>
        cut.Find($"button[title='{title}']").Click();

    /// <summary>The compare row right under the given transaction row.</summary>
    protected static IElement CompareRow(IRenderedComponent<Home> cut, long id)
    {
        var next = Row(cut, id).NextElementSibling;
        Assert.True(next is not null && next.ClassList.Contains("compare-row"),
            $"Expected a compare row under transaction {id}.");
        return next!;
    }

    /// <summary>Panels in order: [0] prompt, [1] RAG, [2] reality.</summary>
    protected static IElement Panel(IRenderedComponent<Home> cut, long id, int index) =>
        CompareRow(cut, id).QuerySelectorAll(".panel")[index];

    protected const int PromptPanel = 0, RagPanel = 1, TruthPanel = 2;
}
