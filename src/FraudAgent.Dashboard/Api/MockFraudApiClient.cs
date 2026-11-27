namespace FraudAgent.Dashboard.Api;

/// <summary>
/// In-memory stand-in for the Step 7 API so the UI can be built before the backend exists.
/// Deterministic (fixed seed) so the same rows show up on every run.
///
/// It mirrors the real system's shape on purpose:
/// - rows carry features only; <c>flagged</c> is computed from features with the same drain
///   predicate the scorer uses (TRANSFER/CASH_OUT, origin fully drained);
/// - labels live in a SEPARATE dictionary, read only by <see cref="GetTruthAsync"/>;
/// - the fake "agent" decides from features only and never looks at labels, and reproduces
///   the known results: off-book TRANSFER drains escalate, CASH_OUT drains mostly clear
///   (the data ceiling), so the agent-vs-reality view shows both hits and misses.
/// </summary>
public sealed class MockFraudApiClient : IFraudApiClient
{
    private const int RowCount = 320;

    private readonly List<TransactionDto> _rows = [];
    private readonly Dictionary<long, bool> _labels = []; // the "transaction_labels" table

    public MockFraudApiClient()
    {
        var rnd = new Random(20261127);
        for (long id = 1; id <= RowCount; id++)
        {
            var row = id switch
            {
                _ when id % 7 == 3 => TransferDrain(id, rnd),
                _ when id % 11 == 5 => CashOutDrain(id, rnd),
                _ => Ordinary(id, rnd),
            };
            _rows.Add(row);
            _labels[id] = LabelFor(row, rnd);
        }
    }

    public Task<TransactionPage> GetTransactionsAsync(
        int page, int pageSize, bool flaggedOnly, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);

