using System.Net;
using System.Text.Json;
using FraudAgent.Agent.Scoring;

namespace FraudAgent.Api.Tests;

// 3. CONTRACT SHAPE for GET /api/transactions (docs/STEP7_api_contract.md, frozen).
// Asserts on raw JSON so the exact camelCase wire names are what is tested, and compares
// against direct SQL over the same scorer predicate as the oracle.
[Collection(ApiCollection.Name)]
public class TransactionListContractTests(ApiFixture api)
{
    private static readonly string[] ItemFields =
    [
        "id", "step", "type", "amount",
        "nameOrig", "oldBalanceOrig", "newBalanceOrig",
        "nameDest", "oldBalanceDest", "newBalanceDest",
        "flagged",
    ];

    private async Task<JsonElement> GetPage(string query)
    {
        var res = await api.CreateClient().GetAsync("/api/transactions" + query, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement;
    }

    private static long[] Ids(JsonElement page) =>
        page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt64()).ToArray();

    [Fact]
    public async Task Page_HasExactContractShape_AndNoLabelField()
    {
        var page = await GetPage("?page=1&pageSize=5");

        Assert.Equal(["page", "pageSize", "total", "items"], page.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, page.GetProperty("page").GetInt32());
        Assert.Equal(5, page.GetProperty("pageSize").GetInt32());
        var items = page.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(5, items.Length);
        foreach (var item in items)
        {
            Assert.Equal(ItemFields, item.EnumerateObject().Select(p => p.Name));
            Assert.Equal(JsonValueKind.Number, item.GetProperty("amount").ValueKind);
            Assert.True(item.GetProperty("flagged").ValueKind is JsonValueKind.True or JsonValueKind.False);
        }
    }

    [Fact]
    public async Task Unfiltered_TotalIsFullCount_AndFlaggedMatchesScorer()
    {
        var page = await GetPage("?page=1&pageSize=50");

        Assert.Equal(await api.ScalarAsync<long>("SELECT COUNT(*) FROM transactions"),
            page.GetProperty("total").GetInt64());

        // `flagged` is exactly the scorer predicate, row by row.
        var expectedFlagged = (await api.IdsAsync($"""
            SELECT id FROM transactions WHERE id <= 50 AND {ScoringService.FlagPredicateSql} ORDER BY id
            """)).ToHashSet();
        foreach (var item in page.GetProperty("items").EnumerateArray())
            Assert.Equal(expectedFlagged.Contains(item.GetProperty("id").GetInt64()),
                item.GetProperty("flagged").GetBoolean());
    }

    [Fact]
    public async Task FlaggedOnly_ReturnsOnlyFlaggedRows_AndTotalIsFilteredCount()
    {
        var page = await GetPage("?page=1&pageSize=50&flaggedOnly=true");

        var items = page.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(50, items.Length);
        Assert.All(items, i => Assert.True(i.GetProperty("flagged").GetBoolean()));

        var filtered = await api.ScalarAsync<long>(
            $"SELECT COUNT(*) FROM transactions WHERE {ScoringService.FlagPredicateSql}");
        var all = await api.ScalarAsync<long>("SELECT COUNT(*) FROM transactions");
        Assert.Equal(filtered, page.GetProperty("total").GetInt64());
        Assert.True(filtered < all, "flagged total must be the filtered count, not the table size");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pagination_IsCorrectAndDeterministic(bool flaggedOnly)
    {
        var f = flaggedOnly ? "true" : "false";
        var where = flaggedOnly ? $"WHERE {ScoringService.FlagPredicateSql}" : "";

        var page2 = Ids(await GetPage($"?page=2&pageSize=7&flaggedOnly={f}"));
        var page3 = Ids(await GetPage($"?page=3&pageSize=7&flaggedOnly={f}"));
        var wide = Ids(await GetPage($"?page=1&pageSize=21&flaggedOnly={f}"));

        // page N = OFFSET (N-1)*pageSize under ORDER BY id (oracle: direct SQL).
        Assert.Equal(await api.IdsAsync($"SELECT id FROM transactions {where} ORDER BY id LIMIT 7 OFFSET 7"), page2);
        Assert.Equal(await api.IdsAsync($"SELECT id FROM transactions {where} ORDER BY id LIMIT 7 OFFSET 14"), page3);
        // Pages tile the ordered set with no gaps/overlap, ascending by id.
        Assert.Equal(wide[7..21], page2.Concat(page3));
        Assert.Equal(wide.Order(), wide);
        // Same request twice -> same rows.
        Assert.Equal(page2, Ids(await GetPage($"?page=2&pageSize=7&flaggedOnly={f}")));
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?pageSize=0")]
    [InlineData("?pageSize=201")]
    public async Task InvalidPaging_Is400(string query)
    {
        var res = await api.CreateClient().GetAsync("/api/transactions" + query, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}
