using Bunit;

namespace FraudAgent.Dashboard.Tests;

/// <summary>Table rendering, the flaggedOnly toggle and pagination.</summary>
public sealed class TableAndPagingTests : DashboardTestBase
{
    [Fact]
    public void Table_renders_rows_with_features_and_flagged_badge_only_on_flagged_rows()
    {
        var cut = RenderDashboard();
        cut.Find(".toggle input").Change(false); // show everything, flagged and not

        Assert.Equal(Enumerable.Range(1, 25).Select(i => (long)i), RowIds(cut));

        // Features are rendered (amount formatted, account names, balances).
        var row2 = Row(cut, 2);
        Assert.Contains("2,000.00", row2.TextContent);
        Assert.Contains("C002", row2.TextContent);
        Assert.Contains("C9002", row2.TextContent);

        // Badge appears exactly on the scorer-flagged (even) rows.
        Assert.NotNull(Row(cut, 2).QuerySelector(".badge-flagged"));
        Assert.Null(Row(cut, 1).QuerySelector(".badge-flagged"));
        Assert.Equal(12, cut.FindAll("tr.tx-row .badge-flagged").Count);
    }

    [Fact]
    public void Default_view_is_flagged_only_and_every_row_carries_the_badge()
    {
        var cut = RenderDashboard();

        Assert.True(cut.Find(".toggle input").HasAttribute("checked"));
        Assert.Equal(25, cut.FindAll("tr.tx-row").Count);
        Assert.Equal(25, cut.FindAll("tr.tx-row .badge-flagged").Count);
        Assert.Equal((1, 25, true), Api.PageRequests[^1]);
    }

    [Fact]
    public void FlaggedOnly_toggle_changes_the_row_set_and_resets_to_page_1()
    {
        var cut = RenderDashboard();
        ClickPager(cut, "Next page");
        Assert.StartsWith("Page 2 of 2", PagerText(cut));

        cut.Find(".toggle input").Change(false);

        Assert.StartsWith("Page 1 of 3", PagerText(cut));
        Assert.Contains("60 rows", PagerText(cut));
        Assert.Equal((1, 25, false), Api.PageRequests[^1]);
        Assert.Equal(Enumerable.Range(1, 25).Select(i => (long)i), RowIds(cut));

        cut.Find(".toggle input").Change(true);

        Assert.StartsWith("Page 1 of 2", PagerText(cut));
        Assert.Contains("30 rows", PagerText(cut));
        Assert.Equal((1, 25, true), Api.PageRequests[^1]);
        Assert.All(RowIds(cut), id => Assert.Equal(0, id % 2));
    }

    [Fact]
    public void Pager_moves_between_pages_and_disables_at_the_edges()
    {
        var cut = RenderDashboard();
        long[] page1 = [.. Enumerable.Range(1, 25).Select(i => (long)i * 2)];   // 2..50
        long[] page2 = [.. Enumerable.Range(26, 5).Select(i => (long)i * 2)];   // 52..60

        Assert.Equal(page1, RowIds(cut));
        Assert.True(cut.Find("button[title='Previous page']").HasAttribute("disabled"));
        Assert.True(cut.Find("button[title='First page']").HasAttribute("disabled"));

        ClickPager(cut, "Next page");
        Assert.Equal(page2, RowIds(cut));
        Assert.StartsWith("Page 2 of 2", PagerText(cut));
        Assert.True(cut.Find("button[title='Next page']").HasAttribute("disabled"));
        Assert.True(cut.Find("button[title='Last page']").HasAttribute("disabled"));

        ClickPager(cut, "Previous page");
        Assert.Equal(page1, RowIds(cut));

        ClickPager(cut, "Last page");
        Assert.Equal(page2, RowIds(cut));

        ClickPager(cut, "First page");
        Assert.Equal(page1, RowIds(cut));
        Assert.StartsWith("Page 1 of 2", PagerText(cut));
    }

    [Fact]
    public void Page_size_change_reloads_from_page_1_with_the_new_size()
    {
        var cut = RenderDashboard();
        ClickPager(cut, "Next page");

        cut.Find(".page-size select").Change("10");

        Assert.Equal((1, 10, true), Api.PageRequests[^1]);
        Assert.Equal(10, cut.FindAll("tr.tx-row").Count);
        Assert.StartsWith("Page 1 of 3", PagerText(cut));
    }
}
