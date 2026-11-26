namespace FraudAgent.Agent.Domain;

// Verdict is a C# 15 discriminated union. It lives in PURE DOMAIN LOGIC ONLY and never
// crosses the Semantic Kernel / JSON boundary (per CLAUDE.md conventions): the LLM emits
// a flat DTO, which Program maps into this union. Consumers pattern-match on the cases.

public record Clear();
public record Escalate(string Reason);
public record NeedsMoreInfo(string Missing);

public union Verdict(Clear, Escalate, NeedsMoreInfo);

// The structured case report, in domain terms.
public record CaseReport(
    long TransactionId,
    Verdict Verdict,
    string Reasoning,
    IReadOnlyList<string> Evidence);