        var source = flaggedOnly ? _rows.Where(r => r.Flagged).ToList() : _rows;
        var items = source.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult(new TransactionPage(page, pageSize, source.Count, items));
    }

    public async Task<InvestigationResult> InvestigateAsync(
        long id, InvestigationMode mode, CancellationToken ct = default)
    {
        // Simulate LLM + tool-call latency so the spinner is visible.
        await Task.Delay(Random.Shared.Next(700, 1800), ct);
        var tx = Find(id);
        return FakeAgent.Investigate(tx, mode);
    }

    public async Task<TruthResult> GetTruthAsync(long id, CancellationToken ct = default)
    {
        await Task.Delay(150, ct);
        _ = Find(id);
        return new TruthResult(id, _labels[id]);
    }

    private TransactionDto Find(long id) =>
        _rows.FirstOrDefault(r => r.Id == id)
        ?? throw new KeyNotFoundException($"Transaction {id} not found.");

    // ---- Row generators -------------------------------------------------------------

    private static int StepFor(long id) => 1 + (int)(id * 743 / RowCount);

    private static string Customer(Random rnd) => $"C{rnd.Next(100_000_000, 2_000_000_000)}";
    private static string Merchant(Random rnd) => $"M{rnd.Next(100_000_000, 2_000_000_000)}";
    private static decimal Money(Random rnd, int min, int max) => Math.Round((decimal)(min + rnd.NextDouble() * (max - min)), 2);

    /// <summary>Full drain via TRANSFER; every third one is booked at the destination (legit-looking).</summary>
    private static TransactionDto TransferDrain(long id, Random rnd)
    {
        var amount = Money(rnd, 900, 400_000);
        var booked = id % 3 == 0;
        var oldDest = booked ? Money(rnd, 1_000, 250_000) : 0m;
        var newDest = booked ? oldDest + amount : 0m;
        return Row(id, "TRANSFER", amount, Customer(rnd), amount, 0m, Customer(rnd), oldDest, newDest);
    }

    /// <summary>Full drain via CASH_OUT; destination books the money (fraud and legit look alike).</summary>
    private static TransactionDto CashOutDrain(long id, Random rnd)
    {
        var amount = Money(rnd, 5_000, 600_000);
        var oldDest = Money(rnd, 0, 900_000);
        return Row(id, "CASH_OUT", amount, Customer(rnd), amount, 0m, Customer(rnd), oldDest, oldDest + amount);
    }

    /// <summary>Everyday activity: partial balance moves, never a full drain.</summary>
    private static TransactionDto Ordinary(long id, Random rnd)
    {
        string[] types = ["PAYMENT", "PAYMENT", "PAYMENT", "CASH_IN", "CASH_OUT", "TRANSFER", "DEBIT"];
        var type = types[rnd.Next(types.Length)];
        var oldOrig = Money(rnd, 500, 300_000);

        if (type == "CASH_IN")
        {
            var deposit = Money(rnd, 50, 150_000);
            var oldDest = Money(rnd, 0, 500_000);
            return Row(id, type, deposit, Customer(rnd), oldOrig, oldOrig + deposit,
                Merchant(rnd), oldDest, Math.Max(0, oldDest - deposit));
        }

        var amount = Math.Round(oldOrig * (decimal)(0.05 + rnd.NextDouble() * 0.6), 2);
        if (type is "PAYMENT" or "DEBIT")
            return Row(id, type, amount, Customer(rnd), oldOrig, oldOrig - amount, Merchant(rnd), 0m, 0m);

        var destOld = Money(rnd, 0, 800_000);
        return Row(id, type, amount, Customer(rnd), oldOrig, oldOrig - amount, Customer(rnd), destOld, destOld + amount);
    }

    private static TransactionDto Row(
        long id, string type, decimal amount,
        string nameOrig, decimal oldOrig, decimal newOrig,
        string nameDest, decimal oldDest, decimal newDest) =>
        new(id, StepFor(id), type, amount, nameOrig, oldOrig, newOrig, nameDest, oldDest, newDest,
            Flagged: IsDrain(type, amount, oldOrig, newOrig));

    /// <summary>The scorer's drain predicate, from features only (mirrors ScoringService).</summary>
    private static bool IsDrain(string type, decimal amount, decimal oldOrig, decimal newOrig) =>
        type is "TRANSFER" or "CASH_OUT"
        && amount > 0
        && Math.Abs(amount - oldOrig) < 0.01m
        && newOrig < 0.01m;

    /// <summary>Ground truth for the mock. Shaped like PaySim: off-book transfers are fraud,
    /// CASH_OUT drains are a coin flip the features cannot resolve.</summary>
    private static bool LabelFor(TransactionDto r, Random rnd) => r switch
    {
        { Flagged: true, Type: "TRANSFER", OldBalanceDest: 0, NewBalanceDest: 0 } => true,
        { Flagged: true, Type: "TRANSFER" } => false,
        { Flagged: true, Type: "CASH_OUT" } => rnd.NextDouble() < 0.5,
        _ => false,
    };

    /// <summary>Feature-only fake investigator. It has no access to <c>_labels</c>.</summary>
    private static class FakeAgent
    {
        private const string TransferCitation =
            "According to the fraud playbook (\"Off-book TRANSFER drain\"), a full origin drain whose " +
            "destination balances stay at zero is a strong account-takeover signature.";

        private const string CashOutCitation =
            "According to the fraud playbook (\"Full-balance CASH_OUT\"), a drain into a destination that " +
            "books the money is common for legitimate withdrawals; escalate only with additional signals.";

        public static InvestigationResult Investigate(TransactionDto tx, InvestigationMode mode)
        {
            var rag = mode == InvestigationMode.Rag;
            var evidence = new List<string>();
            if (tx.Flagged)
            {
                evidence.Add("amount == oldBalanceOrig");
                evidence.Add("newBalanceOrig == 0");
            }

            Verdict verdict;
            string detail, reasoning;
            string? citation = null;

            if (tx is { Flagged: true, Type: "TRANSFER", OldBalanceDest: 0, NewBalanceDest: 0 })
            {
                evidence.Add("dest balances == 0 (money not booked)");
                verdict = Verdict.Escalate;
                detail = "Full account drain with off-book destination";
                reasoning = $"Origin {tx.NameOrig} was fully drained in a single TRANSFER of {tx.Amount:N2}. " +
                            $"Destination {tx.NameDest} shows 0 before and after, so the money never landed on the books. " +
                            "This matches the account-takeover drain pattern.";
                if (rag) citation = TransferCitation;
            }
            else if (tx is { Flagged: true, Type: "TRANSFER" })
            {
                evidence.Add("dest balance increased by amount");
                verdict = Verdict.Clear;
                detail = "Full transfer, but booked at destination";
                reasoning = $"Origin was emptied, but destination {tx.NameDest} balance rose from {tx.OldBalanceDest:N2} " +
                            $"to {tx.NewBalanceDest:N2}, reconciling exactly. Looks like a deliberate move of funds between own accounts.";
                if (rag) citation = TransferCitation + " Here the destination booked the full amount, so the signature does not apply.";
            }
            else if (tx is { Flagged: true, Type: "CASH_OUT" })
            {
                evidence.Add("dest balance reconciles");
                // The prompt mode hedges on thin-looking destinations; RAG resolves it with the playbook.
                var hedge = !rag && tx.Id % 2 == 0;
                verdict = hedge ? Verdict.NeedsMoreInfo : Verdict.Clear;
                detail = hedge
                    ? "Full-balance cash-out; destination history inconclusive"
                    : "Full-balance cash-out with reconciling destination";
                reasoning = $"Origin was drained by a CASH_OUT of {tx.Amount:N2}; destination balances reconcile " +
                            $"({tx.OldBalanceDest:N2} -> {tx.NewBalanceDest:N2}). On features alone this is indistinguishable " +
                            "from a legitimate withdrawal" + (hedge ? "; more destination history would be needed." : ".");
                if (rag) citation = CashOutCitation;
            }
            else
            {
                evidence.Add("partial balance movement");
                verdict = Verdict.Clear;
                detail = "Ordinary activity, no drain";
                reasoning = $"A {tx.Type} of {tx.Amount:N2} leaves the origin with {tx.NewBalanceOrig:N2}. " +
                            "No drain, no off-book destination - nothing suspicious.";
            }

            // Ratified contract: verdictDetail is null for Clear. In rag mode the fake agent only
            // consults the playbook for scorer-flagged rows, so ordinary rows show
            // playbookRetrieved=false with no citation (rag citation "may be null").
            return new InvestigationResult(
                tx.Id, mode.ToWire(), verdict,
                VerdictDetail: verdict == Verdict.Clear ? null : detail,
                reasoning, evidence, citation,
                PlaybookRetrieved: rag && tx.Flagged);
        }
    }
}
