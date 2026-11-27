using System.Text.Json.Serialization;

namespace FraudAgent.Dashboard.Api;

// DTOs mirroring docs/STEP7_api_contract.md (FROZEN). Property names map 1:1 to the
// contract's camelCase JSON via JsonSerializerDefaults.Web - do not rename fields here
// without changing the contract first.

/// <summary>One page of <c>GET /api/transactions</c>.</summary>
public sealed record TransactionPage(
    int Page,
    int PageSize,
    long Total,
    IReadOnlyList<TransactionDto> Items);

/// <summary>A transaction row: features only + the cheap scorer's badge. Never the label.</summary>
public sealed record TransactionDto(
    long Id,
    int Step,
    string Type,
    decimal Amount,
    string NameOrig,
    decimal OldBalanceOrig,
    decimal NewBalanceOrig,
    string NameDest,
    decimal OldBalanceDest,
    decimal NewBalanceDest,
    bool Flagged);

/// <summary>Flat verdict as emitted by the API (the union stays in the backend domain).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Verdict>))]
public enum Verdict
{
    Clear,
    Escalate,
    NeedsMoreInfo,
}

/// <summary>Investigation mode: <c>prompt</c> (exp2 grounded prompt) or <c>rag</c> (exp3 playbook).</summary>
public enum InvestigationMode
{
    Prompt,
    Rag,
}

public static class InvestigationModeExtensions
{
    /// <summary>The wire value used in <c>?mode=</c> and in the response's <c>mode</c> field.</summary>
    public static string ToWire(this InvestigationMode mode) => mode switch
    {
        InvestigationMode.Prompt => "prompt",
        InvestigationMode.Rag => "rag",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
    };
}

/// <summary>Response of <c>POST /api/transactions/{id}/investigate?mode=...</c>.</summary>
/// <remarks>
/// Ratified 2026-11-27: <c>verdictDetail</c> is the Escalate reason | NeedsMoreInfo missing |
/// null for Clear. <c>playbookCitation</c> is null for prompt and may be null for rag.
/// <c>playbookRetrieved</c> is true iff SearchPlaybook was actually invoked (false for prompt).
/// </remarks>
public sealed record InvestigationResult(
    long TransactionId,
    string Mode,
    Verdict Verdict,
    string? VerdictDetail,
    string Reasoning,
    IReadOnlyList<string> Evidence,
    string? PlaybookCitation,
    bool PlaybookRetrieved);

/// <summary>Response of <c>GET /api/transactions/{id}/truth</c>. Shown to the human only.</summary>
public sealed record TruthResult(long TransactionId, bool IsFraud);
