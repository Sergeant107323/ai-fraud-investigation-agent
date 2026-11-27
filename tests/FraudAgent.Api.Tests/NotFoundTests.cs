using System.Net;

namespace FraudAgent.Api.Tests;

// 4. 404 for a missing id on investigate and truth - and an unknown id never reaches the model.
[Collection(ApiCollection.Name)]
public class NotFoundTests(ApiFixture api)
{
    [Theory]
    [InlineData("prompt")]
    [InlineData("rag")]
    public async Task Investigate_MissingId_Is404_WithoutCallingTheModel(string mode)
    {
        api.Llm.Reset();
        var missing = await api.MissingIdAsync();

        var res = await api.CreateClient().PostAsync($"/api/transactions/{missing}/investigate?mode={mode}", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Empty(api.Llm.Requests);   // no LLM spend for an id that does not exist
    }

    [Fact]
    public async Task Truth_MissingId_Is404()
    {
        var missing = await api.MissingIdAsync();

        var res = await api.CreateClient().GetAsync($"/api/transactions/{missing}/truth", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Investigate_UnknownMode_Is400_WithoutCallingTheModel()
    {
        api.Llm.Reset();

        var res = await api.CreateClient().PostAsync("/api/transactions/3/investigate?mode=bogus", null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Empty(api.Llm.Requests);
    }
}
