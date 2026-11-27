using FraudAgent.Dashboard.Api;

namespace FraudAgent.Dashboard.Tests;

/// <summary>
/// Deterministic in-memory <see cref="IFraudApiClient"/> for component tests (no HTTP).
///
/// Data: 60 rows, ids 1..60; even ids are scorer-flagged (30 flagged).
/// With the page's default size of 25 that gives 2 flagged pages and 3 unflagged pages.
/// Investigations can be held open (<see cref="HoldInvestigations"/>) so a test can observe
/// the spinner before releasing them.
/// </summary>
public sealed class FakeFraudApiClient : IFraudApiClient
{
    public const int RowCount = 60;

    private TaskCompletionSource _gate = NewGate();

    public FakeFraudApiClient()
    {
        Rows = Enumerable.Range(1, RowCount).Select(i => MakeRow(i)).ToList();
    }

    public IReadOnlyList<TransactionDto> Rows { get; }

    /// <summary>Ground truth per id; default: not fraud.</summary>
    public Dictionary<long, bool> Labels { get; } = [];

    /// <summary>What the "agent" answers; replace per test.</summary>
    public Func<long, InvestigationMode, InvestigationResult> Investigator { get; set; } = DefaultResult;

    /// <summary>When true, investigations wait until <see cref="ReleaseInvestigations"/>.</summary>
    public bool HoldInvestigations { get; set; }

    public List<(int Page, int PageSize, bool FlaggedOnly)> PageRequests { get; } = [];
    public List<(long Id, InvestigationMode Mode)> InvestigateCalls { get; } = [];

    public void ReleaseInvestigations()
    {
        var gate = _gate;
        _gate = NewGate();
        gate.SetResult();
    }

    public Task<TransactionPage> GetTransactionsAsync(
        int page, int pageSize, bool flaggedOnly, CancellationToken ct = default)
    {
        PageRequests.Add((page, pageSize, flaggedOnly));
        var source = flaggedOnly ? Rows.Where(r => r.Flagged).ToList() : Rows.ToList();
        var items = source.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return Task.FromResult(new TransactionPage(page, pageSize, source.Count, items));
    }

    public async Task<InvestigationResult> InvestigateAsync(
        long id, InvestigationMode mode, CancellationToken ct = default)
    {
        InvestigateCalls.Add((id, mode));
        if (HoldInvestigations) await _gate.Task.WaitAsync(ct);
        return Investigator(id, mode);
    }

    public Task<TruthResult> GetTruthAsync(long id, CancellationToken ct = default) =>
        Task.FromResult(new TruthResult(id, Labels.GetValueOrDefault(id)));

    public static InvestigationResult DefaultResult(long id, InvestigationMode mode) => mode switch
    {
        InvestigationMode.Rag => new(id, "rag", Verdict.Escalate,
            "Full account drain with off-book destination",
            "Origin drained; destination balances stay zero.",
            ["amount == oldBalanceOrig", "dest balances == 0"],
            PlaybookCitation: "According to the fraud playbook, this is an account-takeover signature",
            PlaybookRetrieved: true),
        _ => new(id, "prompt", Verdict.Escalate,
            "Full account drain with off-book destination",
            "Origin drained in a single TRANSFER.",
            ["amount == oldBalanceOrig", "newBalanceOrig == 0"],
            PlaybookCitation: null,
            PlaybookRetrieved: false),
    };

    private static TransactionDto MakeRow(int i)
    {
        var flagged = i % 2 == 0;
        var amount = 1000m * i;
        return new TransactionDto(
            Id: i, Step: i, Type: flagged ? "TRANSFER" : "PAYMENT", Amount: amount,
            NameOrig: $"C{i:000}", OldBalanceOrig: amount, NewBalanceOrig: flagged ? 0m : amount / 2,
            NameDest: $"C9{i:000}", OldBalanceDest: 0m, NewBalanceDest: 0m,
            Flagged: flagged);
    }

    private static TaskCompletionSource NewGate() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
