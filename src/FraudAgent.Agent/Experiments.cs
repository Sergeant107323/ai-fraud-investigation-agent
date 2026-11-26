namespace FraudAgent.Agent;

// Prompt-experiment texts, kept here so every run is reproducible: each tag maps to a fixed
// hint appended to the baseline system prompt. The agent still sees FEATURES only - these are
// reasoning guidance, not labels. The baseline uses NO hint.
public static class Experiments
{
    // exp1-drain-hint: the first, over-aggressive attempt. Lifted recall to 100% but made the
    // agent Escalate every flagged case (no discrimination). Kept for reproducibility.
    public const string Exp1DrainHint = """
        When assessing a flagged transaction for fraud, weigh these signals:

        * The core fraud signal is a near-full origin drain - the large majority of an account's
          balance leaving (NOT only an exact-zero balance) - either in one transaction OR
          cumulatively across several transfers in a short window (check account history). A
          residual balance (e.g. 1% left) or splitting the drain into multiple transfers does NOT
          clear suspicion.
        * The downstream fate of the money is often not observable (it moves to external/other-bank
          accounts outside our data), so the absence of a visible cash-out is expected, not
          exculpatory. Judge at the point of the suspicious outflow, not on downstream visibility.
        * Be decisive: when the drain signature is present, prefer Escalate over NeedsMoreInfo.
          Reserve NeedsMoreInfo for genuinely ambiguous cases.
        * Recall priority: a missed fraud is costlier than a false alarm - when the drain signature
          is present, lean Escalate.
        """;

    // exp2-grounded: type-aware hint derived from our own EDA of flagged fraud vs legit.
    // The real tell is DESTINATION bookkeeping, and it differs by transaction type.
    public const string Exp2Grounded = """
        When weighing a flagged transaction, the origin is already near-fully drained, so that
        alone is not decisive. The reliable tell is the DESTINATION bookkeeping, and it depends on
        the transaction type:

        * TRANSFER: a genuine transfer is booked at the destination - its balance rises by about
          the amount (newbalance_dest is roughly oldbalance_dest + amount). The fraud signature is
          the destination balances staying at zero (oldbalance_dest = 0 AND newbalance_dest = 0):
          the money left the visible system off-book. So a flagged TRANSFER whose destination
          balances are both zero -> Escalate. A flagged TRANSFER whose destination balance went up
          by about the amount -> lean Clear.

        * CASH_OUT: a single cash-out rarely separates fraud from a legitimate large withdrawal -
          balances update similarly and amounts overlap heavily - so do NOT escalate every
          cash-out. Use GetAccountHistory on the destination: a thin or newly-active destination
          that mostly absorbs large drains is more suspicious than an established cash-out point
          with varied, normal activity. When the cash-out is unremarkable and the destination
          looks like a normal active account, lean Clear.

        Reserve NeedsMoreInfo for genuinely ambiguous cases. The origin account usually appears
        only once, so its own history adds nothing - focus on the destination's balances (for
        transfers) and the destination's history (for cash-outs).
        """;

    // exp3-rag: the knowledge is NOT hardcoded here - the agent retrieves it from the playbook
    // vector store via SearchPlaybook. This only instructs it to consult the playbook.
    public const string RagInstruction = """
        A fraud-pattern playbook is available via the SearchPlaybook tool. Before you decide,
        search it with a short query about this case (for example the transaction's type and the
        destination's balance behaviour), and ground your verdict in the guidance it returns.
        The playbook holds the known typologies and the signals that separate fraud from
        legitimate activity.
        """;
}
