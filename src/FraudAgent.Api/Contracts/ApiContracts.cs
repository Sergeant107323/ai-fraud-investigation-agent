namespace FraudAgent.Api.Contracts;

// Wire DTOs for the FROZEN contract in docs/STEP7_api_contract.md. Serialized camelCase.
// Flat records only - the domain Verdict union never crosses this boundary.

// 1. GET /api/transactions - features + the scorer's badge. There is NO label field here.
public sealed record TransactionItem(
    long Id, int Step, string Type, decimal Amount,
    string NameOrig, decimal OldBalanceOrig, decimal NewBalanceOrig,
    string NameDest, decimal OldBalanceDest, decimal NewBalanceDest,
    bool Flagged);   // cheap scorer's opinion - NOT the label

public sealed record TransactionPage(int Page, int PageSize, long Total, IReadOnlyList<TransactionItem> Items);

// 2. POST /api/transactions/{id}/investigate?mode=prompt|rag
public sealed record InvestigationResponse(
    long TransactionId,
    string Mode,                    // "prompt" | "rag"
    string Verdict,                 // "Clear" | "Escalate" | "NeedsMoreInfo"
    string? VerdictDetail,          // Escalate reason / NeedsMoreInfo missing; null for Clear
    string Reasoning,
    IReadOnlyList<string> Evidence,
    string? PlaybookCitation,       // null when mode=prompt
    bool PlaybookRetrieved);        // true iff SearchPlaybook was invoked this run; false for prompt

// 3. GET /api/transactions/{id}/truth - UI-only, never reaches the agent.
public sealed record TruthResponse(long TransactionId, bool IsFraud);
