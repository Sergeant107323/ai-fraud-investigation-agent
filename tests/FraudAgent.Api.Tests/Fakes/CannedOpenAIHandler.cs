using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FraudAgent.Api.Tests.Fakes;

// Fake OpenAI transport: every chat-completions request is answered from a scripted queue -
// NOTHING leaves the process. It is plugged into the real SK OpenAIChatCompletionService so
// the code under test (SK's auto function-calling loop, the Policy Gate filter, the invocation
// logger behind `playbookRetrieved`) runs for real; only the model's replies are canned.
public sealed class CannedOpenAIHandler : HttpMessageHandler
{
    private readonly ConcurrentQueue<string> _responses = new();
    private readonly ConcurrentQueue<string> _requests = new();

    /// <summary>Request bodies the agent sent to the "model", in order.</summary>
    public IReadOnlyList<string> Requests => _requests.ToArray();

    public void Reset()
    {
        _responses.Clear();
        _requests.Clear();
    }

    public CannedOpenAIHandler Script(params string[] responses)
    {
        foreach (var r in responses) _responses.Enqueue(r);
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        _requests.Enqueue(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));

        if (!_responses.TryDequeue(out var body))
            return new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("""{"error":{"message":"CannedOpenAIHandler: script exhausted"}}""",
                    Encoding.UTF8, "application/json"),
            };

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
    }

    // --- canned response builders (OpenAI chat.completion wire format) ---

    /// <summary>The model asks to call one tool. SK names tools "Plugin-Function" on the wire.</summary>
    public static string ToolCall(string plugin, string function, object args) =>
        Completion(new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = null,
            ["tool_calls"] = new JsonArray(new JsonObject
            {
                ["id"] = "call_" + Guid.NewGuid().ToString("N")[..8],
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = $"{plugin}-{function}",
                    ["arguments"] = JsonSerializer.Serialize(args),
                },
            }),
        }, finishReason: "tool_calls");

    /// <summary>The model's final structured case report (the CaseReportDto JSON as content).</summary>
    public static string Report(string decision, string reasoning, string[]? evidence = null,
        string reason = "", string missing = "") =>
        Completion(new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = JsonSerializer.Serialize(new
            {
                decision,
                reasoning,
                evidence = evidence ?? ["canned evidence"],
                reason,
                missing,
            }),
        }, finishReason: "stop");

    private static string Completion(JsonObject message, string finishReason) =>
        new JsonObject
        {
            ["id"] = "chatcmpl-canned",
            ["object"] = "chat.completion",
            ["created"] = 1_700_000_000,
            ["model"] = "gpt-4.1-mini",
            ["choices"] = new JsonArray(new JsonObject
            {
                ["index"] = 0,
                ["message"] = message,
                ["finish_reason"] = finishReason,
            }),
            ["usage"] = new JsonObject
            {
                ["prompt_tokens"] = 1, ["completion_tokens"] = 1, ["total_tokens"] = 2,
            },
        }.ToJsonString();
}
